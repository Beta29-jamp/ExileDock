using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ExileCore.ReleaseTools;

/// <summary>
/// A local scan for secrets in folders, archives' contents and the Git history. The report names the kind and the place of
/// a finding and shows only a masked start of the value; it never writes a secret to the report.
/// </summary>
internal static class SecretScan
{
    private sealed record Rule(string Kind, Regex Pattern);

    private static readonly Rule[] Rules =
    [
        new("private key", new(@"-----BEGIN (?:RSA |EC |DSA |OPENSSH |ENCRYPTED |)PRIVATE KEY-----", RegexOptions.Compiled)),
        new("GitHub token", new(@"\b(?:gh[pousr]_[A-Za-z0-9]{36,}|github_pat_[A-Za-z0-9_]{50,})\b", RegexOptions.Compiled)),
        new("AWS access key", new(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.Compiled)),
        new("Slack token", new(@"\bxox[baprs]-[A-Za-z0-9-]{10,}\b", RegexOptions.Compiled)),
        new("Stripe live key", new(@"\b[sr]k_live_[A-Za-z0-9]{16,}\b", RegexOptions.Compiled)),
        new("Google API key", new(@"\bAIza[0-9A-Za-z_\-]{35}\b", RegexOptions.Compiled)),
        new("JSON web token", new(@"\beyJ[A-Za-z0-9_-]{15,}\.eyJ[A-Za-z0-9_-]{15,}\.[A-Za-z0-9_-]{10,}\b", RegexOptions.Compiled)),
        new("POESESSID", new(@"POESESSID\s*[=:]\s*[""']?[0-9a-fA-F]{32}\b", RegexOptions.Compiled | RegexOptions.IgnoreCase)),
        new("secret assignment", new(@"(?i)\b(?:api[_-]?key|secret|client[_-]?secret|access[_-]?token|auth[_-]?token|password|passwd)\b\s*[:=]\s*[""'][A-Za-z0-9/+_\-=]{20,}[""']", RegexOptions.Compiled)),
        new("connection string password", new(@"(?i)\bPassword=[^;""'\s]{8,};", RegexOptions.Compiled)),
        new("webhook", new(@"https://(?:hooks\.slack\.com/services|discord(?:app)?\.com/api/webhooks)/[A-Za-z0-9/_-]{20,}", RegexOptions.Compiled))
    ];

    private static readonly string[] SecretFileExtensions = [".pfx", ".p12", ".snk", ".jks", ".keystore"];
    private static readonly string[] SkippedFolders = ["obj", "bin", ".git", "node_modules"];

    public static int Run(string reportPath, string[] roots)
    {
        var findings = new List<(string Kind, string Where, int Line, string Masked)>();
        var scanned = 0;
        foreach (var arg in roots)
        {
            if (arg.StartsWith("--history=", StringComparison.Ordinal)) { History(arg[10..], findings); continue; }
            foreach (var file in Files(arg))
            {
                var name = Path.GetFileName(file);
                if (SecretFileExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
                    findings.Add(("key or certificate file", Path.GetRelativePath(arg, file), 0, Path.GetExtension(file)));
                if (new FileInfo(file).Length > 20 * 1024 * 1024) continue;
                byte[] head;
                using (var stream = File.OpenRead(file)) { head = new byte[Math.Min(4096, stream.Length)]; stream.ReadExactly(head); }
                if (Array.IndexOf(head, (byte)0) >= 0) continue;
                scanned++;
                var line = 0;
                foreach (var text in File.ReadLines(file))
                {
                    line++;
                    if (text.Length > 4000) continue;
                    foreach (var rule in Rules)
                        if (rule.Pattern.Match(text) is { Success: true } match)
                            findings.Add((rule.Kind, Path.GetRelativePath(arg, file), line, Mask(match.Value)));
                }
            }
        }
        foreach (var group in findings.GroupBy(f => f.Kind))
            Console.WriteLine($"{group.Key}: {group.Count()}");
        File.WriteAllText(reportPath, JsonSerializer.Serialize(new
        {
            scannedAt = DateTimeOffset.UtcNow, filesScanned = scanned, findings = findings.Count,
            items = findings.Select(f => new { kind = f.Kind, where = f.Where, line = f.Line, masked = f.Masked })
        }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"SECRETS {(findings.Count == 0 ? "PASS" : "FAIL")}: {scanned} files, {findings.Count} findings");
        return findings.Count == 0 ? 0 : 1;
    }

    private static IEnumerable<string> Files(string root) =>
        Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
            .Where(f => !Path.GetRelativePath(root, f).Split(Path.DirectorySeparatorChar).Any(p => SkippedFolders.Contains(p, StringComparer.OrdinalIgnoreCase)));

    private static string Mask(string value) => (value.Length <= 6 ? "***" : value[..4] + "***") + $" ({value.Length} chars)";

    /// <summary>Added lines of every commit of every branch and tag.</summary>
    private static void History(string repository, List<(string, string, int, string)> findings)
    {
        var start = new ProcessStartInfo("git", "-C \"" + repository + "\" log --all -p -U0 --no-color --no-ext-diff --text")
        {
            RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8
        };
        using var process = Process.Start(start) ?? throw new IOException("git did not start");
        string commit = "", file = "";
        string? text;
        while ((text = process.StandardOutput.ReadLine()) is not null)
        {
            if (text.StartsWith("commit ", StringComparison.Ordinal) && text.Length >= 47) { commit = text[7..19]; continue; }
            if (text.StartsWith("+++ ", StringComparison.Ordinal)) { file = text[4..]; continue; }
            if (text.Length is 0 or > 4000 || text[0] != '+') continue;
            foreach (var rule in Rules)
                if (rule.Pattern.Match(text) is { Success: true } match)
                    findings.Add((rule.Kind, $"history {commit} {file}", 0, Mask(match.Value)));
        }
        process.WaitForExit();
    }
}
