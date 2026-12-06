using System.IO;
using System.Security.Cryptography;
using System.Text;
using ExileCore.App.Hub;
using ExileCore.Core;
using ExileCore.Core.Updates;

namespace ExileCore.App.Services;

internal static class RuntimeUpdates
{
    private const string ManifestPin = "9BACFB61516DCE5039C4B1FB22647242C3C15B5C635E6F7D9EF2B2A7516A5496";
    internal static readonly RuntimeManifest Compatibility = new(1, "0.23.1", OfficialReleases.Repository,
        "7d6f530cbdab20389ff8bc6ba97a37ac27f74e41", "LuaJIT 2.1.1793275035", "win-x64",
        "exilelens-pob2-v3", "0_5", "0.5.5.10", 1, "Stable", ["PoB2-LICENSE.md", "LuaJIT-COPYRIGHT.txt"], []);

    // The previous stable release that can be installed side by side as a rollback (UI 2.0 replaces 2.12.0).
    internal static readonly ApplicationManifest RollbackRelease = new(1, "2.12.0",
        "24176d403a757d3c41b543275480969bddc4e152", "win-x64", 96903711,
        "783F1EC096800FBC086CE5F9CE58F56F91C89F135B81AD8A733B25042A1C76C7");

    internal static string Version => typeof(RuntimeUpdates).Assembly.GetName().Version?.ToString(3) ?? "?";
    internal static string BundledPath => Path.Combine(AppContext.BaseDirectory, "vendor", "pob2");
    internal static RuntimeSelection Current { get; private set; } = new(RuntimeStore.Bundled, BundledPath);
    internal static RuntimeBundlePolicy Policy => new(ManifestPin, PublisherKey(), Compatibility);
    internal static RuntimeStore Store => new(Path.Combine(AppPaths.DataDir, "updates"),
        AppPaths.DataDir, BundledPath, Policy, Version);

    internal static async Task<string> InstallPortableAsync(string archive, IProgress<int>? progress, CancellationToken token)
    {
        var exe = await PortableApplication.InstallAsync(archive, Path.Combine(AppPaths.DataDir, "updates", "applications"),
            RollbackRelease, PublisherKey(), progress, token, async (staged, ct) =>
            {
                var store = Store;
                var backup = await store.CreateBackupAsync(ct).ConfigureAwait(false);
                var restored = await store.RestoreCopyAsync(backup, staged, ct).ConfigureAwait(false);
                Directory.Move(restored, Path.Combine(staged, "profile"));
                const string launcher = "@echo off\r\nsetlocal DisableDelayedExpansion\r\n" +
                    "set \"EXILECORE_DATA_HOME=%~dp0profile\"\r\nset \"EXILECORE_POB2_HOME=\"\r\n" +
                    "start \"\" \"%~dp0ExileDock.exe\"\r\n";
                await File.WriteAllTextAsync(Path.Combine(staged, "Start-Isolated.cmd"), launcher, ct).ConfigureAwait(false);
            }, installed: System.Version.TryParse(Version, out var current) ? current : null).ConfigureAwait(false);
        return Path.Combine(Path.GetDirectoryName(exe)!, "Start-Isolated.cmd");
    }

    internal static async Task SelectOnStartupAsync()
    {
        try
        {
            Current = await Task.Run(() => Store.StartAsync(CheckHealthAsync, CancellationToken.None))
                .ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppPaths.Log("update startup fallback: " + ex.Message);
            Current = new(RuntimeStore.Bundled, BundledPath, "Не удалось прочитать состояние обновления. Запущен комплект из дистрибутива.");
        }
    }

    internal static async Task CheckHealthAsync(VerifiedRuntime candidate, CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture != System.Runtime.InteropServices.Architecture.X64)
            throw new InvalidOperationException("Проверка runtime требует ExileDock для Windows x64.");
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        await VerifyGameDataAsync(token).ConfigureAwait(false);
        var runtime = new PobRuntime(candidate.Path);
        using var resource = typeof(RuntimeUpdates).Assembly.GetManifestResourceStream("ExileCore.UpdateSmokeBuild.xml") ??
            throw new InvalidOperationException("Контрольный билд отсутствует.");
        using var reader = new StreamReader(resource);
        var xml = await reader.ReadToEndAsync(token).ConfigureAwait(false);
        var main = await runtime.CalculateDetailedAsync(xml, token).ConfigureAwait(false);
        var calcs = (await runtime.CalculateCalcsAsync(xml, token).ConfigureAwait(false)).Result;
        var original = (await runtime.CalculateOptimizerAsync(new(xml), token).ConfigureAwait(false)).Result;
        const string ring = "Rarity: RARE\nExileCore Update Control\nRuby Ring\nImplicits: 1\n+25% to Fire Resistance\n+14 to maximum Life";
        var edited = (await runtime.CalculateOptimizerAsync(new(xml, "item", Item: ring, Slot: "Ring 1"), token)
            .ConfigureAwait(false)).Result;
        var values = new[] { OptimizerMetric.Get(original.Outputs, "Life"),
            OptimizerMetric.Get(original.Outputs, "CombinedDPS"), OptimizerMetric.Get(edited.Outputs, "Life"),
            OptimizerMetric.Get(edited.Outputs, "FireResist") };
        if (main.SkillName != "Fireball" || !string.Equals(original.Lua, candidate.Manifest.LuaJit, StringComparison.Ordinal) ||
            calcs.Commit != candidate.Manifest.SourceCommit || calcs.Runtime != candidate.Manifest.Runtime ||
            original.Runtime != candidate.Manifest.Runtime || calcs.Actors.All(x => x.Actor != "Player" || x.Sections.Count == 0) ||
            values[0] != 872 || values[1] is not double dps || Math.Abs(dps - 66.390609156389) > 1e-5 ||
            values[2] != 886 || values[3] != -25)
            throw new InvalidDataException("Расчётная схема или контрольные значения PoB2 отличаются.");
        AppPaths.Log($"runtime update health: {candidate.Manifest.Runtime}, checks passed in {stopwatch.ElapsedMilliseconds} ms");
    }

    private static async Task VerifyGameDataAsync(CancellationToken token)
    {
        var data = Path.Combine(AppContext.BaseDirectory, "hub", "site");
        // The tree JSON is checked as UTF-8 text because Git may convert line endings on Windows.
        var tree = (await File.ReadAllTextAsync(Path.Combine(data, "poe2-skilltree.json"), token)
            .ConfigureAwait(false)).Replace("\r", "");
        var treeHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(tree)));
        await using var craft = File.OpenRead(Path.Combine(data, "craft-rules-v1.json"));
        var craftHash = Convert.ToHexString(await SHA256.HashDataAsync(craft, token).ConfigureAwait(false));
        if (treeHash != "B52BE9C4F17E4114064255EF1B8C58292E9DB0E395D95AF235A8D3FEF0D44642" ||
            craftHash != "7D9735375AF3FAF707C220F9DC012FCEFDA77D834C5BA01B9F5F271EB29A26F3")
            throw new InvalidDataException("Дерево или набор правил крафта отличается от проверенного среза.");
    }

    internal static string? PublisherKey()
    {
        using var stream = typeof(RuntimeUpdates).Assembly.GetManifestResourceStream("ExileCore.UpdatePublisher.pem");
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
