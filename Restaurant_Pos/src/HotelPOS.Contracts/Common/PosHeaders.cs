namespace HotelPOS.Contracts.Common;

public static class PosHeaders
{
    public const string CorrelationId = "X-Correlation-Id";
    public const string DeviceId = "X-Device-Id";
    public const string DeviceSecret = "X-Device-Secret"; // hub handshake only: the terminal proves it holds the secret it was enrolled with
    public const string MachineName = "X-Machine-Name";
    public const string IdempotencyKey = "Idempotency-Key";
}
