using System.IO;
using System.Security.Cryptography;
using System.Text;
using ExileCore.Core;
using ExileCore.Core.Security;

namespace ExileCore.Tests;

/// <summary>Offline checks of the production-readiness work: data migration, safe archives and parsers, signed manifests.</summary>
internal static class Stage17Tests
{
    internal static int Run(string repository, string outputDirectory)
    {
        Directory.CreateDirectory(outputDirectory);
        var report = new StringBuilder();
        var failed = 0;
        void Check(bool ok, string what, string? detail = null)
        {
            if (!ok) failed++;
            report.AppendLine($"{(ok ? "PASS" : "FAIL")} {what}{(detail is null ? "" : " :: " + detail)}");
        }

        Migration(Check);
        Security(repository, Check);

        File.WriteAllText(Path.Combine(outputDirectory, "stage17-tests.txt"), report.ToString());
        Console.Write(report.ToString());
        Console.WriteLine(failed == 0 ? "STAGE17 PASS" : $"STAGE17 FAIL {failed}");
        return failed == 0 ? 0 : 1;
    }

    private static string Temp(string name)
    {
        var path = Path.Combine(Path.GetTempPath(), $"exilecore-s17-{name}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Migration(Action<bool, string, string?> check)
    {
        var root = Temp("migration");
        try
        {
            var legacy = Path.Combine(root, "old");
            var target = Path.Combine(root, "new");
            Directory.CreateDirectory(Path.Combine(legacy, "cache"));
            Directory.CreateDirectory(Path.Combine(legacy, "localization", "ru-RU"));
            Directory.CreateDirectory(Path.Combine(legacy, "localization", "work"));
            Directory.CreateDirectory(Path.Combine(legacy, "updates", "downloads"));
            File.WriteAllText(Path.Combine(legacy, "hub-builds.json"), "{\"builds\":[1,2,3]}");
            File.WriteAllText(Path.Combine(legacy, "settings.json"), "{\"ApplicationLanguage\":\"ru-RU\"}");
            File.WriteAllText(Path.Combine(legacy, "settings.json.corrupt-20260101"), "bad");
            File.WriteAllText(Path.Combine(legacy, "cache", "stats.json"), "{}");
            File.WriteAllText(Path.Combine(legacy, "exilelens.log"), "log");
            File.WriteAllText(Path.Combine(legacy, "localization", "ru-RU", "manifest.json"), "{}");
            File.WriteAllText(Path.Combine(legacy, "localization", "work", "big.bin"), "x");
            File.WriteAllText(Path.Combine(legacy, "updates", "downloads", "a.zip"), "x");
            File.WriteAllText(Path.Combine(legacy, "updates", "state.json"), "{}");

            check(UserDataMigration.Run(Path.Combine(root, "missing"), target) is null, "Migration: a missing former folder is not an error", null);
            var first = UserDataMigration.Run(legacy, target);
            check(first is { Copied: 4, Failed: 0 }, "Migration: user data, language pack and runtime updates are copied", first is null ? "no report" : $"copied {first.Copied}");
            check(File.ReadAllText(Path.Combine(target, "settings.json")).Contains("ru-RU"), "Migration: the language preference moved", null);
            check(!File.Exists(Path.Combine(target, "cache", "stats.json")) && !File.Exists(Path.Combine(target, "exilelens.log")),
                "Migration: caches and logs are not copied", null);
            check(!File.Exists(Path.Combine(target, "localization", "work", "big.bin")) && !File.Exists(Path.Combine(target, "updates", "downloads", "a.zip"))
                && !File.Exists(Path.Combine(target, "settings.json.corrupt-20260101")), "Migration: work folders, downloads and corrupt copies are skipped", null);
            check(File.Exists(Path.Combine(legacy, "hub-builds.json")) && Directory.Exists(Path.Combine(legacy, "cache")),
                "Migration: the former folder is not changed or deleted", null);
            check(File.Exists(Path.Combine(target, UserDataMigration.MarkerFile(legacy))) && File.Exists(Path.Combine(target, UserDataMigration.ReportFile(legacy))),
                "Migration: marker and report are written", null);

            var second = UserDataMigration.Run(legacy, target);
            check(second is null, "Migration: a second run does nothing (idempotent)", null);
            check(Directory.GetFiles(target, "*", SearchOption.AllDirectories).Count(f => f.EndsWith("hub-builds.json")) == 1,
                "Migration: no duplicated builds", null);

            // conflict: the new folder already holds different data; it must win and the former copy must be kept beside it
            var target2 = Path.Combine(root, "new2");
            Directory.CreateDirectory(target2);
            File.WriteAllText(Path.Combine(target2, "hub-builds.json"), "{\"builds\":[\"newer\"]}");
            var conflict = UserDataMigration.Run(legacy, target2);
            check(conflict is { Conflicts: 1 } && File.ReadAllText(Path.Combine(target2, "hub-builds.json")).Contains("newer"),
                "Migration: newer data of ExileDock is never overwritten", conflict?.Conflicts.ToString());
            check(File.ReadAllText(Path.Combine(target2, UserDataMigration.ConflictFolder(legacy), "hub-builds.json")).Contains("[1,2,3]"),
                "Migration: on a conflict both versions are kept", null);

            // both former names present: the newer folder wins, the older one only adds what is missing
            var profile = Path.Combine(root, "profile");
            var middle = Path.Combine(profile, UserDataMigration.LegacyFolderNames[0]);
            var oldest = Path.Combine(profile, UserDataMigration.LegacyFolderNames[1]);
            Directory.CreateDirectory(middle);
            Directory.CreateDirectory(oldest);
            File.WriteAllText(Path.Combine(middle, "hub-builds.json"), "middle");
            File.WriteAllText(Path.Combine(oldest, "hub-builds.json"), "oldest");
            File.WriteAllText(Path.Combine(oldest, "learning-state.json"), "{}");
            var target3 = Path.Combine(profile, "ExileDock");
            var both = UserDataMigration.RunAll(profile, target3);
            check(both.Count == 2 && File.ReadAllText(Path.Combine(target3, "hub-builds.json")) == "middle" &&
                  File.Exists(Path.Combine(target3, "learning-state.json")) &&
                  File.ReadAllText(Path.Combine(target3, UserDataMigration.ConflictFolder(oldest), "hub-builds.json")) == "oldest",
                "Migration: from two former names the newer data wins and nothing is lost", $"{both.Count} reports");
            check(UserDataMigration.RunAll(profile, target3).Count == 0, "Migration: both former folders are migrated once", null);

            // the newer former folder had already taken the older one over: the older one is not read again
            File.WriteAllText(Path.Combine(middle, UserDataMigration.MarkerFile(oldest)), "{}");
            var target4 = Path.Combine(profile, "second");
            var one = UserDataMigration.RunAll(profile, target4);
            check(one.Count == 1 && !File.Exists(Path.Combine(target4, "learning-state.json")) &&
                  !File.Exists(Path.Combine(target4, UserDataMigration.MarkerFile(oldest))),
                "Migration: data the newer folder already took over is not brought back from the oldest one", null);

            // three former names: the newest one had taken over the oldest, so only the two newer folders are read
            var chain = Path.Combine(root, "chain");
            var folders = UserDataMigration.LegacyFolderNames.Select(n => Path.Combine(chain, n)).ToArray();
            foreach (var folder in folders) Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folders[0], "hub-builds.json"), "newest");
            File.WriteAllText(Path.Combine(folders[0], UserDataMigration.MarkerFile(folders[2])), "{}");
            File.WriteAllText(Path.Combine(folders[1], "gear-history.json"), "{}");
            File.WriteAllText(Path.Combine(folders[2], "learning-state.json"), "{}");
            var target5 = Path.Combine(chain, "ExileDock");
            var chained = UserDataMigration.RunAll(chain, target5);
            check(folders.Length == 3 && chained.Count == 2 && File.ReadAllText(Path.Combine(target5, "hub-builds.json")) == "newest" &&
                  File.Exists(Path.Combine(target5, "gear-history.json")) && !File.Exists(Path.Combine(target5, "learning-state.json")),
                "Migration: three former names, newest first, nothing already taken over is read again", $"{chained.Count} reports");
        }
        finally { try { Directory.Delete(root, true); } catch (IOException) { } }
    }

