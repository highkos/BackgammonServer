using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Backgammon.TestClient.Harness;
using Xunit;

namespace Backgammon.Tests
{
    /// <summary>
    /// Proves that <c>Rules:Provider</c> really selects the implementation the server runs,
    /// and that a bad value stops the process at startup instead of at the first match.
    /// </summary>
    public sealed class RulesProviderIntegrationTests
    {
        [Fact]
        public async Task Server_UsesTheTavlaAiEngineWhenConfigured()
        {
            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Rules__Provider"] = "TavlaAI",
            });

            Assert.Contains("Game rules 'tavlaai-v1' active", server.Output);
            Assert.Contains("Bot brain 'tavlaai-onnx-search", server.Output);
        }

        [Fact]
        public async Task Server_FallsBackToTheHeuristicBotWhenTheModelIsMissing()
        {
            await using var server = await ServerHarness.StartAsync(new Dictionary<string, string>
            {
                ["Rules__Provider"] = "TavlaAI",
                ["Rules__ModelPath"] = "models/does-not-exist.onnx",
            });

            Assert.Contains("Bot brain 'tavlaai-heuristic-pip-v1' active", server.Output);
            Assert.Contains("the neural network is NOT in use", server.Output);
        }

        [Fact]
        public async Task Server_RefusesToStartWithAnUnknownRulesProvider()
        {
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                ServerHarness.StartAsync(
                    new Dictionary<string, string> { ["Rules__Provider"] = "Bogus" },
                    startupTimeout: TimeSpan.FromSeconds(30)));

            Assert.Contains("Unknown Rules:Provider", error.Message);
        }
    }
}
