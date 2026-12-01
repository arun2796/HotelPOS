using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace HotelPOS.Contracts.Admin;

/// <summary>
/// Stateless ECDSA P-256 (secp256r1 / SHA-256 / IEEE P1363 r||s) helper preserving PKCS#8 and SubjectPublicKeyInfo formats.
/// On Windows, uses stateless BCrypt primitives (bcrypt.dll) instead of NCrypt KSP (ECDsaCng.ImportPkcs8PrivateKey), so
/// signing and verification never fail with "The system cannot find the file specified" when running without a user profile.
/// </summary>
internal static class PortableEcdsaP256
{
    private const int CoordinateSize = 32;
    private const int PublicBlobSize = 8 + CoordinateSize * 2;
    private const int PrivateBlobSize = 8 + CoordinateSize * 3;
    private const uint BcryptEcdsaPublicP256Magic = 0x31534345;  // "ECS1"
    private const uint BcryptEcdsaPrivateP256Magic = 0x32534345; // "ECS2"
    private const string BcryptEcdsaP256Algorithm = "ECDSA_P256";
    private const string BcryptEccPublicBlob = "ECCPUBLICBLOB";
    private const string BcryptEccPrivateBlob = "ECCPRIVATEBLOB";

    private static readonly Oid EcPublicKeyOid = new("1.2.840.10045.2.1");
    private static readonly Oid NistP256Oid = new("1.2.840.10045.3.1.7");

