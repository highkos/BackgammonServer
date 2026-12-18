using System;
using Backgammon.Rules;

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

        /// <summary>True when the ONNX inference layer was compiled in.</summary>
        public static bool IsOnnxAvailable
        {
            get
            {
#if TAVLAI_ONNX
                return true;
#else
                return false;
#endif
            }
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

        /// <summary>
        /// Creates the doubling-cube adviser backed by the engine's trained cube network.
        /// Falls back to the pip heuristic when the model is missing or cannot be loaded, so a
        /// missing file degrades the cube decisions instead of breaking the match.
        /// </summary>
        /// <param name="modelPath">Path to the cube ONNX model. May be null or missing.</param>
        /// <param name="fallbackReason">Set when the neural network is not in use.</param>
        /// <exception cref="NotSupportedException">The inference layer was not available at build time.</exception>
        public static ICubeAdvisor CreateCubeAdvisor(string? modelPath, out string? fallbackReason)
        {
            fallbackReason = null;

#if TAVLAI_ONNX
            if (string.IsNullOrWhiteSpace(modelPath))
            {
                fallbackReason = "No cube model path configured (Rules:CubeModelPath).";
            }
            else if (!System.IO.File.Exists(modelPath))
            {
                fallbackReason = "Cube model not found at '" + modelPath + "'.";
            }
            else
            {
                try
                {
                    return new TavlaAiCubeAdvisor(modelPath!);
                }
                catch (Exception ex)
                {
                    fallbackReason = "Cube model '" + modelPath + "' could not be loaded: " + ex.Message;
                }
            }
#else
            fallbackReason = "Backgammon.Inference was not available at build time.";
#endif

            return new HeuristicCubeAdvisor();
        }

        /// <summary>
        /// Creates the bot that plays like the offline client: the ONNX policy/value network
        /// driven by <c>BackgammonSearch</c> at the production depth.
        /// </summary>
        /// <param name="modelPath">Path to the ONNX model. May be null or missing.</param>
        /// <param name="bearoffPath">Optional path to the one-sided bearoff database.</param>
        /// <param name="fallbackReason">Set to a human-readable reason when the heuristic bot is returned instead.</param>
        /// <returns>
        /// A <see cref="TavlaAiSearchBotBrain"/> when the model loads, otherwise the heuristic
        /// <see cref="TavlaAiBotBrain"/>. The bot never fails to be created, so a missing or
        /// corrupt model degrades the opponent instead of breaking the match.
        /// </returns>
        /// <exception cref="NotSupportedException">The engine was not available at build time.</exception>
        public static IBotBrain CreateBot(string? modelPath, string? bearoffPath, out string? fallbackReason)
        {
            fallbackReason = null;

#if TAVLAI_ONNX
            if (string.IsNullOrWhiteSpace(modelPath))
            {
                fallbackReason = "No ONNX model path configured (Rules:ModelPath).";
            }
            else if (!System.IO.File.Exists(modelPath))
            {
                fallbackReason = "ONNX model not found at '" + modelPath + "'.";
            }
            else
            {
                try
                {
                    return new TavlaAiSearchBotBrain(modelPath!, bearoffPath);
                }
                catch (Exception ex)
                {
                    fallbackReason = "ONNX model '" + modelPath + "' could not be loaded: " + ex.Message;
                }
            }
#else
            fallbackReason = "Backgammon.Inference was not available at build time.";
#endif

            return CreateBot();
        }
    }
}
