using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Backgammon.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Auth
{
    /// <summary>
    /// Extension point for linking a guest account to an external identity provider
    /// (Google Play Games Services). Stage 1 only defines the contract; no
    /// implementation is registered, so the feature is inert.
    /// </summary>
    public interface IExternalIdentityLinker
    {
        /// <summary>Provider key, e.g. <c>google-play-games</c>.</summary>
        string Provider { get; }

        /// <summary>
        /// Verifies <paramref name="externalToken"/> with the provider and returns the
        /// stable external subject, or <c>null</c> when the token is not valid.
        /// </summary>
        Task<string?> VerifyAsync(string externalToken, CancellationToken cancellationToken);
    }

    public sealed class PlayerService
    {
        private readonly BackgammonDbContext _db;
        private readonly DeviceIdHasher _hasher;
        private readonly DisplayNameValidator _names;
        private readonly TokenService _tokens;
        private readonly MatchmakingOptions _matchmaking;
        private readonly ILogger<PlayerService> _log;

        public PlayerService(
            BackgammonDbContext db,
            DeviceIdHasher hasher,
            DisplayNameValidator names,
            TokenService tokens,
            IOptions<MatchmakingOptions> matchmaking,
            ILogger<PlayerService> log)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _hasher = hasher ?? throw new ArgumentNullException(nameof(hasher));
            _names = names ?? throw new ArgumentNullException(nameof(names));
            _tokens = tokens ?? throw new ArgumentNullException(nameof(tokens));
            _matchmaking = matchmaking?.Value ?? throw new ArgumentNullException(nameof(matchmaking));
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public async Task<LoginResponse> GuestLoginAsync(GuestLoginRequest request, CancellationToken cancellationToken)
        {
            if (request == null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required");
            }

            if (request.ProtocolVersion != ProtocolVersion.Current)
            {
                throw new GameException(
                    ErrorCode.ProtocolVersionMismatch,
                    "client protocol " + request.ProtocolVersion + " is not supported");
            }

            if (!_hasher.TryHash(request.DeviceId, out var deviceHash, out var hashError))
            {
                throw new GameException(ErrorCode.InvalidDeviceId, hashError);
            }

            var now = DateTimeOffset.UtcNow;
            var player = await _db.Players
                .FirstOrDefaultAsync(p => p.DeviceHash == deviceHash, cancellationToken)
                .ConfigureAwait(false);

            var isNew = false;
            if (player == null)
            {
                isNew = true;
                player = new PlayerEntity
                {
                    Id = NewPlayerId(),
                    DeviceHash = deviceHash,
                    Rating = _matchmaking.StartingRating,
                    CreatedAtUtc = now,
                    LastSeenAtUtc = now,
                };

                var preferred = request.PreferredDisplayName;
                if (!_names.TryNormalize(preferred, out var wanted, out _))
                {
                    wanted = await GenerateDisplayNameAsync(cancellationToken).ConfigureAwait(false);
                }
                else if (await IsDisplayNameTakenAsync(wanted, null, cancellationToken).ConfigureAwait(false))
                {
                    wanted = await GenerateDisplayNameAsync(cancellationToken).ConfigureAwait(false);
                }

                player.DisplayName = wanted;
                player.DisplayNameNormalized = DisplayNameValidator.NormalizeForIndex(wanted);
                _db.Players.Add(player);
            }
            else
            {
                player.LastSeenAtUtc = now;
            }

            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            var (token, expiresAt) = _tokens.Issue(player.Id, player.DisplayName, player.IsBot);

            _log.LogInformation(
                "Guest login {Outcome} for player {PlayerId}",
                isNew ? "created" : "resumed",
                player.Id);

            return new LoginResponse
            {
                AccessToken = token,
                ExpiresAtUnixMs = expiresAt.ToUnixTimeMilliseconds(),
                Player = ToDto(player),
                IsNewAccount = isNew,
                ProtocolVersion = ProtocolVersion.Current,
            };
        }

        public async Task<SetDisplayNameResponse> SetDisplayNameAsync(
            string playerId,
            SetDisplayNameRequest request,
            CancellationToken cancellationToken)
        {
            if (request == null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required");
            }

            if (!_names.TryNormalize(request.DisplayName, out var normalized, out var error))
            {
                throw new GameException(ErrorCode.InvalidDisplayName, error);
            }

            var player = await _db.Players
                .FirstOrDefaultAsync(p => p.Id == playerId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new GameException(ErrorCode.AccountNotFound, "account not found");

            if (player.IsBot)
            {
                throw new GameException(ErrorCode.AccountDisabled, "bot accounts cannot be renamed");
            }

            if (await IsDisplayNameTakenAsync(normalized, playerId, cancellationToken).ConfigureAwait(false))
            {
                throw new GameException(ErrorCode.DisplayNameTaken, "display name is already taken");
            }

            player.DisplayName = normalized;
            player.DisplayNameNormalized = DisplayNameValidator.NormalizeForIndex(normalized);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return new SetDisplayNameResponse { Player = ToDto(player) };
        }

        /// <summary>
        /// Deletes the account and its personal data. Match rows are kept because they
        /// contain no personal data beyond the opaque player id, and they are needed
        /// for the anti-cheat audit trail.
        /// </summary>
        public async Task<DeleteAccountResponse> DeleteAccountAsync(
            string playerId,
            DeleteAccountRequest request,
            CancellationToken cancellationToken)
        {
            if (request == null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required");
            }

            var player = await _db.Players
                .FirstOrDefaultAsync(p => p.Id == playerId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new GameException(ErrorCode.AccountNotFound, "account not found");

            if (player.IsBot)
            {
                throw new GameException(ErrorCode.AccountDisabled, "bot accounts cannot be deleted");
            }

            if (!string.Equals(
                    player.DisplayName,
                    request.ConfirmationDisplayName?.Trim(),
                    StringComparison.Ordinal))
            {
                throw new GameException(
                    ErrorCode.InvalidRequest,
                    "confirmation display name does not match");
            }

            var history = await _db.RatingHistory
                .Where(r => r.PlayerId == playerId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _db.RatingHistory.RemoveRange(history);

            _db.Players.Remove(player);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _log.LogInformation("Account {PlayerId} deleted on request", playerId);

            return new DeleteAccountResponse { Deleted = true };
        }

        public async Task<PlayerEntity> GetOrCreateBotAsync(string botKey, CancellationToken cancellationToken)
        {
            var id = "bot:" + botKey;
            var existing = await _db.Players
                .FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
                .ConfigureAwait(false);
            if (existing != null)
            {
                return existing;
            }

            var now = DateTimeOffset.UtcNow;
            var bot = new PlayerEntity
            {
                Id = id,
                DisplayName = "Bot " + botKey,
                DisplayNameNormalized = DisplayNameValidator.NormalizeForIndex("Bot " + botKey),
                DeviceHash = "bot:" + botKey,
                Rating = 0,
                IsBot = true,
                CreatedAtUtc = now,
                LastSeenAtUtc = now,
            };

            _db.Players.Add(bot);
            try
            {
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException)
            {
                // Another request created it first; fall through and re-read.
                _db.Entry(bot).State = EntityState.Detached;
                var raced = await _db.Players
                    .FirstOrDefaultAsync(p => p.Id == id, cancellationToken)
                    .ConfigureAwait(false);
                if (raced != null)
                {
                    return raced;
                }

                throw;
            }

            return bot;
        }

        public static PlayerDto ToDto(PlayerEntity player)
        {
            return new PlayerDto
            {
                PlayerId = player.Id,
                DisplayName = player.DisplayName,
                IsBot = player.IsBot,
                Rating = player.Rating,
            };
        }

        private async Task<bool> IsDisplayNameTakenAsync(
            string displayName,
            string? exceptPlayerId,
            CancellationToken cancellationToken)
        {
            var normalized = DisplayNameValidator.NormalizeForIndex(displayName);
            return await _db.Players
                .AnyAsync(
                    p => p.DisplayNameNormalized == normalized && (exceptPlayerId == null || p.Id != exceptPlayerId),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        private async Task<string> GenerateDisplayNameAsync(CancellationToken cancellationToken)
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                var candidate = "Player" + RandomNumberGenerator.GetInt32(100000, 1000000).ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
                if (!await IsDisplayNameTakenAsync(candidate, null, cancellationToken).ConfigureAwait(false))
                {
                    return candidate;
                }
            }

            return "Player" + Guid.NewGuid().ToString("N").Substring(0, 8);
        }

        private static string NewPlayerId()
        {
            return "p_" + Guid.NewGuid().ToString("N");
        }
    }
}
