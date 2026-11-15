using Microsoft.Extensions.Options;

namespace Backgammon.Server.Configuration
{
    /// <summary>
    /// Enforces the cross-section rule that a spectator must never see a match event before
    /// the seated players could have acted on it (ADR-031). A delay shorter than one turn
    /// would let a spectator relay the opponent's dice to a friend.
    /// </summary>
    public sealed class SpectatorOptionsValidator : IValidateOptions<SpectatorOptions>
    {
        private readonly IOptions<MatchOptions> _match;

        public SpectatorOptionsValidator(IOptions<MatchOptions> match)
        {
            _match = match;
        }

        public ValidateOptionsResult Validate(string? name, SpectatorOptions options)
        {
            if (options is null)
            {
                return ValidateOptionsResult.Fail("Spectator options are missing.");
            }

            if (!options.Enabled)
            {
                return ValidateOptionsResult.Success;
            }

            var minimum = _match.Value.TurnSeconds * 1000;
            if (options.BroadcastDelayMs < minimum)
            {
                return ValidateOptionsResult.Fail(
                    "Spectator:BroadcastDelayMs (" + options.BroadcastDelayMs +
                    ") must be at least Match:TurnSeconds * 1000 (" + minimum + ").");
            }

            return ValidateOptionsResult.Success;
        }
    }
}
