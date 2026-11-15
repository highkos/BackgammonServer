using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Backgammon.TestClient.Harness
{
    /// <summary>
    /// Starts and stops a real Backgammon.Server process with a throw-away database and
    /// a scenario-specific configuration, so every scenario runs against the real thing
    /// instead of a mock.
    /// </summary>
    internal sealed class ServerHarness : IAsyncDisposable
    {
        private static readonly List<ServerHarness> Live = new List<ServerHarness>();

        private readonly Process _process;
        private readonly StringBuilder _output = new StringBuilder();
        private readonly string _dataDirectory;
        private readonly HttpClient _http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };

        private ServerHarness(Process process, string dataDirectory, int grpcPort, int healthPort, string databasePath)
        {
            _process = process;
            _dataDirectory = dataDirectory;
            GrpcPort = grpcPort;
            HealthPort = healthPort;
            DatabasePath = databasePath;

            lock (Live)
            {
                Live.Add(this);
            }
        }

        /// <summary>Forgets every harness recorded so far. Called before each scenario.</summary>
        public static void ResetLogs()
        {
            lock (Live)
            {
                Live.Clear();
            }
        }

        /// <summary>Returns the last <paramref name="lines"/> lines of every live server's output.</summary>
        public static string TailAll(int lines)
        {
            var builder = new StringBuilder();
            lock (Live)
            {
                foreach (var harness in Live)
                {
                    builder.AppendLine("--- server " + harness.ServerAddress + " ---");
                    builder.AppendLine(harness.Tail(lines));
                }
            }

            return builder.ToString();
        }

        /// <summary>Returns the last <paramref name="lines"/> lines of this server's output.</summary>
        public string Tail(int lines)
        {
            var all = Output.Replace("\r\n", "\n").Split('\n');
            var skip = Math.Max(0, all.Length - lines);
            return string.Join(Environment.NewLine, all.Skip(skip));
        }

        public int GrpcPort { get; }

        public int HealthPort { get; }

        public string DatabasePath { get; }

        public string ServerAddress => "http://127.0.0.1:" + GrpcPort;

        public string HealthAddress => "http://127.0.0.1:" + HealthPort + "/health";

        public bool HasExited => _process.HasExited;

        public int ProcessId => _process.Id;

        public long WorkingSetBytes => _process.HasExited ? 0 : _process.WorkingSet64;

        public string Output
        {
            get
            {
                lock (_output)
                {
                    return _output.ToString();
                }
            }
        }

        /// <summary>Starts a server. <paramref name="overrides"/> are applied as environment variables.</summary>
        public static async Task<ServerHarness> StartAsync(
            IDictionary<string, string>? overrides = null,
            string? dataDirectory = null,
            string? databasePath = null,
            TimeSpan? startupTimeout = null,
            int? grpcPort = null,
            int? healthPort = null)
        {
            var directory = dataDirectory ?? Path.Combine(Path.GetTempPath(), "bg-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);

            var db = databasePath ?? Path.Combine(directory, "test.db");
            var grpc = grpcPort ?? FreePort();
            var health = healthPort ?? FreePort();

            var startInfo = new ProcessStartInfo("dotnet")
            {
                WorkingDirectory = Path.GetDirectoryName(LocateServerAssembly())!,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };

            startInfo.ArgumentList.Add(LocateServerAssembly());
            startInfo.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
            startInfo.Environment["DOTNET_ENVIRONMENT"] = "Development";
            startInfo.Environment["Transport__Mode"] = "H2C";
            startInfo.Environment["Transport__GrpcPort"] = grpc.ToString();
            startInfo.Environment["Transport__HealthPort"] = health.ToString();
            startInfo.Environment["ConnectionStrings__Default"] = "Data Source=" + db + "";
            startInfo.Environment["Auth__SigningKey"] = RandomKey();
            startInfo.Environment["Auth__DeviceIdPepper"] = RandomKey();
            startInfo.Environment["Logging__Directory"] = Path.Combine(directory, "logs");

            if (overrides is not null)
            {
                foreach (var pair in overrides)
                {
                    startInfo.Environment[pair.Key] = pair.Value;
                }
            }

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            var harness = new ServerHarness(process, directory, grpc, health, db);

            process.OutputDataReceived += (_, e) => harness.Append(e.Data);
            process.ErrorDataReceived += (_, e) => harness.Append(e.Data);

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            await harness.WaitForHealthyAsync(startupTimeout ?? TimeSpan.FromSeconds(60)).ConfigureAwait(false);
            return harness;
        }

        /// <summary>Kills the process without a graceful shutdown, simulating a crash.</summary>
        public async Task KillAsync()
        {
            if (_process.HasExited)
            {
                return;
            }

            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                return;
            }

            await _process.WaitForExitAsync().ConfigureAwait(false);
        }

        /// <summary>Asks the process to stop gracefully (SIGINT equivalent).</summary>
        public async Task StopAsync()
        {
            if (_process.HasExited)
            {
                return;
            }

            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                return;
            }

            await _process.WaitForExitAsync().ConfigureAwait(false);
        }

        public async Task<bool> IsHealthyAsync()
        {
            try
            {
                using var response = await _http.GetAsync(HealthAddress).ConfigureAwait(false);
                return response.IsSuccessStatusCode;
            }
            catch (Exception)
            {
                return false;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync().ConfigureAwait(false);
            _http.Dispose();
            _process.Dispose();

            // The killed process may still be releasing its SQLite handles, so retry briefly.
            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    if (!Directory.Exists(_dataDirectory))
                    {
                        return;
                    }

                    Directory.Delete(_dataDirectory, recursive: true);
                    return;
                }
                catch (IOException)
                {
                    // A leftover temp directory is not worth failing a test run over.
                }
                catch (UnauthorizedAccessException)
                {
                    // Same: the OS may still hold the file for a moment.
                }

                await Task.Delay(200).ConfigureAwait(false);
            }
        }

        private async Task WaitForHealthyAsync(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (_process.HasExited)
                {
                    throw new InvalidOperationException(
                        "The server exited during startup with code " + _process.ExitCode + "." + Environment.NewLine + Output);
                }

                if (await IsHealthyAsync().ConfigureAwait(false))
                {
                    return;
                }

                await Task.Delay(200).ConfigureAwait(false);
            }

            throw new TimeoutException("The server did not become healthy within " + timeout + "." + Environment.NewLine + Output);
        }

        private void Append(string? line)
        {
            if (line is null)
            {
                return;
            }

            lock (_output)
            {
                _output.AppendLine(line);
            }
        }

        private static string RandomKey()
        {
            var bytes = new byte[48];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }

            return Convert.ToBase64String(bytes);
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        /// <summary>Finds the newest built Backgammon.Server.dll by walking up to the solution root.</summary>
        private static string LocateServerAssembly()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Backgammon.slnx")))
            {
                directory = directory.Parent;
            }

            if (directory is null)
            {
                throw new InvalidOperationException("Could not locate Backgammon.slnx above " + AppContext.BaseDirectory + ".");
            }

            var binDirectory = Path.Combine(directory.FullName, "src", "Backgammon.Server", "bin");
            if (!Directory.Exists(binDirectory))
            {
                throw new InvalidOperationException("Backgammon.Server has not been built: " + binDirectory + " does not exist.");
            }

            string? best = null;
            var bestStamp = DateTime.MinValue;
            foreach (var candidate in Directory.GetFiles(binDirectory, "Backgammon.Server.dll", SearchOption.AllDirectories))
            {
                var stamp = File.GetLastWriteTimeUtc(candidate);
                if (stamp > bestStamp)
                {
                    best = candidate;
                    bestStamp = stamp;
                }
            }

            return best ?? throw new InvalidOperationException("No Backgammon.Server.dll found under " + binDirectory + ".");
        }
    }
}
