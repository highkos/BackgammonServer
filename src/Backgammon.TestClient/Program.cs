using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.TestClient.Harness;
using Backgammon.TestClient.Scenarios;

namespace Backgammon.TestClient
{
    /// <summary>
    /// Console harness that runs the Stage 1 acceptance scenarios against a real
    /// Backgammon.Server process and prints PASS/FAIL for each one.
    /// </summary>
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;

            var options = CommandLine.Parse(args);
            if (options.ShowHelp)
            {
                CommandLine.PrintUsage();
                return 0;
            }

            var scenarios = AllScenarios().ToList();

            if (options.List)
            {
                Console.WriteLine("Available scenarios:");
                foreach (var scenario in scenarios)
                {
                    Console.WriteLine("  " + scenario.Name.PadRight(24) + scenario.Description);
                }

                return 0;
            }

            var selected = scenarios;
            if (options.Names.Count > 0)
            {
                selected = scenarios
                    .Where(s => options.Names.Any(n => string.Equals(n, s.Name, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                var unknown = options.Names
                    .Where(n => !scenarios.Any(s => string.Equals(n, s.Name, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                if (unknown.Count > 0)
                {
                    Console.Error.WriteLine("Unknown scenario(s): " + string.Join(", ", unknown));
                    Console.Error.WriteLine("Run with --list to see the available scenarios.");
                    return 2;
                }
            }

            if (selected.Count == 0)
            {
                Console.Error.WriteLine("No scenario selected.");
                return 2;
            }

            Console.WriteLine("Backgammon Stage 1 acceptance run");
            Console.WriteLine("Scenarios: " + selected.Count);
            Console.WriteLine(new string('-', 78));

            var results = new List<ScenarioResult>();
            var overall = Stopwatch.StartNew();

            foreach (var scenario in selected)
            {
                var result = await RunAsync(scenario, options.Verbose).ConfigureAwait(false);
                results.Add(result);
            }

            overall.Stop();

            Console.WriteLine(new string('-', 78));
            Console.WriteLine("Summary");
            foreach (var result in results)
            {
                Console.WriteLine(
                    "  " + (result.Passed ? "PASS" : "FAIL") + "  " +
                    result.Name.PadRight(24) +
                    result.Duration.TotalSeconds.ToString("F1").PadLeft(7) + " s" +
                    (result.Passed ? string.Empty : "  " + result.Failure));
            }

            var passed = results.Count(r => r.Passed);
            Console.WriteLine(new string('-', 78));
            Console.WriteLine(
                passed + "/" + results.Count + " scenarios passed in " +
                overall.Elapsed.TotalSeconds.ToString("F1") + " s");

            return passed == results.Count ? 0 : 1;
        }

        private static IEnumerable<Scenario> AllScenarios()
        {
            return MatchScenarios.All()
                .Concat(ProtocolScenarios.All())
                .Concat(BotScenarios.All())
                .Concat(RestartScenarios.All())
                .Concat(LoadScenarios.All());
        }

        private static async Task<ScenarioResult> RunAsync(Scenario scenario, bool verbose)
        {
            Console.WriteLine();
            Console.WriteLine(">> " + scenario.Name);
            Console.WriteLine("   " + scenario.Description);

            var context = new ScenarioContext(scenario.Name, line =>
            {
                if (verbose)
                {
                    Console.WriteLine(line);
                }
            });

            var watch = Stopwatch.StartNew();
            using var timeout = new CancellationTokenSource(scenario.Timeout);
            ServerHarness.ResetLogs();

            try
            {
                var run = scenario.Run(context);
                var completed = await Task.WhenAny(run, Task.Delay(Timeout.Infinite, timeout.Token)).ConfigureAwait(false);
                if (completed != run)
                {
                    watch.Stop();
                    var message = "Timed out after " + scenario.Timeout.TotalSeconds.ToString("F0") + " s.";
                    Console.WriteLine("   FAIL " + message);
                    return new ScenarioResult(scenario.Name, false, watch.Elapsed, message, context.Notes);
                }

                await run.ConfigureAwait(false);
                watch.Stop();
                Console.WriteLine("   PASS (" + watch.Elapsed.TotalSeconds.ToString("F1") + " s)");
                return new ScenarioResult(scenario.Name, true, watch.Elapsed, null, context.Notes);
            }
            catch (CheckFailedException ex)
            {
                watch.Stop();
                Console.WriteLine("   FAIL " + ex.Message);
                DumpServerLogs();
                return new ScenarioResult(scenario.Name, false, watch.Elapsed, ex.Message, context.Notes);
            }
            catch (Exception ex)
            {
                watch.Stop();
                var message = ex.GetType().Name + ": " + ex.Message;
                Console.WriteLine("   FAIL " + message);
                if (verbose)
                {
                    Console.WriteLine(ex);
                }

                DumpServerLogs();
                return new ScenarioResult(scenario.Name, false, watch.Elapsed, message, context.Notes);
            }
        }

        private static void DumpServerLogs()
        {
            var tail = ServerHarness.TailAll(40);
            if (string.IsNullOrWhiteSpace(tail))
            {
                return;
            }

            Console.WriteLine("   --- server log tail ---");
            foreach (var line in tail.Replace("\r\n", "\n").Split('\n'))
            {
                Console.WriteLine("   | " + line);
            }
        }

        private sealed class CommandLine
        {
            public List<string> Names { get; } = new List<string>();

            public bool List { get; private set; }

            public bool Verbose { get; private set; }

            public bool ShowHelp { get; private set; }

            public static CommandLine Parse(string[] args)
            {
                var result = new CommandLine();

                for (var i = 0; i < args.Length; i++)
                {
                    var arg = args[i];
                    switch (arg)
                    {
                        case "--list":
                        case "-l":
                            result.List = true;
                            break;

                        case "--verbose":
                        case "-v":
                            result.Verbose = true;
                            break;

                        case "--help":
                        case "-h":
                        case "/?":
                            result.ShowHelp = true;
                            break;

                        case "--scenario":
                        case "-s":
                            if (i + 1 >= args.Length)
                            {
                                throw new ArgumentException("--scenario requires a name.");
                            }

                            result.Names.Add(args[++i]);
                            break;

                        case "--all":
                            break;

                        default:
                            if (arg.StartsWith("-", StringComparison.Ordinal))
                            {
                                throw new ArgumentException("Unknown option: " + arg);
                            }

                            result.Names.Add(arg);
                            break;
                    }
                }

                return result;
            }

            public static void PrintUsage()
            {
                Console.WriteLine("Backgammon.TestClient - Stage 1 acceptance harness");
                Console.WriteLine();
                Console.WriteLine("Usage:");
                Console.WriteLine("  Backgammon.TestClient [options] [scenario ...]");
                Console.WriteLine();
                Console.WriteLine("Options:");
                Console.WriteLine("  -l, --list        List the available scenarios and exit.");
                Console.WriteLine("  -s, --scenario N  Run scenario N (repeatable).");
                Console.WriteLine("  -v, --verbose     Print scenario notes and exception details.");
                Console.WriteLine("  -h, --help        Show this help.");
                Console.WriteLine();
                Console.WriteLine("With no scenario names every scenario runs. Each scenario starts its own");
                Console.WriteLine("Backgammon.Server process on free ports with a throw-away SQLite database.");
                Console.WriteLine("Exit code 0 means every scenario passed.");
            }
        }
    }
}
