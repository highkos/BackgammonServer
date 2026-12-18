using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Client;
using Backgammon.Contracts.Dto;
using Backgammon.TestClient.Harness;

namespace Backgammon.TestClient.Scenarios
{
    /// <summary>Concurrent load scenario: many virtual matches with random disconnects.</summary>
    internal static class LoadScenarios
    {
        public static IEnumerable<Scenario> All()
        {
            yield return new Scenario(
                "load-200",
                "200 concurrent virtual matches (400 connections) with random disconnects; reports memory and latency.",
                LoadAsync,
                TimeSpan.FromMinutes(10));
        }

        private static async Task LoadAsync(ScenarioContext context)
        {
            const int matchCount = 200;
            const int playerCount = matchCount * 2;
            const int disconnectCount = 40;

            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Match__TargetPoints"] = "1",
                ["Match__TurnSeconds"] = "120",
                ["Match__TotalTimeSeconds"] = "900",
                ["Match__DisconnectGraceSeconds"] = "60",
                ["Match__BotDelayMs"] = "50",
                ["Match__PreRollCubeWindowSeconds"] = "0",
                ["Match__OpeningRollEnabled"] = "false",
                ["Matchmaking__BotFallbackSeconds"] = "600",
                ["Limits__CallsPerSecond"] = "200",
                ["Limits__Burst"] = "400",
            }).ConfigureAwait(false);

            context.Note("server on " + server.ServerAddress + " (pid " + server.ProcessId + ")");

            var players = new VirtualPlayer[playerCount];
            for (var i = 0; i < playerCount; i++)
            {
                players[i] = new VirtualPlayer("P" + i, "load-device-" + i, server.ServerAddress, context.Log);
            }

            var connectWatch = Stopwatch.StartNew();
            await Parallel.ForEachAsync(
                players,
                new ParallelOptions { MaxDegreeOfParallelism = 50 },
                async (player, _) => await player.ConnectAsync().ConfigureAwait(false)).ConfigureAwait(false);
            connectWatch.Stop();
            context.Note("connected " + playerCount + " clients in " + connectWatch.Elapsed.TotalSeconds.ToString("F1") + " s");

            var enqueueWatch = Stopwatch.StartNew();
            await Parallel.ForEachAsync(
                players,
                new ParallelOptions { MaxDegreeOfParallelism = 50 },
                async (player, _) => await player.Client.EnqueueAsync().ConfigureAwait(false)).ConfigureAwait(false);
            enqueueWatch.Stop();
            context.Note("enqueued " + playerCount + " players in " + enqueueWatch.Elapsed.TotalSeconds.ToString("F1") + " s");

            var matchWatch = Stopwatch.StartNew();
            await Parallel.ForEachAsync(
                players,
                new ParallelOptions { MaxDegreeOfParallelism = 50 },
                async (player, _) => await player.WaitForMatchStartedAsync(TimeSpan.FromSeconds(180)).ConfigureAwait(false))
                .ConfigureAwait(false);
            matchWatch.Stop();
            context.Note("all " + playerCount + " players matched in " + matchWatch.Elapsed.TotalSeconds.ToString("F1") + " s");

