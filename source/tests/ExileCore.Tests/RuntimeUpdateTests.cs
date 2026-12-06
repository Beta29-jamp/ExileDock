using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExileCore.App.Services;
using ExileCore.Core.Updates;

internal static partial class RuntimeUpdateTests
{
    internal static async Task<int> Run(string archive, string runtime, string output, string? application)
    {
        Directory.CreateDirectory(output);
        var log = Path.Combine(output, "runtime-updates.txt");
        void Record(string message)
        {
            Console.WriteLine(message);
            File.AppendAllText(log, message + Environment.NewLine);
        }
        void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            Record("PASS " + message);
        }
        static async Task<bool> Blocks(Func<Task> operation)
        {
            try { await operation(); return false; }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or
                InvalidOperationException or OperationCanceledException) { return true; }
        }

        try
        {
            var root = Path.Combine(output, "store");
            var data = Directory.CreateDirectory(Path.Combine(output, "profile")).FullName;
            var builds = Path.Combine(data, "hub-builds.json");
            await File.WriteAllTextAsync(builds, "[{\"Name\":\"Original\"}]");
            var store = new RuntimeStore(root, data, runtime, RuntimeUpdates.Policy, RuntimeUpdates.Version);
            var watch = Stopwatch.StartNew();
            var id = await store.StageAsync(archive, RuntimeUpdates.CheckHealthAsync, null, default);
            var stageMs = watch.Elapsed.TotalMilliseconds;
            Check(store.Read().Active == RuntimeStore.Bundled && store.Installed().Contains(id), "real archive staged with SHA-256 and native health checks");
            var backup = await store.ScheduleAsync(id, default);
            Check(store.Read() is { Active: RuntimeStore.Bundled } && store.Read().Pending == id, "scheduling preserves the current selection");
            await File.WriteAllTextAsync(builds, "[{\"Name\":\"Later edit\"}]");
            watch.Restart();
            var active = await store.StartAsync(RuntimeUpdates.CheckHealthAsync, default);
            var activateMs = watch.Elapsed.TotalMilliseconds;
            Check(active.Id == id && store.Read() is { Pending: null, Trial: false, Previous: RuntimeStore.Bundled },
                "real archive activates only after restart health check");
            Check((await File.ReadAllTextAsync(builds)).Contains("Later edit") &&
                Directory.GetDirectories(store.BackupDirectory).Length == 2, "a fresh pre-activation backup includes the latest profile without overwriting it");
            var exported = await store.RestoreCopyAsync(backup, output, default);
            Check((await File.ReadAllTextAsync(Path.Combine(exported, "hub-builds.json"))).Contains("Original") &&
                (await File.ReadAllTextAsync(builds)).Contains("Later edit"), "backup restores into a separate verified profile");
            await store.ScheduleAsync(RuntimeStore.Bundled, default);
            var failed = await store.StartAsync((_, _) => throw new InvalidDataException("Injected health failure"), default);
            Check(failed.Id == id && failed.Notice is not null && store.Read().Pending is null,
                "health failure automatically keeps the previous active selection");
            await store.ScheduleAsync(RuntimeStore.Bundled, default);
            var state = Path.Combine(root, "active.json");
            await File.WriteAllTextAsync(state, JsonSerializer.Serialize(store.Read() with { Trial = true }));
            var recovered = await store.StartAsync((_, _) => throw new InvalidOperationException("Interrupted health must not rerun"), default);
            Check(recovered.Id == id && !store.Read().Trial && store.Read().Pending is null,
                "interrupted trial clears the pending pointer and preserves the previous runtime");
            await store.ScheduleAsync(RuntimeStore.Bundled, default);
            Check((await store.StartAsync(RuntimeUpdates.CheckHealthAsync, default)).Id == RuntimeStore.Bundled,
                "manual rollback restores the original bundled runtime");

            using (var locked = new FileStream(Path.Combine(root, "operation.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Check(await Blocks(() => store.CreateBackupAsync(default)), "a competing writer cannot start another update");
            using (var cancel = new CancellationTokenSource())
            {
                cancel.Cancel();
                Check(await Blocks(() => store.StageAsync(archive, (_, _) => Task.CompletedTask, null, cancel.Token)) &&
                    store.Read().Active == RuntimeStore.Bundled, "cancelled staging leaves the active version intact");
            }

            await File.AppendAllTextAsync(Path.Combine(root, "versions", id, "driver.lua"), "tampered");
            Check(await Blocks(() => store.ScheduleAsync(id, default)), "changed installed Lua files cannot be scheduled");
            await File.AppendAllTextAsync(Path.Combine(store.BackupDirectory, backup, "hub-builds.json"), "tampered");
            Check(await Blocks(() => store.RestoreCopyAsync(backup, output, default)), "corrupted backups cannot be restored");

            var fixture = Path.Combine(output, "malformed.zip");
            var malformed = new (string Name, int Attributes)[]
            {
                ("../outside.txt", 0), ("/absolute.lua", 0), ("aux.lua", 0), ("unsafe.lua", unchecked((int)0xA0000000)),
                ("reparse.lua", 0x400), ("file/../escape.lua", 0), ("file.lua:stream", 0)
            };
            foreach (var row in malformed)
            {
                TinyZip(fixture, [(row.Name, "test", row.Attributes)]);
                Check(await Blocks(() => store.StageAsync(fixture, (_, _) => throw new Exception("Unauthenticated code reached health"), null, default)),
                    "unsafe ZIP entry rejected: " + row.Name);
            }

            TinyZip(fixture, [("File.lua", "a", 0), ("file.lua", "a", 0)]);
            Check(await Blocks(() => store.StageAsync(fixture, (_, _) => throw new Exception("Duplicate reached health"), null, default)),
                "case-insensitive duplicate ZIP entries rejected");
            TinyZip(fixture, [("runtime-manifest.json", "{}", 0)]);
            Check(await Blocks(() => store.StageAsync(fixture, (_, _) => throw new Exception("Untrusted manifest reached health"), null, default)),
                "an untrusted manifest cannot reach health testing");

            using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signedPolicy = new RuntimeBundlePolicy(null, key.ExportSubjectPublicKeyInfoPem(), RuntimeUpdates.Compatibility);
            var synthetic = new[] { "driver.lua", "calcs.lua", "optimizer.lua", "PoB2-COMMIT.txt", "PoB2-LICENSE.md", "LuaJIT-COPYRIGHT.txt",
                "runtime/luajit.exe", "runtime/lua51.dll", "src/HeadlessWrapper.lua", "src/Modules/Calcs.lua" };
            var known = GetManifest(synthetic);
            byte[] Describe(RuntimeManifest manifest) => JsonSerializer.SerializeToUtf8Bytes(manifest);
            void SignZip(RuntimeManifest value, bool wrong, bool extra)
            {
                var json = Describe(value);
                var signature = key.SignData(json, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                if (wrong) signature[0] ^= 1;
                using var zip = new ZipArchive(File.Create(fixture), ZipArchiveMode.Create);
                using (var output = zip.CreateEntry("runtime-manifest.json").Open()) output.Write(json);
                using (var output = zip.CreateEntry("runtime-manifest.sig").Open()) output.Write(signature);
                foreach (var name in synthetic)
                    using (var output = zip.CreateEntry(name).Open()) output.Write("test"u8);
                if (extra) using (var output = zip.CreateEntry("unexpected.exe").Open()) output.Write("inert"u8);
            }

            SignZip(known, false, false);
            var signed = await RuntimeBundle.ExtractAsync(fixture, Path.Combine(output, "signed-files"), signedPolicy, null, default);
            Check(signed.Manifest.Runtime == RuntimeUpdates.Compatibility.Runtime, "ECDSA publisher signature permits exactly the declared package");
            SignZip(known, true, false);
            Check(await Blocks(() => RuntimeBundle.ExtractAsync(fixture, Path.Combine(output, "wrong-signature"), signedPolicy, null, default)),
                "changed publisher signature is rejected");
            SignZip(known, false, true);
            Check(await Blocks(() => RuntimeBundle.ExtractAsync(fixture, Path.Combine(output, "wrong-files"), signedPolicy, null, default)),
                "unexpected entries are rejected even with a trusted signed manifest");
            SignZip(known with { Tree = "version outside the matrix" }, false, false);
            Check(await Blocks(() => RuntimeBundle.ExtractAsync(fixture, Path.Combine(output, "schema-mismatch"), signedPolicy, null, default)),
                "trusted signature does not bypass dependency checks");

            Check(await Blocks(() => PortableApplication.InstallAsync(fixture, Path.Combine(root, "applications"),
                RuntimeUpdates.RollbackRelease, null, null, default)), "untrusted application cannot be unpacked");
            if (application is not null)
            {
                var installed = await PortableApplication.InstallAsync(application, Path.Combine(root, "applications"),
                    RuntimeUpdates.RollbackRelease, null, null, default);
                Check(File.Exists(installed) && FileVersionInfo.GetVersionInfo(installed).ProductVersion ==
                    RuntimeUpdates.RollbackRelease.Application + "+" + RuntimeUpdates.RollbackRelease.Commit &&
                    Directory.Exists(runtime), "trusted application ZIP installs side-by-side and preserves the original runtime");
                var launcher = await RuntimeUpdates.InstallPortableAsync(application, null, default);
                Check(File.Exists(launcher) && (await File.ReadAllTextAsync(launcher)).Contains("EXILECORE_DATA_HOME") &&
                    Directory.Exists(Path.Combine(Path.GetDirectoryName(launcher)!, "profile")),
                    "portable initialization provisions a separate verified profile and an explicit launcher");
            }

            var listing = Encoding.UTF8.GetBytes("""
                [{"tag_name":"vA","published_at":null,"draft":false,"prerelease":false,"assets":[{"id":1,"name":"demo.zip","size":20}]},
                 {"tag_name":"vB","published_at":null,"draft":false,"prerelease":true,"assets":[]},
                 {"tag_name":"vC","published_at":null,"draft":true,"prerelease":false,"assets":[]}]
                """);
            Check(OfficialReleases.Parse(listing, preview: false).Count == 1 &&
                OfficialReleases.Parse(listing, preview: true).Count == 2, "official catalog filters draft and preview metadata");
            Check(OfficialReleases.IsTrustedAssetRedirect(new Uri("https://release-assets.githubusercontent.com/github-production-release-asset/file")) &&
                !OfficialReleases.IsTrustedAssetRedirect(new Uri("http://release-assets.githubusercontent.com/file")) &&
                !OfficialReleases.IsTrustedAssetRedirect(new Uri("https://release-assets.githubusercontent.com.invalid/file")) &&
                !OfficialReleases.IsTrustedAssetRedirect(new Uri("https://release-assets.githubusercontent.com:444/file")),
                "redirect policy rejects non-HTTPS, unapproved hosts and unexpected ports");
            Check(!OfficialReleases.CanDownload(new OfficialAsset(1, "sample.zip", 200, null)) &&
                OfficialReleases.CanDownload(new OfficialAsset(1, "sample.zip", 200, "sha256:" + new string('A', 64))),
                "download requires an authoritative size and SHA-256");
            await File.WriteAllTextAsync(Path.Combine(output, "runtime-update-benchmark.json"),
                JsonSerializer.Serialize(new { stageMs, activateMs, Runtime = RuntimeUpdates.Compatibility.Runtime }));
            CaptureUpdateCenter(output, Check);
            return 0;
        }
        catch (Exception ex)
        {
            Record("FAIL " + ex);
            return 1;
        }
    }

    private static void TinyZip(string path, (string Name, string Content, int Attributes)[] files)
    {
        using var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create);
        foreach (var item in files)
        {
            var entry = zip.CreateEntry(item.Name);
            entry.ExternalAttributes = item.Attributes;
            using var data = entry.Open();
            data.Write(Encoding.UTF8.GetBytes(item.Content));
        }
    }

    private static RuntimeManifest GetManifest(string[] names) => RuntimeUpdates.Compatibility with
        { Files = names.Select(name => new BundleFile(name, 4, Convert.ToHexString(SHA256.HashData("test"u8)))).ToArray() };
}