    public static (string PrivateKeyPkcs8Base64, string PublicKeySpkiBase64) GenerateKeyPair()
    {
        if (OperatingSystem.IsWindows())
        {
            var (x, y, d) = WinBCrypt.GenerateKeyPair();
            return (Convert.ToBase64String(EncodePkcs8(d, x, y)), Convert.ToBase64String(EncodeSpki(x, y)));
        }

        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey()), Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()));
    }

    public static string PublicKeyFromPrivate(string privateKeyPkcs8Base64)
    {
        var der = Convert.FromBase64String(privateKeyPkcs8Base64);
        if (TryParsePkcs8(der, out _, out var x, out var y) && x is not null && y is not null)
        {
            return Convert.ToBase64String(EncodeSpki(x, y));
        }

        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(der, out _);
        return Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo());
    }

    public static byte[] SignData(byte[] data, string privateKeyPkcs8Base64)
    {
        var der = Convert.FromBase64String(privateKeyPkcs8Base64);
        if (TryParsePkcs8(der, out var d, out var x, out var y) && x is not null && y is not null)
        {
            if (OperatingSystem.IsWindows())
            {
                var hash = SHA256.HashData(data);
                return WinBCrypt.SignHash(hash, x, y, d);
            }

            using var ecdsa = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                D = d,
                Q = new ECPoint { X = x, Y = y },
            });
            return ecdsa.SignData(data, HashAlgorithmName.SHA256);
        }

        using var fallback = ECDsa.Create();
        fallback.ImportPkcs8PrivateKey(der, out _);
        return fallback.SignData(data, HashAlgorithmName.SHA256);
    }

    public static bool VerifyData(byte[] data, byte[] signature, string publicKeySpkiBase64)
    {
        if (signature.Length != CoordinateSize * 2)
        {
            return false;
        }

        var der = Convert.FromBase64String(publicKeySpkiBase64);
        if (TryParseSpki(der, out var x, out var y))
        {
            if (OperatingSystem.IsWindows())
            {
                var hash = SHA256.HashData(data);
                return WinBCrypt.VerifyHash(hash, signature, x, y);
            }

            using var ecdsa = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = x, Y = y },
            });
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256);
        }

        using var fallback = ECDsa.Create();
        fallback.ImportSubjectPublicKeyInfo(der, out _);
        return fallback.VerifyData(data, signature, HashAlgorithmName.SHA256);
    }

    public static string ExportPkcs8Pem(string privateKeyPkcs8Base64)
    {
        var der = Convert.FromBase64String(privateKeyPkcs8Base64);
        // Validate the key structure even when emitting PEM text.
        if (!TryParsePkcs8(der, out _, out _, out _))
        {
            using var fallback = ECDsa.Create();
            fallback.ImportPkcs8PrivateKey(der, out _);
            return fallback.ExportPkcs8PrivateKeyPem();
        }

        return PemEncoding.WriteString("PRIVATE KEY", der);
    }

    public static string ImportPrivatePemToPkcs8Base64(string pem)
    {
        var source = pem.AsSpan();
        if (PemEncoding.TryFind(source, out var fields))
        {
            var label = source[fields.Label];
            var der = Convert.FromBase64String(source[fields.Base64Data].ToString());
            if (label.Equals("PRIVATE KEY", StringComparison.Ordinal))
            {
                if (!TryParsePkcs8(der, out _, out _, out _))
                {
                    throw new CryptographicException("Invalid PKCS#8 P-256 private key.");
                }

                return Convert.ToBase64String(der);
            }

            if (label.Equals("EC PRIVATE KEY", StringComparison.Ordinal)
                && TryParseEcPrivateKey(der, expectCurveParam: false, out var d, out var x, out var y)
                && x is not null && y is not null)
            {
                return Convert.ToBase64String(EncodePkcs8(d, x, y));
            }
        }

        using var fallback = ECDsa.Create();
        fallback.ImportFromPem(pem);
        return Convert.ToBase64String(fallback.ExportPkcs8PrivateKey());
    }

    internal static bool TryParsePkcs8(byte[] der, out byte[] d, out byte[]? x, out byte[]? y)
    {
        d = Array.Empty<byte>();
        x = null;
        y = null;
        try
        {
            var reader = new AsnReader(der, AsnEncodingRules.DER);
            var info = reader.ReadSequence();
            reader.ThrowIfNotEmpty();

            if (!info.TryReadInt32(out var version) || version != 0)
            {
                return false;
            }

            var alg = info.ReadSequence();
            if (alg.ReadObjectIdentifier() != EcPublicKeyOid.Value || !alg.HasData || alg.ReadObjectIdentifier() != NistP256Oid.Value)
            {
                return false;
            }
            alg.ThrowIfNotEmpty();

            var inner = info.ReadOctetString();
            // Optional [0] attributes allowed by RFC 5958; ignore after structural parsing.
            while (info.HasData)
            {
                info.ReadEncodedValue();
            }

            return TryParseEcPrivateKey(inner, expectCurveParam: false, out d, out x, out y);
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    private static bool TryParseEcPrivateKey(byte[] der, bool expectCurveParam, out byte[] d, out byte[]? x, out byte[]? y)
    {
        d = Array.Empty<byte>();
        x = null;
        y = null;
        try
        {
            var reader = new AsnReader(der, AsnEncodingRules.DER);
            var seq = reader.ReadSequence();
            reader.ThrowIfNotEmpty();

            if (!seq.TryReadInt32(out var version) || version != 1)
            {
                return false;
            }

            var rawD = seq.ReadOctetString();
            if (!TryNormalizeScalar(rawD, out d))
            {
                return false;
            }

            var hasCurve = false;
            if (seq.HasData && seq.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true)))
            {
                var tag0 = seq.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true));
                if (tag0.ReadObjectIdentifier() != NistP256Oid.Value)
                {
                    return false;
                }
                tag0.ThrowIfNotEmpty();
                hasCurve = true;
            }

            if (expectCurveParam && !hasCurve)
            {
                return false;
            }

            if (seq.HasData && seq.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
            {
                var tag1 = seq.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true));
                var bits = tag1.ReadBitString(out var unused);
                tag1.ThrowIfNotEmpty();
                if (unused != 0 || !TrySplitUncompressedPoint(bits, out var px, out var py))
                {
                    return false;
                }

                x = px;
                y = py;
            }

            seq.ThrowIfNotEmpty();
            return true;
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    internal static bool TryParseSpki(byte[] der, out byte[] x, out byte[] y)
    {
        x = Array.Empty<byte>();
        y = Array.Empty<byte>();
        try
        {
            var reader = new AsnReader(der, AsnEncodingRules.DER);
            var spki = reader.ReadSequence();
            reader.ThrowIfNotEmpty();

            var alg = spki.ReadSequence();
            if (alg.ReadObjectIdentifier() != EcPublicKeyOid.Value || !alg.HasData || alg.ReadObjectIdentifier() != NistP256Oid.Value)
            {
                return false;
            }
            alg.ThrowIfNotEmpty();

            var bits = spki.ReadBitString(out var unused);
            spki.ThrowIfNotEmpty();
            return unused == 0 && TrySplitUncompressedPoint(bits, out x, out y);
        }
        catch (AsnContentException)
        {
            return false;
        }
    }

    private static byte[] EncodePkcs8(byte[] d, byte[] x, byte[] y)
    {
        var ecWriter = new AsnWriter(AsnEncodingRules.DER);
        using (ecWriter.PushSequence())
        {
            ecWriter.WriteInteger(1);
            ecWriter.WriteOctetString(d);
            using (ecWriter.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 1, isConstructed: true)))
            {
                var point = new byte[1 + CoordinateSize * 2];
                point[0] = 0x04;
                Buffer.BlockCopy(x, 0, point, 1, CoordinateSize);
                Buffer.BlockCopy(y, 0, point, 1 + CoordinateSize, CoordinateSize);
                ecWriter.WriteBitString(point);
            }
        }

        var pkcs8Writer = new AsnWriter(AsnEncodingRules.DER);
        using (pkcs8Writer.PushSequence())
        {
            pkcs8Writer.WriteInteger(0);
            using (pkcs8Writer.PushSequence())
            {
                pkcs8Writer.WriteObjectIdentifier(EcPublicKeyOid.Value!);
                pkcs8Writer.WriteObjectIdentifier(NistP256Oid.Value!);
            }
            pkcs8Writer.WriteOctetString(ecWriter.Encode());
        }

        return pkcs8Writer.Encode();
    }

    private static byte[] EncodeSpki(byte[] x, byte[] y)
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            using (writer.PushSequence())
            {
                writer.WriteObjectIdentifier(EcPublicKeyOid.Value!);
                writer.WriteObjectIdentifier(NistP256Oid.Value!);
            }

            var point = new byte[1 + CoordinateSize * 2];
            point[0] = 0x04;
            Buffer.BlockCopy(x, 0, point, 1, CoordinateSize);
            Buffer.BlockCopy(y, 0, point, 1 + CoordinateSize, CoordinateSize);
            writer.WriteBitString(point);
        }

        return writer.Encode();
    }

    private static bool TrySplitUncompressedPoint(byte[] bytes, out byte[] x, out byte[] y)
    {
        if (bytes.Length == 1 + CoordinateSize * 2 && bytes[0] == 0x04)
        {
            x = bytes.AsSpan(1, CoordinateSize).ToArray();
            y = bytes.AsSpan(1 + CoordinateSize, CoordinateSize).ToArray();
            return true;
        }

        x = Array.Empty<byte>();
        y = Array.Empty<byte>();
        return false;
    }

    private static bool TryNormalizeScalar(byte[] raw, out byte[] scalar)
    {
        var span = raw.AsSpan();
        if (span.Length == CoordinateSize + 1 && span[0] == 0)
        {
            span = span[1..];
        }

        if (span.Length is 0 or > CoordinateSize)
        {
            scalar = Array.Empty<byte>();
            return false;
        }

        scalar = new byte[CoordinateSize];
        span.CopyTo(scalar.AsSpan(CoordinateSize - span.Length));
        return true;
    }

    private static class WinBCrypt
    {
        public static (byte[] X, byte[] Y, byte[] D) GenerateKeyPair()
        {
            ThrowIfFailed(BCryptOpenAlgorithmProvider(out var alg, BcryptEcdsaP256Algorithm, null, 0));
            using (alg)
            {
                ThrowIfFailed(BCryptGenerateKeyPair(alg, out var key, CoordinateSize * 8, 0));
                using (key)
                {
                    ThrowIfFailed(BCryptFinalizeKeyPair(key, 0));
                    ThrowIfFailed(BCryptExportKey(key, IntPtr.Zero, BcryptEccPrivateBlob, null, 0, out var size, 0));
                    var blob = new byte[size];
                    ThrowIfFailed(BCryptExportKey(key, IntPtr.Zero, BcryptEccPrivateBlob, blob, blob.Length, out _, 0));
                    if (blob.Length < PrivateBlobSize)
                    {
                        throw new CryptographicException("Unexpected ECDSA key size exported by BCrypt.");
                    }

                    return (
                        blob.AsSpan(8, CoordinateSize).ToArray(),
                        blob.AsSpan(8 + CoordinateSize, CoordinateSize).ToArray(),
                        blob.AsSpan(8 + CoordinateSize * 2, CoordinateSize).ToArray());
                }
            }
        }

        public static byte[] SignHash(byte[] hash, byte[] x, byte[] y, byte[] d)
        {
            var blob = BuildPrivateBlob(x, y, d);
            ThrowIfFailed(BCryptOpenAlgorithmProvider(out var alg, BcryptEcdsaP256Algorithm, null, 0));
            using (alg)
            {
                ThrowIfFailed(BCryptImportKeyPair(alg, IntPtr.Zero, BcryptEccPrivateBlob, out var key, blob, blob.Length, 0));
                using (key)
                {
                    var sig = new byte[CoordinateSize * 2];
                    ThrowIfFailed(BCryptSignHash(key, IntPtr.Zero, hash, hash.Length, sig, sig.Length, out var written, 0));
                    if (written != sig.Length)
                    {
                        throw new CryptographicException("Unexpected ECDSA signature size.");
                    }

                    return sig;
                }
            }
        }

        public static bool VerifyHash(byte[] hash, byte[] signature, byte[] x, byte[] y)
        {
            var blob = BuildPublicBlob(x, y);
            ThrowIfFailed(BCryptOpenAlgorithmProvider(out var alg, BcryptEcdsaP256Algorithm, null, 0));
            using (alg)
            {
                var status = BCryptImportKeyPair(alg, IntPtr.Zero, BcryptEccPublicBlob, out var key, blob, blob.Length, 0);
                if (status != 0)
                {
                    throw new CryptographicException(status);
                }

                using (key)
                {
                    return BCryptVerifySignature(key, IntPtr.Zero, hash, hash.Length, signature, signature.Length, 0) == 0;
                }
            }
        }

        private static byte[] BuildPublicBlob(byte[] x, byte[] y)
        {
            var blob = new byte[PublicBlobSize];
            BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(0, 4), BcryptEcdsaPublicP256Magic);
            BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4, 4), CoordinateSize);
            Buffer.BlockCopy(x, 0, blob, 8, CoordinateSize);
            Buffer.BlockCopy(y, 0, blob, 8 + CoordinateSize, CoordinateSize);
            return blob;
        }

        private static byte[] BuildPrivateBlob(byte[] x, byte[] y, byte[] d)
        {
            var blob = new byte[PrivateBlobSize];
            BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(0, 4), BcryptEcdsaPrivateP256Magic);
            BinaryPrimitives.WriteUInt32LittleEndian(blob.AsSpan(4, 4), CoordinateSize);
            Buffer.BlockCopy(x, 0, blob, 8, CoordinateSize);
            Buffer.BlockCopy(y, 0, blob, 8 + CoordinateSize, CoordinateSize);
            Buffer.BlockCopy(d, 0, blob, 8 + CoordinateSize * 2, CoordinateSize);
            return blob;
        }

        private static void ThrowIfFailed(int ntStatus)
        {
            if (ntStatus != 0)
            {
                throw new CryptographicException($"BCrypt error 0x{ntStatus:X8}.");
            }
        }

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptOpenAlgorithmProvider(out SafeBCryptAlgorithmHandle phAlgorithm, string pszAlgId, string? pszImplementation, uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptCloseAlgorithmProvider(IntPtr hAlgorithm, uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptGenerateKeyPair(SafeBCryptAlgorithmHandle hAlgorithm, out SafeBCryptKeyHandle phKey, uint dwLength, uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptFinalizeKeyPair(SafeBCryptKeyHandle hKey, uint dwFlags);

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptImportKeyPair(SafeBCryptAlgorithmHandle hAlgorithm, IntPtr hImportKey, string pszBlobType, out SafeBCryptKeyHandle phKey, byte[] pbInput, int cbInput, uint dwFlags);

        [DllImport("bcrypt.dll", CharSet = CharSet.Unicode)]
        private static extern int BCryptExportKey(SafeBCryptKeyHandle hKey, IntPtr hExportKey, string pszBlobType, byte[]? pbOutput, int cbOutput, out int pcbResult, uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptSignHash(SafeBCryptKeyHandle hKey, IntPtr pPaddingInfo, byte[] pbInput, int cbInput, byte[] pbOutput, int cbOutput, out int pcbResult, uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptVerifySignature(SafeBCryptKeyHandle hKey, IntPtr pPaddingInfo, byte[] pbHash, int cbHash, byte[] pbSignature, int cbSignature, uint dwFlags);

        [DllImport("bcrypt.dll")]
        private static extern int BCryptDestroyKey(IntPtr hKey);

        private sealed class SafeBCryptAlgorithmHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
        {
            protected override bool ReleaseHandle() => BCryptCloseAlgorithmProvider(handle, 0) == 0;
        }

        private sealed class SafeBCryptKeyHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
        {
            protected override bool ReleaseHandle() => BCryptDestroyKey(handle) == 0;
        }
    }
}
