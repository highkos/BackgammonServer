using System;

namespace Backgammon.Rules.TavlaAI
{
    /// <summary>
    /// Entry point the server uses to obtain the TavlaAI rule set and bot.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The engine (<c>Backgammon.Core</c>) lives outside this repository. When it is not
    /// present at build time the <c>TAVLAI_ENGINE</c> constant is not defined, the adapter
    /// types are not compiled, and this class reports <see cref="IsAvailable"/> as
    /// <c>false</c> so the solution still builds and the server can fall back to the
    /// placeholder rule set.
    /// </para>
    /// <para>
    /// Point the build at the engine with
    /// <c>dotnet build -p:TavlaAIEngineProject=&lt;path to Backgammon.Core.csproj&gt;</c> or the
    /// <c>TAVLAI_ENGINE_PROJECT</c> environment variable.
    /// </para>
    /// </remarks>
    public static class TavlaAiRulesProvider
    {
        /// <summary>Value of <c>Rules:Provider</c> that selects this adapter.</summary>
        public const string ProviderName = "TavlaAI";

        /// <summary>Explains why the adapter cannot be used.</summary>
        public const string UnavailableMessage =
            "The TavlaAI engine (Backgammon.Core) was not available when Backgammon.Rules.TavlaAI " +
            "was built. Set TavlaAIEngineProject (or the TAVLAI_ENGINE_PROJECT environment " +
            "variable) to the path of Backgammon.Core.csproj and rebuild.";

        /// <summary>True when the adapter was compiled against the real engine.</summary>
        public static bool IsAvailable
        {
            get
            {
#if TAVLAI_ENGINE
                return true;
#else
                return false;
#endif
            }
        }

        /// <summary>Creates the TavlaAI rule set.</summary>
        /// <exception cref="NotSupportedException">The engine was not available at build time.</exception>
        public static IGameRules CreateRules()
        {
#if TAVLAI_ENGINE
            return new TavlaAiGameRules();
#else
            throw new NotSupportedException(UnavailableMessage);
#endif
        }

        /// <summary>Creates the TavlaAI bot.</summary>
        /// <exception cref="NotSupportedException">The engine was not available at build time.</exception>
        public static IBotBrain CreateBot()
        {
#if TAVLAI_ENGINE
            return new TavlaAiBotBrain();
#else
            throw new NotSupportedException(UnavailableMessage);
#endif
        }
    }
}
