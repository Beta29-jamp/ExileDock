using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Xml;
using ExileCore.Core;
using ExileCore.App.Services;

namespace ExileCore.App.Hub;

internal sealed class PobRuntime
{
    private const string ResultPrefix = "EXILELENS_RESULT ";
    private const int AccessViolation = unchecked((int)0xC0000005);
    /// <summary>Bound retries to native process and known headless bootstrap failures.</summary>
    private const int LaunchLimit = 3;
    private readonly string _root;

    internal PobRuntime(string? root = null)
        => _root = root ?? Environment.GetEnvironmentVariable("EXILECORE_POB2_HOME")
            ?? RuntimeUpdates.Current.Path;

    internal bool IsAvailable => File.Exists(Path.Combine(_root, "runtime", "luajit.exe"))
        && File.Exists(Path.Combine(_root, "src", "HeadlessWrapper.lua"))
        && File.Exists(Path.Combine(_root, "driver.lua"));

    internal async Task<List<HubStat>> CalculateAsync(string xml, CancellationToken ct)
        => (await CalculateDetailedAsync(xml, ct).ConfigureAwait(false)).Stats!;

    internal async Task<PobCalculation> CalculateDetailedAsync(string xml, CancellationToken ct, Action<string>? captureRaw = null)
        => (await RunAsync<PobCalculation>(xml, "driver.lua", ResultPrefix,
            result => result.Stats is { Count: > 0 }, result => result.Error, ct, captureRaw).ConfigureAwait(false)).Result;

    internal Task<PobProcessResult<CalcsResult>> CalculateCalcsAsync(string xml, CancellationToken ct, Action? onLaunch = null)
        => RunAsync<CalcsResult>(xml, "calcs.lua", "EXILELENS_CALCS ",
            result => result.Actors is { Count: > 0 }, result => result.Error, ct, onLaunch: onLaunch);

    internal Task<PobProcessResult<OptimizerOutput>> CalculateOptimizerAsync(OptimizerRequest request, CancellationToken ct, Action? onLaunch = null)
    {
        // PoB2 answers an empty, cut or foreign text with the numbers of a default character, which would look like a result.
        if (!IsBuildXml(request.Xml)) return Task.FromException<PobProcessResult<OptimizerOutput>>(
            new InvalidOperationException("Билд повреждён или это не билд PoB2: расчёт не запускался."));
        return RunAsync<OptimizerOutput>(JsonSerializer.Serialize(request), "optimizer.lua", "EXILELENS_OPTIMIZER ",
            result => result.Outputs is { Count: > 0 }, result => result.Error, ct, onLaunch: onLaunch,
            // A batch loads the build once per candidate, so it gets time in proportion.
            seconds: 30 + 10 * (request.Candidates?.Length ?? 0));
    }

