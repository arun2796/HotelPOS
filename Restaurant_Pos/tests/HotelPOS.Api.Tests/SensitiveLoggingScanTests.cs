using System.Text;
using System.Text.RegularExpressions;

namespace HotelPOS.Api.Tests;

// Final gap closure (SEC-001/006, logging): no log call may write a password, a token, a device or approval secret, a hash, a signing key or a connection
// string. The scan reads every ILogger call in src/ (Api, Application, Infrastructure, Desktop, Client.Shared, Android), takes the message template
// placeholders ({Name}) and the argument expressions, and fails when one of them NAMES a sensitive value. Counts and flags are fine (an allow-list
// below, each with its reason). A log call that passes a whole request/command/DTO object is flagged too: those objects carry passwords and secrets.
public class SensitiveLoggingScanTests
{
    private static readonly Regex LogCall = new(@"\.Log(?:Trace|Debug|Information|Warning|Error|Critical)\s*\(", RegexOptions.Compiled);

    private static readonly Regex Sensitive = new(
        @"(password|passwd|passphrase|secret|token|hash|signingkey|connectionstring|authorization|bearer|apikey|credential|pin\b)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Whole objects that carry credentials when serialised or ToString-ed.
    private static readonly Regex WholeObject = new(
        @"^(request|command|query|login|loginRequest|input|dto|body|payload|settings|configuration|options)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // Names that contain a sensitive word but hold a count or a status, never the value.
    private static readonly HashSet<string> Allowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "TokenCount", "tokens.Count", "activeTokens.Count", "RefreshTokens", "ExpiresAt",
    };

    [Fact]
    public void NoLogCall_WritesAPasswordTokenSecretHashOrWholeRequestObject()
    {
        var problems = new List<string>();
        var calls = 0;
        foreach (var file in SourceFiles())
        {
            var text = File.ReadAllText(file);
            foreach (Match match in LogCall.Matches(text))
            {
                calls++;
                var (template, args) = Split(text, match.Index + match.Length);
                var line = text.AsSpan(0, match.Index).Count('\n') + 1;
                var where = $"{Path.GetRelativePath(RepositoryRoot(), file)}:{line}";

                foreach (Match placeholder in Regex.Matches(template, @"\{@?(\w+)"))
                {
                    Check(placeholder.Groups[1].Value, where, problems, isArgument: false);
                }

                foreach (var argument in args)
                {
                    Check(argument, where, problems, isArgument: true);
                }
            }
        }

        calls.Should().BeGreaterThan(50, "the scan must actually find the log calls (a changed pattern would make it pass vacuously)");
        problems.Should().BeEmpty("log lines are copied into tickets and chats: no credential or whole request object may reach them");
    }

    private static void Check(string expression, string where, List<string> problems, bool isArgument)
    {
        var trimmed = expression.Trim();
        if (trimmed.Length == 0 || Allowed.Contains(trimmed))
        {
            return;
        }

        if (isArgument && WholeObject.IsMatch(trimmed))
        {
            problems.Add($"{where}: logs the whole object '{trimmed}'");
        }
        else if (Sensitive.IsMatch(trimmed) && !Allowed.Contains(trimmed))
        {
            problems.Add($"{where}: logs '{trimmed}'");
        }
    }

    // Returns the text of the string literals (the message template) and the top-level argument expressions of the call that opens at 'start'.
    private static (string Template, List<string> Args) Split(string text, int start)
    {
        var template = new StringBuilder();
        var args = new List<string>();
        var current = new StringBuilder();
        var depth = 1;
        for (var i = start; i < text.Length && depth > 0; i++)
        {
            var c = text[i];
            if (c == '"' || (c == '@' && i + 1 < text.Length && text[i + 1] == '"') || (c == '$' && i + 1 < text.Length && text[i + 1] == '"'))
            {
                var verbatim = c == '@';
                while (text[i] is '@' or '$')
                {
                    i++;
                }

                i++; // opening quote
                while (i < text.Length)
                {
                    if (text[i] == '"' && verbatim && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        i += 2; // "" inside a verbatim string
                        continue;
                    }

                    if (text[i] == '"')
                    {
                        break;
                    }

                    if (!verbatim && text[i] == (char)92)
                    {
                        i++; // an escaped character (backslash + quote must not end the string)
                    }

                    template.Append(text[i]);
                    i++;
                }

                template.Append(' ');
                continue;
            }

            if (c == '(' || c == '[' || c == '{')
            {
                depth++;
            }
            else if (c == ')' || c == ']' || c == '}')
            {
                depth--;
                if (depth == 0)
                {
                    break;
                }
            }

            if (c == ',' && depth == 1)
            {
                args.Add(current.ToString());
                current.Clear();
                continue;
            }

            current.Append(c);
        }

        args.Add(current.ToString());
        return (template.ToString(), args);
    }

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepositoryRoot(), "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}Migrations{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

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
