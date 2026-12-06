using System.IO;
using ExileCore.App.Hub;

/// <summary>
/// Native LuaJIT crashes cannot be produced on demand, so this test executable stands in for luajit.exe and
/// follows a plan: one letter per launch, C = access violation, B / I / M / P / N = headless start-up failures, F = ordinary failure, S = success.
/// </summary>
internal static class FakeLuaJit
{
    internal const string PlanVariable = "EXILECORE_FAKE_LUAJIT_PLAN";

    internal static int Run(string plan, string[] args)
    {
        Console.In.ReadToEnd();
        var record = plan + ".launches";
        File.AppendAllText(record, string.Join(' ', args) + "\n");
        var number = File.ReadAllLines(record).Length;
        var outcomes = File.ReadAllText(plan);
        switch (number <= outcomes.Length ? outcomes[number - 1] : 'S')
        {
            case 'C': return unchecked((int)0xC0000005);
            case 'B':
                Console.WriteLine("EXILELENS_RESULT {\"Error\":\"../driver.lua:29: attempt to call global 'loadBuildFromXML' (a nil value)\"}");
                return 1;
            case 'I':
                Console.WriteLine("EXILELENS_RESULT {\"Error\":\"../driver.lua:29: Invalid build\"}");
                return 1;
            case 'P':
                Console.WriteLine("^1Error:\n\n^0In 'Init': Modules/ModTools.lua:117: attempt to call local 'flags' (a number value)");
                Console.WriteLine("EXILELENS_RESULT {\"Error\":\"../driver.lua:7: PoB2 failed to start\"}");
                return 1;
            case 'N':
                Console.WriteLine("EXILELENS_RESULT {\"Error\":\"../driver.lua:10: No PoB2 calculation output\"}");
                return 1;
            case 'M':
                Console.WriteLine("EXILELENS_OPTIMIZER {\"Error\":\"../optimizer.lua:312: Missing PoB2 MAIN output\"}");
                return 1;
            case 'F':
                Console.Error.WriteLine("ordinary lua failure");
                return 1;
            default:
                Console.WriteLine();
                Console.WriteLine(args.Contains("../optimizer.lua")
                    ? "EXILELENS_OPTIMIZER {\"Outputs\":{\"Life\":1}}"
                    : "EXILELENS_RESULT {\"Stats\":[{\"Name\":\"Life\",\"Value\":\"1\"}]}");
                return 0;
        }
    }
}

internal static class PobRetryTests
{
    internal static async Task<int> Run(string output)
    {
        var root = Path.Combine(Path.GetFullPath(output), "fake-pob2");
        var runtimeDirectory = Directory.CreateDirectory(Path.Combine(root, "runtime")).FullName;
        Directory.CreateDirectory(Path.Combine(root, "src"));
        // Without a deps file the host loads whatever lies next to the executable.
        foreach (var file in Directory.EnumerateFiles(AppContext.BaseDirectory)
                     .Where(f => f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
                                 f.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)))
            File.Copy(file, Path.Combine(runtimeDirectory, Path.GetFileName(file)), true);
        File.Copy(Path.Combine(AppContext.BaseDirectory, "ExileDock.Tests.exe"), Path.Combine(runtimeDirectory, "luajit.exe"), true);
        foreach (var script in new[] { "src/HeadlessWrapper.lua", "driver.lua", "calcs.lua", "optimizer.lua" })
            File.WriteAllText(Path.Combine(root, script), "");

        var plan = Path.Combine(root, "plan.txt");
        var previous = Environment.GetEnvironmentVariable(FakeLuaJit.PlanVariable);
        Environment.SetEnvironmentVariable(FakeLuaJit.PlanVariable, plan);
        var failures = 0;
        void Check(bool condition, string label)
        {
            if (!condition) failures++;
            Console.WriteLine((condition ? "PASS " : "FAIL ") + label);
        }

        void Prepare(string outcomes)
        {
            File.WriteAllText(plan, outcomes);
            File.Delete(plan + ".launches");
        }

        string[] Launches() => File.Exists(plan + ".launches") ? File.ReadAllLines(plan + ".launches") : [];
        static bool Interpreted(string line) => line.StartsWith("-joff ", StringComparison.Ordinal);

        async Task<(bool Ok, string Error)> Calculate(PobRuntime runtime)
        {
            try
            {
                var stats = await runtime.CalculateAsync("<PathOfBuilding2/>", CancellationToken.None);
                return (stats.Single().Value == "1", "");
            }
            catch (Exception ex) { return (false, ex.Message); }
        }