    private static void Security(string repository, Action<bool, string, string?> check)
    {
        // ---- licence texts: every component that names a licence file has it, and none is empty
        {
            var missing = new List<string>();
            var componentList = Path.Combine(repository, "docs", "legal", "non-nuget-components.json");
            using var components = System.Text.Json.JsonDocument.Parse(File.ReadAllText(componentList));
            foreach (var item in components.RootElement.GetProperty("components").EnumerateArray())
            {
                if (!item.TryGetProperty("licenseFile", out var file) || file.ValueKind != System.Text.Json.JsonValueKind.String) continue;
                var path = Path.Combine(repository, file.GetString()!.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(path) || new FileInfo(path).Length < 200) missing.Add(file.GetString()!);
            }
            check(missing.Count == 0, "Licences: every licence file named in the component list exists", string.Join(", ", missing));
            var unresolved = components.RootElement.GetProperty("components").EnumerateArray()
                .Where(c => c.TryGetProperty("distributed", out var d) && d.ValueKind == System.Text.Json.JsonValueKind.True
                    && c.TryGetProperty("license", out var l) && (l.GetString() ?? "").Contains("licence text is not", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.GetProperty("name").GetString()).ToList();
            check(unresolved.Count == 0, "Licences: no distributed component lacks its licence text", string.Join(", ", unresolved));
        }
        // ---- links
        check(ExternalLinks.TryNormalize("https://www.pathofexile.com/trade2/search/poe2/Standard", out _), "Links: an https link is accepted", null);
        check(!ExternalLinks.TryNormalize("file:///C:/Windows/System32/calc.exe", out _) && !ExternalLinks.TryNormalize("javascript:alert(1)", out _)
            && !ExternalLinks.TryNormalize("ms-msdt:/id", out _) && !ExternalLinks.TryNormalize("calc.exe", out _), "Links: files, scripts, other schemes and commands are refused", null);
        check(ExternalLinks.TryNormalize("https://example.com/a\"&calc&\"b", out var quoted) && !quoted!.Contains('"') && !quoted.Contains(' '),
            "Links: quotes and spaces are escaped", quoted);
        check(!ExternalLinks.TryNormalize("https://user:pass@example.com/", out _), "Links: credentials in a link are refused", null);

        // ---- an older signed release is not installed over a newer program
        {
            var folder = Directory.CreateTempSubdirectory("p2h-downgrade-").FullName;
            try
            {
                var archive = Path.Combine(folder, "ExileDock-old.zip");
                using (var zip = System.IO.Compression.ZipFile.Open(archive, System.IO.Compression.ZipArchiveMode.Create))
                    zip.CreateEntry("readme.txt");
                var archived = File.ReadAllBytes(archive);
                using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
                var description = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new ExileCore.Core.Updates.ApplicationManifest(1, "1.0.0",
                    new string('a', 40), "win-x64", archived.Length, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(archived))));
                File.WriteAllBytes(archive + ".manifest.json", description);
                File.WriteAllBytes(archive + ".manifest.sig", key.SignData(description, System.Security.Cryptography.HashAlgorithmName.SHA256,
                    System.Security.Cryptography.DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
                var rollback = new ExileCore.Core.Updates.ApplicationManifest(1, "0.0.0", new string('b', 40), "win-x64", 1, new string('0', 64));
                string Install(Version? current)
                {
                    try
                    {
                        ExileCore.Core.Updates.PortableApplication.InstallAsync(archive, Path.Combine(folder, "apps"), rollback,
                            key.ExportSubjectPublicKeyInfoPem(), null, default, installed: current).GetAwaiter().GetResult();
                        return "installed";
                    }
                    catch (InvalidDataException ex) { return ex.Message; }
                }
                var newer = Install(new Version(3, 1, 0));
                var same = Install(new Version(1, 0, 0));
                check(newer.Contains("понижение версии") && !same.Contains("понижение версии") && same != "installed",
                    "Update: a signed but older release is refused", newer);
            }
            finally { Directory.Delete(folder, true); }
        }

        // ---- the default name of a build follows the interface language, also for the very first build of an empty profile
        {
            var before = ExileCore.Core.Localization.UiLanguage.Current;
            try
            {
                ExileCore.App.Services.UiLocalizer.LoadResources();
                ExileCore.Core.Localization.UiLanguage.Set("en-US");
                var english = new ExileCore.App.Hub.HubBuild().Name;
                ExileCore.Core.Localization.UiLanguage.Set("ru-RU");
                check(english == "New build" && new ExileCore.App.Hub.HubBuild().Name == "Новый билд",
                    "Localization: a new build is named in the interface language", english);
            }
            finally { ExileCore.Core.Localization.UiLanguage.Set(before); }
        }

        // ---- release policy
        var developer = new ReleasePolicy(DistributionProfile.Developer);
        var beta = new ReleasePolicy(DistributionProfile.PublicBeta);
        var stable = new ReleasePolicy(DistributionProfile.PublicStable);
        var internalTest = new ReleasePolicy(DistributionProfile.InternalTest);
        check(developer.LiveTradeApi && developer.LanguagePackBuilder, "Policy: a developer build has every feature", null);
        check(internalTest.LiveTradeApi && !internalTest.LanguagePackBuilder, "Policy: an internal test build has no extraction tools", null);
        check(!beta.LiveTradeApi && !beta.LanguagePackBuilder && beta.RequiresClearedLanguagePack
            && !stable.LiveTradeApi && !stable.LanguagePackBuilder && stable.RequiresClearedLanguagePack,
            "Policy: a public build has no live trade API and no extraction tools", null);
        check(developer.ChatTyping && internalTest.ChatTyping && !beta.ChatTyping && !stable.ChatTyping,
            "Policy: a public build copies trade commands instead of typing them", null);
        check(ReleasePolicy.FromAssembly(typeof(Stage17Tests).Assembly).Profile == DistributionProfile.Developer, "Policy: a program without a profile is a developer build", null);
        using (var offline = new TradeClient(Path.Combine(Path.GetTempPath(), "exilecore-s17-trade-" + Guid.NewGuid().ToString("N")), live: false))
        {
            var refused = false;
            try { offline.SearchAsync("Standard", new System.Text.Json.Nodes.JsonObject()).GetAwaiter().GetResult(); }
            catch (TradeApiException) { refused = true; }
            check(refused && !offline.IsLive, "Policy: a client without the live API makes no request", null);
        }

        // ---- signed manifests
        var (privatePem, publicPem) = ManifestSigning.NewKeyPair();
        var (otherPrivate, otherPublic) = ManifestSigning.NewKeyPair();
        var now = DateTimeOffset.UtcNow;
        var manifest = new ReleaseManifest
        {
            Version = "3.0.0", Channel = "stable", Profile = "PublicStable", IssuedAt = now.AddMinutes(-1), ExpiresAt = now.AddDays(30),
            KeyId = ManifestSigning.KeyId(publicPem), Components = [new("application", "3.0.0")],
            Files = [new("a.txt", 1, "00")]
        };
        var bytes = manifest.ToBytes();
        var signature = ManifestSigning.Sign(bytes, privatePem);
        string[] stableOnly = ["stable"];
        check(ManifestSigning.Verify(bytes, signature, publicPem, now, stableOnly).Ok, "Manifest: a correct signature is accepted", null);
        var tampered = (byte[])bytes.Clone();
        tampered[tampered.Length / 2] ^= 1;
        check(!ManifestSigning.Verify(tampered, signature, publicPem, now, stableOnly).Ok, "Manifest: a changed manifest is rejected", null);
        var badSignature = (byte[])signature.Clone();
        badSignature[5] ^= 1;
        check(!ManifestSigning.Verify(bytes, badSignature, publicPem, now, stableOnly).Ok, "Manifest: a wrong signature is rejected", null);
        check(!ManifestSigning.Verify(bytes, ManifestSigning.Sign(bytes, otherPrivate), publicPem, now, stableOnly).Ok, "Manifest: a signature of another key is rejected", null);
        check(!ManifestSigning.Verify(bytes, signature, otherPublic, now, stableOnly).Ok, "Manifest: an untrusted public key is rejected", null);
        check(!ManifestSigning.Verify(bytes, signature, publicPem, now.AddDays(31), stableOnly).Ok, "Manifest: an expired manifest is rejected", null);
        check(!ManifestSigning.Verify(bytes, signature[..32], publicPem, now, stableOnly).Ok, "Manifest: a truncated signature is rejected", null);
        manifest.Channel = "beta";
        var betaBytes = manifest.ToBytes();
        var betaSignature = ManifestSigning.Sign(betaBytes, privatePem);
        check(!ManifestSigning.Verify(betaBytes, betaSignature, publicPem, now, stableOnly).Ok
            && ManifestSigning.Verify(betaBytes, betaSignature, publicPem, now, ["stable", "beta"]).Ok,
            "Manifest: the beta channel needs the user's consent", null);

        var temp = Temp("files");
        try
        {
            File.WriteAllText(Path.Combine(temp, "a.txt"), "hello");
            var listed = new ReleaseManifest { Files = [new("a.txt", 5, ManifestSigning.Sha256(Path.Combine(temp, "a.txt")))] };
            check(ManifestSigning.VerifyFiles(listed, temp).Count == 0, "Manifest: files that match are accepted", null);
            File.WriteAllText(Path.Combine(temp, "a.txt"), "hellO");
            check(ManifestSigning.VerifyFiles(listed, temp).Count == 1, "Manifest: a file with another SHA-256 is rejected", null);
            var escaping = new ReleaseManifest { Files = [new("../outside.txt", 1, "00")] };
            check(ManifestSigning.VerifyFiles(escaping, temp).Any(p => p.Contains("вне каталога")), "Manifest: a path outside the folder is rejected", null);

            // ---- signed language pack bundles
            LanguagePackBundleTests(temp, privatePem, publicPem, otherPublic, check);
        }
        finally { try { Directory.Delete(temp, true); } catch (IOException) { } }

        // ---- parsers
        var bomb = "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\">]><PathOfBuilding2><Build>&b;</Build></PathOfBuilding2>";
        var rejected = false;
        try { ExileCore.App.Hub.PobXml.Parse(bomb); } catch (System.Xml.XmlException) { rejected = true; }
        check(rejected, "Parsers: a document type declaration (entity expansion, XXE) is rejected", null);
        var external = "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e SYSTEM \"file:///C:/Windows/win.ini\">]><a>&e;</a>";
        rejected = false;
        try { ExileCore.App.Hub.PobXml.Parse(external); } catch (System.Xml.XmlException) { rejected = true; }
        check(rejected, "Parsers: an external entity is rejected", null);
    }

    private static string FakePack(string folder, string content, string tree)
    {
        Directory.CreateDirectory(folder);
        var manifest = new ExileCore.Core.Localization.PackManifest { GameVersion = "test:1", TreeVersion = tree, ContentVersion = content, Source = "test fixture" };
        foreach (var name in ExileCore.Core.Localization.GameCategory.All.Select(c => c + ".json").Append(ExileCore.Core.Localization.LanguagePack.StatsFile))
        {
            var path = Path.Combine(folder, name);
            File.WriteAllText(path, name == ExileCore.Core.Localization.LanguagePack.StatsFile ? "{}" : "[]");
            manifest.Files[name] = new() { Size = new FileInfo(path).Length, Sha256 = ExileCore.Core.Localization.LanguagePack.Checksum(path) };
        }
        File.WriteAllText(Path.Combine(folder, "manifest.json"), System.Text.Json.JsonSerializer.Serialize(manifest, new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase }));
        return folder;
    }

