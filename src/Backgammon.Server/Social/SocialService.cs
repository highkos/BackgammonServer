using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Server.Chat;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Backgammon.Server.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Social
{
    /// <summary>
    /// Friends, blocks, terms acceptance and presence visibility.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Every method takes the caller's player id as its first argument and re-derives
    /// authority from the database. Nothing here trusts an id supplied by the client.
    /// </para>
    /// <para>
    /// Blocking is silent: the blocked player is never notified and never learns why a
    /// request failed. That is deliberate, and it is why <see cref="ErrorCode.FriendBlocked"/>
    /// is also returned for a plain "no such player" case.
    /// </para>
    /// </remarks>
    public sealed class SocialService
    {
        private readonly IDbContextFactory<BackgammonDbContext> _factory;
        private readonly SocialGroupRegistry _groups;
        private readonly PresenceService _presence;
        private readonly SocialOptions _options;
        private readonly ChatOptions _chatOptions;
        private readonly ILogger<SocialService> _log;

        public SocialService(
            IDbContextFactory<BackgammonDbContext> factory,
            SocialGroupRegistry groups,
            PresenceService presence,
            IOptions<SocialOptions> options,
            IOptions<ChatOptions> chatOptions,
            ILogger<SocialService> log)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _groups = groups ?? throw new ArgumentNullException(nameof(groups));
            _presence = presence ?? throw new ArgumentNullException(nameof(presence));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _chatOptions = (chatOptions ?? throw new ArgumentNullException(nameof(chatOptions))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public async Task<FriendListDto> GetFriendsAsync(string playerId, CancellationToken ct)
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var rows = await db.Friendships
                .AsNoTracking()
                .Where(f => f.RequesterId == playerId || f.AddresseeId == playerId)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var otherIds = rows
                .Select(f => f.RequesterId == playerId ? f.AddresseeId : f.RequesterId)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var players = await db.Players
                .AsNoTracking()
                .Where(p => otherIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, ct)
                .ConfigureAwait(false);

            var friends = new List<FriendRequestDto>();
            var incoming = new List<FriendRequestDto>();
            var outgoing = new List<FriendRequestDto>();

            foreach (var row in rows)
            {
                var isRequester = string.Equals(row.RequesterId, playerId, StringComparison.Ordinal);
                var otherId = isRequester ? row.AddresseeId : row.RequesterId;
                players.TryGetValue(otherId, out var other);

                var dto = new FriendRequestDto
                {
                    FriendshipId = row.Id,
                    PlayerId = otherId,
                    DisplayName = other?.DisplayName ?? string.Empty,
                    Rating = other?.Rating ?? 0,
                    Direction = isRequester ? FriendRequestDirection.Outgoing : FriendRequestDirection.Incoming,
                    Status = row.Status,
                    CreatedAtUnixMs = row.CreatedAtUtc.ToUnixTimeMilliseconds(),
                    IsOnline = _presence.IsOnline(otherId),
                };

                switch (row.Status)
                {
                    case FriendshipStatus.Accepted:
                        friends.Add(dto);
                        break;
                    case FriendshipStatus.Pending when isRequester:
                        outgoing.Add(dto);
                        break;
                    case FriendshipStatus.Pending:
                        incoming.Add(dto);
                        break;
                    default:
                        break;
                }
            }

            return new FriendListDto
            {
                Friends = friends.OrderBy(f => f.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray(),
                PendingIncoming = incoming.OrderByDescending(f => f.CreatedAtUnixMs).ToArray(),
                PendingOutgoing = outgoing.OrderByDescending(f => f.CreatedAtUnixMs).ToArray(),
            };
        }

        public async Task<FriendRequestDto> SendFriendRequestAsync(string playerId, string targetPlayerId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(targetPlayerId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "Target player is required.");
            }

            if (string.Equals(playerId, targetPlayerId, StringComparison.Ordinal))
            {
                throw new GameException(ErrorCode.FriendSelfNotAllowed, "You cannot add yourself.");
            }

            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var target = await db.Players
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == targetPlayerId, ct)
                .ConfigureAwait(false);

            if (target is null || target.IsBot)
            {
                // Same answer as a block, so a probe cannot enumerate accounts.
                throw new GameException(ErrorCode.FriendBlocked, "This player cannot be added.");
            }

            if (await IsBlockedEitherWayAsync(db, playerId, targetPlayerId, ct).ConfigureAwait(false))
            {
                throw new GameException(ErrorCode.FriendBlocked, "This player cannot be added.");
            }

            var pairKey = FriendshipPair.Key(playerId, targetPlayerId);
            var existing = await db.Friendships
                .FirstOrDefaultAsync(f => f.PairKey == pairKey, ct)
                .ConfigureAwait(false);

            if (existing is not null)
            {
                switch (existing.Status)
                {
                    case FriendshipStatus.Accepted:
                        return await ToDtoAsync(db, existing, playerId, ct).ConfigureAwait(false);

                    case FriendshipStatus.Pending:
                        if (string.Equals(existing.RequesterId, playerId, StringComparison.Ordinal))
                        {
                            return await ToDtoAsync(db, existing, playerId, ct).ConfigureAwait(false);
                        }

                        // The other side already asked; treat this as an accept.
                        existing.Status = FriendshipStatus.Accepted;
                        existing.RespondedAtUtc = DateTimeOffset.UtcNow;
                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                        var accepted = await ToDtoAsync(db, existing, playerId, ct).ConfigureAwait(false);
                        NotifyAnswered(existing, accepted, playerId);
                        return accepted;

                    default:
                        // Declined or removed earlier: reuse the row so the pair stays unique.
                        existing.RequesterId = playerId;
                        existing.AddresseeId = targetPlayerId;
                        existing.Status = FriendshipStatus.Pending;
                        existing.CreatedAtUtc = DateTimeOffset.UtcNow;
                        existing.RespondedAtUtc = null;
                        await db.SaveChangesAsync(ct).ConfigureAwait(false);
                        var reopened = await ToDtoAsync(db, existing, playerId, ct).ConfigureAwait(false);
                        NotifyRequested(targetPlayerId, reopened);
                        return reopened;
                }
            }

            var friendCount = await db.Friendships
                .CountAsync(f => f.Status == FriendshipStatus.Accepted
                    && (f.RequesterId == playerId || f.AddresseeId == playerId), ct)
                .ConfigureAwait(false);

            if (friendCount >= _options.MaxFriends)
            {
                throw new GameException(ErrorCode.FriendLimitReached, "Your friend list is full.");
            }

            var pendingOutgoing = await db.Friendships
                .CountAsync(f => f.Status == FriendshipStatus.Pending && f.RequesterId == playerId, ct)
                .ConfigureAwait(false);

            if (pendingOutgoing >= _options.MaxPendingOutgoing)
            {
                throw new GameException(ErrorCode.FriendRequestLimitReached, "You have too many unanswered requests.");
            }

            var since = DateTimeOffset.UtcNow.AddDays(-1);
            var sentToday = await db.Friendships
                .CountAsync(f => f.RequesterId == playerId && f.CreatedAtUtc >= since, ct)
                .ConfigureAwait(false);

            if (sentToday >= _options.FriendRequestsPerDay)
            {
                throw new GameException(ErrorCode.FriendRequestLimitReached, "Daily friend request limit reached.");
            }

            var entity = new FriendshipEntity
            {
                Id = Guid.NewGuid().ToString("N"),
                RequesterId = playerId,
                AddresseeId = targetPlayerId,
                PairKey = pairKey,
                Status = FriendshipStatus.Pending,
                CreatedAtUtc = DateTimeOffset.UtcNow,
            };

            db.Friendships.Add(entity);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            var dto = await ToDtoAsync(db, entity, playerId, ct).ConfigureAwait(false);
            NotifyRequested(targetPlayerId, dto);
            return dto;
        }

        public async Task<FriendRequestDto> RespondFriendRequestAsync(string playerId, string friendshipId, bool accept, CancellationToken ct)
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var row = await db.Friendships
                .FirstOrDefaultAsync(f => f.Id == friendshipId, ct)
                .ConfigureAwait(false);

            if (row is null
                || row.Status != FriendshipStatus.Pending
                || !string.Equals(row.AddresseeId, playerId, StringComparison.Ordinal))
            {
                throw new GameException(ErrorCode.FriendRequestNotFound, "That request is no longer available.");
            }

            if (accept && await IsBlockedEitherWayAsync(db, row.RequesterId, row.AddresseeId, ct).ConfigureAwait(false))
            {
                throw new GameException(ErrorCode.FriendBlocked, "This player cannot be added.");
            }

            row.Status = accept ? FriendshipStatus.Accepted : FriendshipStatus.Declined;
            row.RespondedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            var dto = await ToDtoAsync(db, row, playerId, ct).ConfigureAwait(false);
            NotifyAnswered(row, dto, playerId);
            return dto;
        }

        public async Task RemoveFriendAsync(string playerId, string targetPlayerId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(targetPlayerId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "Target player is required.");
            }

            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var pairKey = FriendshipPair.Key(playerId, targetPlayerId);
            var row = await db.Friendships
                .FirstOrDefaultAsync(f => f.PairKey == pairKey, ct)
                .ConfigureAwait(false);

            if (row is null || row.Status != FriendshipStatus.Accepted)
            {
                return;
            }

            row.Status = FriendshipStatus.Removed;
            row.RespondedAtUtc = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            _groups.SendToPlayer(targetPlayerId, r => r.OnFriendRemoved(playerId));
        }

        public async Task BlockPlayerAsync(string playerId, string targetPlayerId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(targetPlayerId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "Target player is required.");
            }

            if (string.Equals(playerId, targetPlayerId, StringComparison.Ordinal))
            {
                throw new GameException(ErrorCode.FriendSelfNotAllowed, "You cannot block yourself.");
            }

            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var exists = await db.Blocks
                .AnyAsync(b => b.BlockerId == playerId && b.BlockedId == targetPlayerId, ct)
                .ConfigureAwait(false);

            if (!exists)
            {
                db.Blocks.Add(new BlockEntity
                {
                    BlockerId = playerId,
                    BlockedId = targetPlayerId,
                    CreatedAtUtc = DateTimeOffset.UtcNow,
                });
            }

            var pairKey = FriendshipPair.Key(playerId, targetPlayerId);
            var friendship = await db.Friendships
                .FirstOrDefaultAsync(f => f.PairKey == pairKey, ct)
                .ConfigureAwait(false);

            if (friendship is not null && friendship.Status != FriendshipStatus.Blocked)
            {
                friendship.Status = FriendshipStatus.Blocked;
                friendship.RespondedAtUtc = DateTimeOffset.UtcNow;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        public async Task UnblockPlayerAsync(string playerId, string targetPlayerId, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(targetPlayerId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "Target player is required.");
            }

            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var row = await db.Blocks
                .FirstOrDefaultAsync(b => b.BlockerId == playerId && b.BlockedId == targetPlayerId, ct)
                .ConfigureAwait(false);

            if (row is null)
            {
                return;
            }

            db.Blocks.Remove(row);

            var pairKey = FriendshipPair.Key(playerId, targetPlayerId);
            var friendship = await db.Friendships
                .FirstOrDefaultAsync(f => f.PairKey == pairKey, ct)
                .ConfigureAwait(false);

            if (friendship is not null && friendship.Status == FriendshipStatus.Blocked)
            {
                friendship.Status = FriendshipStatus.Removed;
                friendship.RespondedAtUtc = DateTimeOffset.UtcNow;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }

        public async Task<BlockedPlayersDto> GetBlockedPlayersAsync(string playerId, CancellationToken ct)
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var rows = await db.Blocks
                .AsNoTracking()
                .Where(b => b.BlockerId == playerId)
                .OrderByDescending(b => b.CreatedAtUtc)
                .ToListAsync(ct)
                .ConfigureAwait(false);

            var ids = rows.Select(b => b.BlockedId).ToList();
            var names = await db.Players
                .AsNoTracking()
                .Where(p => ids.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, p => p.DisplayName, ct)
                .ConfigureAwait(false);

            return new BlockedPlayersDto
            {
                Players = rows.Select(b => new BlockedPlayerDto
                {
                    PlayerId = b.BlockedId,
                    DisplayName = names.TryGetValue(b.BlockedId, out var name) ? name : string.Empty,
                    BlockedAtUnixMs = b.CreatedAtUtc.ToUnixTimeMilliseconds(),
                }).ToArray(),
            };
        }

        public async Task<AcceptTermsResultDto> AcceptTermsAsync(string playerId, int termsVersion, CancellationToken ct)
        {
            if (termsVersion != _chatOptions.RequiredTermsVersion)
            {
                throw new GameException(ErrorCode.InvalidRequest, "Unsupported terms version.");
            }

            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var player = await db.Players
                .FirstOrDefaultAsync(p => p.Id == playerId, ct)
                .ConfigureAwait(false);

            if (player is null)
            {
                throw new GameException(ErrorCode.AccountNotFound, "Unknown player.");
            }

            if (player.TermsAcceptedVersion < termsVersion)
            {
                player.TermsAcceptedVersion = termsVersion;
                player.TermsAcceptedAtUtc = DateTimeOffset.UtcNow;
                await db.SaveChangesAsync(ct).ConfigureAwait(false);
            }

            return new AcceptTermsResultDto
            {
                TermsAcceptedVersion = player.TermsAcceptedVersion,
                TermsAcceptedAtUnixMs = (player.TermsAcceptedAtUtc ?? DateTimeOffset.UtcNow).ToUnixTimeMilliseconds(),
            };
        }

        public async Task SetPresenceVisibilityAsync(string playerId, bool hidePresence, CancellationToken ct)
        {
            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var player = await db.Players
                .FirstOrDefaultAsync(p => p.Id == playerId, ct)
                .ConfigureAwait(false);

            if (player is null)
            {
                throw new GameException(ErrorCode.AccountNotFound, "Unknown player.");
            }

            if (player.HidePresence == hidePresence)
            {
                return;
            }

            player.HidePresence = hidePresence;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            // Re-announce so friends see the new visibility immediately.
            if (hidePresence)
            {
                _presence.SetOffline(playerId);
            }
            else if (_presence.IsOnline(playerId))
            {
                _presence.SetOnline(playerId);
            }
        }

        public async Task<PlayerSummaryDto?> FindPlayerAsync(string playerId, string displayName, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return null;
            }

            var normalized = displayName.Trim().ToUpperInvariant();

            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var player = await db.Players
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.DisplayNameNormalized == normalized && !p.IsBot, ct)
                .ConfigureAwait(false);

            if (player is null || string.Equals(player.Id, playerId, StringComparison.Ordinal))
            {
                return null;
            }

            if (await IsBlockedEitherWayAsync(db, playerId, player.Id, ct).ConfigureAwait(false))
            {
                return null;
            }

            return new PlayerSummaryDto
            {
                PlayerId = player.Id,
                DisplayName = player.DisplayName,
                Rating = player.Rating,
                IsOnline = _presence.IsOnline(player.Id),
                IsBot = player.IsBot,
            };
        }

        /// <summary>True when either player has blocked the other.</summary>
        public static async Task<bool> IsBlockedEitherWayAsync(
            BackgammonDbContext db,
            string playerA,
            string playerB,
            CancellationToken ct)
        {
            return await db.Blocks
                .AsNoTracking()
                .AnyAsync(
                    b => (b.BlockerId == playerA && b.BlockedId == playerB)
                        || (b.BlockerId == playerB && b.BlockedId == playerA),
                    ct)
                .ConfigureAwait(false);
        }

        private void NotifyRequested(string targetPlayerId, FriendRequestDto dto)
        {
            _groups.SendToPlayer(targetPlayerId, r => r.OnFriendRequestReceived(dto));
        }

        private void NotifyAnswered(FriendshipEntity row, FriendRequestDto dto, string actorId)
        {
            var otherId = string.Equals(actorId, row.RequesterId, StringComparison.Ordinal)
                ? row.AddresseeId
                : row.RequesterId;

            _groups.SendToPlayer(otherId, r => r.OnFriendRequestAnswered(dto));
        }

        private async Task<FriendRequestDto> ToDtoAsync(
            BackgammonDbContext db,
            FriendshipEntity row,
            string playerId,
            CancellationToken ct)
        {
            var isRequester = string.Equals(row.RequesterId, playerId, StringComparison.Ordinal);
            var otherId = isRequester ? row.AddresseeId : row.RequesterId;

            var other = await db.Players
                .AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == otherId, ct)
                .ConfigureAwait(false);

            return new FriendRequestDto
            {
                FriendshipId = row.Id,
                PlayerId = otherId,
                DisplayName = other?.DisplayName ?? string.Empty,
                Rating = other?.Rating ?? 0,
                Direction = isRequester ? FriendRequestDirection.Outgoing : FriendRequestDirection.Incoming,
                Status = row.Status,
                CreatedAtUnixMs = row.CreatedAtUtc.ToUnixTimeMilliseconds(),
                IsOnline = _presence.IsOnline(otherId),
            };
        }
    }
}