            var matchIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var player in players)
            {
                var snapshot = player.Snapshot;
                Check.NotNull(snapshot, player.Name + " must hold a snapshot");
                matchIds.Add(snapshot!.State.MatchId);
            }

            Check.Equal(matchCount, matchIds.Count, "There must be exactly " + matchCount + " distinct matches");
            context.Note("distinct matches: " + matchIds.Count);

            var autos = new AutoPlayer[playerCount];
            for (var i = 0; i < playerCount; i++)
            {
                autos[i] = new AutoPlayer(players[i], pollIntervalMs: 25);
                autos[i].Start();
            }

            var peakMemory = server.WorkingSetBytes;
            using var memoryCts = new CancellationTokenSource();
            var memorySampler = Task.Run(async () =>
            {
                while (!memoryCts.IsCancellationRequested)
                {
                    var current = server.WorkingSetBytes;
                    if (current > peakMemory)
                    {
                        peakMemory = current;
                    }

                    try
                    {
                        await Task.Delay(500, memoryCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            });

            // Random disconnects: drop one player of a random subset of matches, then let the
            // client library reconnect and recover the session on its own.
            var random = new Random(20261114);
            var victims = Enumerable.Range(0, playerCount).OrderBy(_ => random.Next()).Take(disconnectCount).ToArray();
            var dropWatch = Stopwatch.StartNew();
            await Parallel.ForEachAsync(
                victims,
                new ParallelOptions { MaxDegreeOfParallelism = 20 },
                async (index, _) =>
                {
                    var player = players[index];
                    var before = player.MatchStartedCount;
                    await player.Client.SimulateConnectionLossAsync().ConfigureAwait(false);
                    await player.WaitForConnectionStateAsync(ConnectionState.Reconnecting, TimeSpan.FromSeconds(30))
                        .ConfigureAwait(false);
                    await player.WaitForMatchStartedCountAsync(before + 1, TimeSpan.FromSeconds(120)).ConfigureAwait(false);
                }).ConfigureAwait(false);
            dropWatch.Stop();
            context.Note(disconnectCount + " random disconnects recovered in " + dropWatch.Elapsed.TotalSeconds.ToString("F1") + " s");

            var finishWatch = Stopwatch.StartNew();
            var finished = 0;
            var failures = new ConcurrentBag<string>();
            await Parallel.ForEachAsync(
                players,
                new ParallelOptions { MaxDegreeOfParallelism = 50 },
                async (player, _) =>
                {
                    try
                    {
                        var snapshot = await player.WaitForFinishedAsync(TimeSpan.FromSeconds(420)).ConfigureAwait(false);
                        if (snapshot.State.Phase == MatchPhase.Finished)
                        {
                            Interlocked.Increment(ref finished);
                        }
                        else
                        {
                            failures.Add(player.Name + " ended as " + snapshot.State.Phase);
                        }
                    }
                    catch (Exception ex)
                    {
                        failures.Add(player.Name + ": " + ex.Message);
                    }
                }).ConfigureAwait(false);
            finishWatch.Stop();

            memoryCts.Cancel();
            await memorySampler.ConfigureAwait(false);

            foreach (var auto in autos)
            {
                await auto.StopAsync().ConfigureAwait(false);
            }

            var latencies = autos.SelectMany(a => a.Latencies).OrderBy(v => v).ToArray();
            var turns = autos.Sum(a => a.TurnsPlayed);

            Check.Equal(0, failures.Count, "Every match must finish: " + string.Join("; ", failures.Take(5)));
            Check.Equal(playerCount, finished, "Every player must observe a finished match");

            context.Note("turns submitted: " + turns + " in " + finishWatch.Elapsed.TotalSeconds.ToString("F1") + " s");
            if (latencies.Length > 0)
            {
                context.Note(
                    "turn latency ms: p50=" + Percentile(latencies, 0.50).ToString("F1") +
                    " p95=" + Percentile(latencies, 0.95).ToString("F1") +
                    " p99=" + Percentile(latencies, 0.99).ToString("F1") +
                    " max=" + latencies[latencies.Length - 1].ToString("F1"));
            }

            context.Note("server peak working set: " + (peakMemory / (1024 * 1024)) + " MB");
            context.Note(
                "note: the server and all " + playerCount + " clients share this machine, so the " +
                "latency figures include client-side CPU contention and are pessimistic.");

            foreach (var player in players)
            {
                await player.DisposeAsync().ConfigureAwait(false);
            }
        }

        private static double Percentile(double[] sorted, double fraction)
        {
            if (sorted.Length == 0)
            {
                return 0;
            }

            var index = (int)Math.Ceiling(fraction * sorted.Length) - 1;
            if (index < 0)
            {
                index = 0;
            }

            if (index >= sorted.Length)
            {
                index = sorted.Length - 1;
            }

            return sorted[index];
        }
    }
}