        try
        {
            var runtime = new PobRuntime(root);
            Prepare("S");
            var result = await Calculate(runtime);
            Check(result.Ok && Launches() is [var only] && Interpreted(only), "no crash: one launch, in the interpreter " + result.Error);

            Prepare("CS");
            result = await Calculate(runtime);
            Check(result.Ok && Launches().Length == 2 && Launches().All(Interpreted), "one crash: retried " + result.Error);

            Prepare("CS");
            result = await Calculate(runtime);
            Check(result.Ok && Launches().Length == 2 && Launches().All(Interpreted),
                "a later crash is retried too " + result.Error);

            runtime = new PobRuntime(root);
            Prepare("CCS");
            result = await Calculate(runtime);
            Check(result.Ok && Launches().Length == 3 && Launches().All(Interpreted), "two crashes in a row: the third launch succeeds " + result.Error);

            runtime = new PobRuntime(root);
            Prepare("CCCS");
            result = await Calculate(runtime);
            Check(!result.Ok && result.Error.Contains("0xC0000005") && Launches().Length == 3,
                $"persistent crash: gives up after three launches ({Launches().Length}) " + result.Error);

            runtime = new PobRuntime(root);
            Prepare("BS");
            result = await Calculate(runtime);
            Check(result.Ok && Launches().Length == 2 && Launches().All(Interpreted), "an incomplete PoB2 headless startup is retried in a fresh process");

            runtime = new PobRuntime(root);
            Prepare("BBBS");
            result = await Calculate(runtime);
            Check(!result.Ok && result.Error.Contains("loadBuildFromXML") && Launches().Length == 3,
                "a persistent headless startup failure is reported after three launches");

            runtime = new PobRuntime(root);
            Prepare("IS");
            result = await Calculate(runtime);
            Check(result.Ok && Launches().Length == 2, "a build the headless frame did not finish (Invalid build) is relaunched once and succeeds " + result.Error);

            runtime = new PobRuntime(root);
            Prepare("III");
            result = await Calculate(runtime);
            Check(!result.Ok && result.Error.Contains("Invalid build") && Launches().Length == 3, "a persistent Invalid build is reported after three launches");

            async Task<(bool Ok, string Error)> Optimize(PobRuntime target)
            {
                try
                {
                    var answer = await target.CalculateOptimizerAsync(new OptimizerRequest("<PathOfBuilding2/>"), CancellationToken.None);
                    return (answer.Result.Outputs.Count == 1, "");
                }
                catch (Exception ex) { return (false, ex.Message); }
            }

            runtime = new PobRuntime(root);
            Prepare("S");
            var refused = await Task.Run(async () =>
            {
                foreach (var text in new[] { "", "not a build", "<PathOfBuilding2><Build", "<Other/>" })
                {
                    try { await runtime.CalculateOptimizerAsync(new OptimizerRequest(text), CancellationToken.None); return false; }
                    catch (InvalidOperationException) { }
                }
                return true;
            });
            Check(refused && Launches().Length == 0, "text that is not a complete PoB2 build is refused without starting PoB2");

            foreach (var (outcomes, what) in new[] { ("PS", "'PoB2 failed to start'"), ("NS", "'No PoB2 calculation output'") })
            {
                runtime = new PobRuntime(root);
                Prepare(outcomes);
                result = await Calculate(runtime);
                Check(result.Ok && Launches().Length == 2, what + " from the driver is relaunched once and succeeds " + result.Error);
            }
            var written = Path.Combine(Environment.GetEnvironmentVariable("EXILECORE_DATA_HOME") ?? "", "exiledock.log");
            Check(File.Exists(written) && File.ReadAllText(written).Contains("PoB2 said 'In 'Init': Modules/ModTools.lua:117"),
                "the log keeps what PoB2 printed about its failed start");

            runtime = new PobRuntime(root);
            Prepare("MS");
            result = await Optimize(runtime);
            Check(result.Ok && Launches().Length == 2 && Launches().All(Interpreted),
                "a missing MAIN output in the optimizer is relaunched once and succeeds " + result.Error);

            runtime = new PobRuntime(root);
            Prepare("MMMS");
            result = await Optimize(runtime);
            Check(!result.Ok && result.Error.Contains("Missing PoB2 MAIN output") && Launches().Length == 3,
                "a persistent missing MAIN output is reported after three launches");

            runtime = new PobRuntime(root);
            Prepare("FS");
            result = await Calculate(runtime);
            Check(!result.Ok && result.Error.Contains("ordinary lua failure") && Launches().Length == 1,
                "an ordinary failure is not retried");

            runtime = new PobRuntime(root);
            Prepare("CCCC");
            using var cancel = new CancellationTokenSource();
            var started = 0;
            var cancelled = false;
            try
            {
                await runtime.CalculateCalcsAsync("<PathOfBuilding2/>", cancel.Token, () => { if (++started == 2) cancel.Cancel(); });
            }
            catch (OperationCanceledException) { cancelled = true; }
            catch (Exception ex) { Console.WriteLine("     " + ex.Message); }
            Check(cancelled && started == 2, $"cancellation stops the retries ({started} launches started)");
        }
        finally { Environment.SetEnvironmentVariable(FakeLuaJit.PlanVariable, previous); }
        Console.WriteLine(failures == 0 ? "PoB2 crash retry: all passed." : $"PoB2 crash retry: {failures} failed.");
        return failures == 0 ? 0 : 1;
    }
}
