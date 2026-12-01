using System.Text.RegularExpressions;

namespace HotelPOS.Api.Tests;

// Phase 9 § 10 static checks that run with every `dotnet test`, so no separate CI step can be forgotten.
public class StaticSecurityChecksTests
{
    // EF Core turns an interpolated string passed straight to these methods into SQL parameters; the *Raw variants
    // and any string built beforehand (concatenation, string.Format, a variable) would not be parameterised.
    private static readonly Regex RawSqlCall = new(@"\b(FromSqlRaw|ExecuteSqlRaw|ExecuteSqlRawAsync|SqlQueryRaw)\s*[<(]", RegexOptions.Compiled);

    private static readonly Regex SafeSqlCall = new(
        @"\b(SqlQuery<[^>]+>|FromSql|FromSqlInterpolated|ExecuteSql|ExecuteSqlAsync|ExecuteSqlInterpolated|ExecuteSqlInterpolatedAsync)\s*\(\s*(?<arg>\S{0,4})",
        RegexOptions.Compiled);

    [Fact]
    public void SourceCode_NeverBuildsSqlFromStrings()
    {
        var problems = new List<string>();
        foreach (var file in SourceFiles())
        {
            var text = File.ReadAllText(file);
            foreach (Match match in RawSqlCall.Matches(text))
            {
                problems.Add($"{Relative(file)}: {match.Groups[1].Value} is not parameterised");
            }

            foreach (Match match in SafeSqlCall.Matches(text))
            {
                if (!match.Groups["arg"].Value.StartsWith('$'))
                {
                    problems.Add($"{Relative(file)}: {match.Groups[1].Value} must take an interpolated string literal directly");
                }
            }
        }

        problems.Should().BeEmpty();
    }

    // Connection-string passwords belong in user-secrets, HOTELPOS_TEST_POSTGRES or the installer's protected config;
    // placeholders such as "Password=<password>" in documentation are fine.
    private static readonly Regex ConnectionStringPassword = new(@"\bPassword=(?!<)[^;""\s]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    [Fact]
    public void Repository_ContainsNoConnectionStringPasswords()
    {
        var root = RepositoryRoot();
        var files = Directory.EnumerateFiles(root, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
            .Where(f => !IsBuildOutput(f) && !Path.GetFileName(f).Equals("appsettings.Local.json", StringComparison.OrdinalIgnoreCase));

        var leaks = files
            .SelectMany(f => File.ReadLines(f).Select((line, index) => (File: f, Line: index + 1, Text: line)))
            .Where(l => ConnectionStringPassword.IsMatch(l.Text))
            .Select(l => $"{Relative(l.File)}:{l.Line}")
            .ToList();

        leaks.Should().BeEmpty("passwords must not be committed (see docs/dev-setup.md)");
    }

    // A cached sign-in (Restaurant_Pos/.tokcache.json held seven access tokens) was once committed by local tooling.
    // Tracked files must not be credential stores, and no tracked text file may contain a JWT.
    private static readonly Regex Jwt = new(@"\beyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}", RegexOptions.Compiled);
    private static readonly string[] CredentialFileNames = { ".tokcache.json", ".pfx", ".p12", ".jks", ".keystore", ".env" };

    [Fact]
    public void TrackedFiles_AreNotCredentialStores_AndContainNoJwt()
    {
        var tracked = TrackedFiles();
        if (tracked is null)
        {
            return; // no git checkout (e.g. source archive): nothing to inspect
        }

        var stores = tracked.Where(f => CredentialFileNames.Any(n => f.EndsWith(n, StringComparison.OrdinalIgnoreCase))).ToList();
        stores.Should().BeEmpty("credential stores and key files must be git-ignored");

        var leaks = tracked
            .Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith(".md", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase)
                || f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
            .Where(f => File.Exists(f) && Jwt.IsMatch(File.ReadAllText(f)))
            .Select(Relative)
            .ToList();
        leaks.Should().BeEmpty("a JWT in a tracked file is a leaked session");
    }

    private static List<string>? TrackedFiles()
    {
        try
        {
            var root = RepositoryRoot();
            var info = new System.Diagnostics.ProcessStartInfo("git", "ls-files -z")
            {
                WorkingDirectory = root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
            };
            using var process = System.Diagnostics.Process.Start(info)!;
            var output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode != 0
                ? null
                : output.Split('\0', StringSplitOptions.RemoveEmptyEntries).Select(p => Path.GetFullPath(Path.Combine(root, p))).ToList();
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    private static bool IsBuildOutput(string path) =>
        path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
        || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal);

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                // Migrations run fixed DDL/DML written at design time, never request data.
                && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    private static string Relative(string path) => Path.GetRelativePath(RepositoryRoot(), path);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "HotelPOS.sln")))
        {
            directory = directory.Parent;
        }

        directory.Should().NotBeNull("the tests run inside the repository");
        return directory!.FullName;
    }
}
