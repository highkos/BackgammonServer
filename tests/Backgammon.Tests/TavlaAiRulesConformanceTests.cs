#if TAVLAI_ENGINE
using Backgammon.Rules;
using Backgammon.Rules.TavlaAI;

namespace Backgammon.Tests
{
    /// <summary>
    /// Certifies the real TavlaAI engine against the same conformance contract the
    /// placeholder satisfies. This is the gate that allows <c>Rules:Provider=TavlaAI</c>
    /// to be enabled in production.
    /// </summary>
    public sealed class TavlaAiRulesConformanceTests : GameRulesConformanceTests
    {
        protected override IGameRules CreateRules() => new TavlaAiGameRules();

        protected override IBotBrain CreateBot() => new TavlaAiBotBrain();
    }
}
#endif