    /// <summary>A complete XML document whose root is a PoB2 build.</summary>
    private static bool IsBuildXml(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return false;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml.Trim()),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, CheckCharacters = false, XmlResolver = null });
            reader.MoveToContent();
            var isBuild = reader.NodeType == XmlNodeType.Element && reader.Name.StartsWith("PathOfBuilding", StringComparison.Ordinal);
            while (reader.Read()) { } // a cut document fails here
            return isBuild;
        }
        catch (XmlException) { return false; }
    }

    private async Task<PobProcessResult<T>> RunAsync<T>(string xml, string script, string prefix, Func<T, bool> valid,
        Func<T, string?> error, CancellationToken ct, Action<string>? captureRaw = null, Action? onLaunch = null,
        int seconds = 30) where T : class
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await CalculateOnceAsync(xml, script, prefix, valid, error, ct, captureRaw, onLaunch, seconds)
                    .ConfigureAwait(false);
            }
            catch (Exception ex) when (attempt < LaunchLimit && ex is NativeAccessViolationException or HeadlessStartupException)
            {
                // A fresh process cannot reuse a half-initialized headless state.
                AppPaths.Log($"pob2 calculation: {ex.GetType().Name}; retrying in a fresh process (launch {attempt + 1} of {LaunchLimit})");
            }
        }
    }

    private async Task<PobProcessResult<T>> CalculateOnceAsync<T>(string xml, string script, string prefix,
        Func<T, bool> valid, Func<T, string?> error, CancellationToken ct,
        Action<string>? captureRaw, Action? onLaunch, int seconds) where T : class
    {
        ct.ThrowIfCancellationRequested();
        if (!IsAvailable || !File.Exists(Path.Combine(_root, script)))
            throw new InvalidOperationException("Компонент расчёта PoB2 отсутствует в сборке.");
        var elapsed = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token = timeout.Token;
        var info = new ProcessStartInfo
        {
            FileName = Path.Combine(_root, "runtime", "luajit.exe"),
            WorkingDirectory = Path.Combine(_root, "src"),
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        // The JIT compiler of this LuaJIT build is not used: with it 8 of 100 plain start-ups ended in an access violation, without it 0 of 100
        // (one process at a time, 2026-12-03). For these short-lived processes the interpreter is not slower, and the parity reference runs with it.
        info.ArgumentList.Add("-joff");
        info.ArgumentList.Add("../" + script);
        info.Environment.Remove("CI");
        info.Environment["POB_RUNTIME_DIR"] = Path.Combine(_root, "runtime");
        info.Environment["LUA_PATH"] = "../runtime/lua/?.lua;../runtime/lua/?/init.lua;./?.lua";
        info.Environment["LUA_CPATH"] = "../runtime/?.dll;../runtime/lua/?.dll";
        using var process = Process.Start(info) ?? throw new InvalidOperationException("Не удалось запустить LuaJIT.");
        onLaunch?.Invoke();
        var instrument = script is "calcs.lua" or "optimizer.lua";
        var memory = instrument ? MeasurePeakAsync(process.Id, token) : null;
        var stdout = ReadLimitedAsync(process.StandardOutput, MaxOutputChars, token);
        var stderr = ReadLimitedAsync(process.StandardError, MaxOutputChars, token);
        try
        {
            await process.StandardInput.WriteAsync(xml.AsMemory(), token).ConfigureAwait(false);
            await process.StandardInput.DisposeAsync().ConfigureAwait(false);
            await process.WaitForExitAsync(token).ConfigureAwait(false);
            var output = await stdout.ConfigureAwait(false);
            var errors = await stderr.ConfigureAwait(false);
            if (process.ExitCode == AccessViolation) throw new NativeAccessViolationException();
            var lines = output.Split('\n');
            var line = lines.LastOrDefault(s => s.StartsWith(prefix, StringComparison.Ordinal));
            var json = line?[prefix.Length..].Trim();
            if (json is not null) captureRaw?.Invoke(json);
            var result = json is null ? null : JsonSerializer.Deserialize<T>(json);
            if (process.ExitCode != 0 || result is null || !valid(result))
            {
                var reported = result is not null ? error(result) : null;
                // Evidence for a failure that cannot be reproduced on demand: what ran, how long, the size and hash of the request and the error text
                // (never the build itself).
                AppPaths.Log($"PoB2 {script} failed: exit 0x{process.ExitCode:X8}, {elapsed.ElapsedMilliseconds} ms, request {xml.Length} chars " +
                             $"sha256 {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(xml)))[..16]}, " +
                             $"reported '{reported}', stderr '{errors.Trim()[..Math.Min(errors.Trim().Length, 300)]}'" +
                             // PoB2 prints what broke its start-up to the output, not into the answer
                             (StartupProblem(lines) is { } problem ? $", PoB2 said '{problem}'" : ""));
                // "Invalid build" means the single headless frame did not finish constructing the build (seen once in a full run, never reproduced in
                // 21 later runs); like a missing loader function it is a start-up failure of the headless runtime and gets the same bounded relaunch.
                // "Missing PoB2 MAIN output" is the same symptom for a later load in the optimizer (seen once in a full run, 8 of 8 repeats passed).
                // The cause of both is not proven; a build that always fails this way is still reported after the last launch.
                if (reported?.Contains("attempt to call global 'loadBuildFromXML' (a nil value)", StringComparison.Ordinal) == true ||
                    reported?.Contains("Invalid build", StringComparison.Ordinal) == true ||
                    reported?.Contains("Missing PoB2 MAIN output", StringComparison.Ordinal) == true ||
                    // the same symptoms in the words of the other two adapters
                    reported?.Contains("PoB2 failed to start", StringComparison.Ordinal) == true ||
                    reported?.Contains("No PoB2 calculation output", StringComparison.Ordinal) == true ||
                    reported?.Contains("PoB2 did not construct a CALCS environment", StringComparison.Ordinal) == true)
                    throw new HeadlessStartupException(reported);
                throw new InvalidOperationException(reported ?? (errors.Trim().Length > 0
                    ? errors.Trim()[..Math.Min(errors.Trim().Length, 240)]
                    : $"PoB2 не вернул характеристики. Код завершения 0x{process.ExitCode:X8}."));
            }
            const string timingPrefix = "EXILELENS_CALCS_SERIALIZATION_MS ";
            var timing = lines.LastOrDefault(s => s.StartsWith(timingPrefix, StringComparison.Ordinal));
            var serialization = timing is not null && double.TryParse(timing[timingPrefix.Length..],
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ms) ? (double?)ms : null;
            var workingSet = memory is null ? null : await memory.ConfigureAwait(false);
            double? cpu = null;
            if (instrument)
            {
                try { cpu = process.TotalProcessorTime.TotalMilliseconds; }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            return new(result, json!, elapsed.Elapsed.TotalMilliseconds, serialization, workingSet, cpu);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"Расчёт PoB2 не завершился за {seconds} секунд.");
        }
        finally
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { }
        }
    }

    /// <summary>The line after PoB2's own "Error:" heading, without its colour codes; null when there is none.</summary>
    private static string? StartupProblem(string[] lines)
    {
        var heading = Array.FindIndex(lines, l => l.TrimEnd().EndsWith("Error:", StringComparison.Ordinal));
        if (heading < 0) return null;
        var text = lines.Skip(heading + 1).Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        if (text is null) return null;
        if (text.StartsWith("^0", StringComparison.Ordinal)) text = text[2..];
        return text[..Math.Min(text.Length, 200)];
    }

    // A calculation answer is a few megabytes at most; a runaway or hostile script must not fill the memory of the program.
    private const int MaxOutputChars = 64 * 1024 * 1024;

    private static async Task<string> ReadLimitedAsync(StreamReader reader, int limit, CancellationToken token)
    {
        var text = new StringBuilder();
        var buffer = new char[81920];
        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) > 0)
        {
            text.Append(buffer, 0, read);
            if (text.Length > limit) throw new InvalidDataException("Ответ PoB2 слишком велик.");
        }
        return text.ToString();
    }

    private static async Task<long?> MeasurePeakAsync(int id, CancellationToken token)
    {
        long peak = 0;
        try
        {
            using var observer = Process.GetProcessById(id);
            while (!observer.HasExited)
            {
                peak = Math.Max(peak, observer.PeakWorkingSet64);
                await Task.Delay(80, token).ConfigureAwait(false);
                observer.Refresh();
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or OperationCanceledException
            or System.ComponentModel.Win32Exception) { }
        return peak > 0 ? peak : null;
    }

    private sealed class HeadlessStartupException(string message) : InvalidOperationException(message);

    private sealed class NativeAccessViolationException()
        : InvalidOperationException("LuaJIT завершился с ошибкой 0xC0000005.");
}

internal sealed record PobProcessResult<T>(T Result, string RawJson, double ElapsedMs, double? SerializationMs, long? PeakWorkingSetBytes, double? CpuMs);

internal sealed record PobCalculation(
    List<HubStat>? Stats, string? Error, string? SkillName, int MainGroup, int SkillSet, int ItemSet, int WeaponSet,
    int TreeSpec, int NodeCount, List<PobGroup>? Groups, List<PobConfigOption>? ConfigOptions,
    string? LuaJit, bool Attack, bool Spell, bool Triggered, string? TriggerSource, string? Warning, JsonElement Minion);
internal sealed record PobGroup(string Name, List<PobVariant> Variants, bool Enabled, bool SlotEnabled, int Selected);
internal sealed record PobVariant(string Name, int? GemIndex, string? GrantedEffect, List<PobPart> Parts, List<string> StatSets, bool MultiStage);
internal sealed record PobPart(string Name, bool Stages);
internal sealed record PobConfigOption(string Key, string Name, string Type, List<PobConfigChoice> Choices);
internal sealed record PobConfigChoice(string Value, string Label);