    private static string Bundle(string directory, string name, string packFolder, string content, string privatePem, string publicPem, bool addEvilEntry = false)
    {
        var zipPath = Path.Combine(directory, name + ".zip");
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            foreach (var file in Directory.GetFiles(packFolder)) System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, file, Path.GetFileName(file));
            if (addEvilEntry) zip.CreateEntry("../evil.json");
        }
        var manifest = new ReleaseManifest
        {
            Version = "3.0.0", Channel = "stable", IssuedAt = DateTimeOffset.UtcNow.AddMinutes(-1), ExpiresAt = DateTimeOffset.UtcNow.AddDays(30),
            KeyId = ManifestSigning.KeyId(publicPem),
            Components = [new(ExileCore.Core.Localization.LanguagePackBundle.ComponentId, content)],
            Files = [new(Path.GetFileName(zipPath), new FileInfo(zipPath).Length, ManifestSigning.Sha256(zipPath))]
        };
        var bytes = manifest.ToBytes();
        File.WriteAllBytes(zipPath + ".manifest.json", bytes);
        File.WriteAllBytes(zipPath + ".manifest.sig", ManifestSigning.Sign(bytes, privatePem));
        return zipPath;
    }

    private static void LanguagePackBundleTests(string temp, string privatePem, string publicPem, string otherPublic, Action<bool, string, string?> check)
    {
        var good = FakePack(Path.Combine(temp, "pack-good"), "content-1", "0_5");
        string[] channels = ["stable"];
        var now = DateTimeOffset.UtcNow;
        var target = Path.Combine(temp, "installed", "ru-RU");
        var zip = Bundle(temp, "good", good, "content-1", privatePem, publicPem);
        bool Rejects(Func<Task> action) { try { action().GetAwaiter().GetResult(); return false; } catch (InvalidDataException) { return true; } }

        check(Rejects(() => ExileCore.Core.Localization.LanguagePackBundle.InstallAsync(zip, target, otherPublic, "0_5", now, channels, false)),
            "Language pack: a pack signed by an untrusted key is not installed", null);
        check(!Directory.Exists(target), "Language pack: nothing is installed after a rejected pack", null);
        check(Rejects(() => ExileCore.Core.Localization.LanguagePackBundle.InstallAsync(zip, target, publicPem, "0_6", now, channels, false)),
            "Language pack: a pack for another passive tree version is not installed", null);
        check(Rejects(() => ExileCore.Core.Localization.LanguagePackBundle.InstallAsync(zip, target, publicPem, "0_5", now, channels, requireCleared: true)),
            "Language pack: a public build refuses a pack whose distribution is not cleared", null);
        var original = File.ReadAllBytes(zip);
        File.AppendAllText(zip, "x");
        check(Rejects(() => ExileCore.Core.Localization.LanguagePackBundle.InstallAsync(zip, target, publicPem, "0_5", now, channels, false)),
            "Language pack: an archive that differs from the manifest is not installed", null);
        File.WriteAllBytes(zip, original);
        var evil = Bundle(temp, "evil", good, "content-1", privatePem, publicPem, addEvilEntry: true);
        check(Rejects(() => ExileCore.Core.Localization.LanguagePackBundle.InstallAsync(evil, target, publicPem, "0_5", now, channels, false)),
            "Language pack: an archive with a path outside the folder (zip slip) is rejected", null);
        check(!File.Exists(Path.Combine(temp, "evil.json")) && !File.Exists(Path.Combine(temp, "installed", "evil.json")), "Language pack: nothing is written outside the staging folder", null);

        var installed = ExileCore.Core.Localization.LanguagePackBundle.InstallAsync(zip, target, publicPem, "0_5", now, channels, false).GetAwaiter().GetResult();
        check(installed.ContentVersion == "content-1" && ExileCore.Core.Localization.LanguagePack.TryLoad(target, out _) is not null, "Language pack: a correct signed pack is installed", null);
        var second = FakePack(Path.Combine(temp, "pack-second"), "content-2", "0_5");
        var zip2 = Bundle(temp, "second", second, "content-2", privatePem, publicPem);
        ExileCore.Core.Localization.LanguagePackBundle.InstallAsync(zip2, target, publicPem, "0_5", now, channels, false).GetAwaiter().GetResult();
        check(ExileCore.Core.Localization.LanguagePack.TryLoad(target, out _)?.Manifest.ContentVersion == "content-2", "Language pack: the update replaces the pack atomically", null);
        check(ExileCore.Core.Localization.PackInstaller.Rollback(target) && ExileCore.Core.Localization.LanguagePack.TryLoad(target, out _)?.Manifest.ContentVersion == "content-1",
            "Language pack: the previous pack can be restored", null);

        var cleared = FakePack(Path.Combine(temp, "pack-cleared"), "content-3", "0_5");
        ExileCore.Core.Localization.PackDistribution.Write(cleared, new("ru-RU", "cleared", "written permission", "REF-1", "content-3"));
        var zip3 = Bundle(temp, "cleared", cleared, "content-3", privatePem, publicPem);
        var target3 = Path.Combine(temp, "installed3", "ru-RU");
        check(ExileCore.Core.Localization.LanguagePackBundle.InstallAsync(zip3, target3, publicPem, "0_5", now, channels, requireCleared: true).GetAwaiter().GetResult().ContentVersion == "content-3",
            "Language pack: a public build installs a pack whose distribution is cleared", null);
    }
}
