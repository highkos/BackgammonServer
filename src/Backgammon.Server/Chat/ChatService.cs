using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Backgammon.Contracts.Dto;
using Backgammon.Contracts.Protocol;
using Backgammon.Rules.Social;
using Backgammon.Server.Configuration;
using Backgammon.Server.Data;
using Backgammon.Server.Infrastructure;
using Backgammon.Server.Matches;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Backgammon.Server.Chat
{
    /// <summary>
    /// Free-text chat orchestration: authorization, moderation, persistence and fan-out.
    /// </summary>
    /// <remarks>
    /// Every entry point re-derives the caller's rights from the channel identifier. The
    /// client never supplies a membership claim, so inventing a channel id cannot widen
    /// access.
    /// </remarks>
    public sealed class ChatService
    {
        private readonly BackgammonDbContext _db;
        private readonly ChatWritePipeline _pipeline;
        private readonly ChatGroupRegistry _groups;
        private readonly ChatRateLimiter _limiter;
        private readonly IContentFilter _filter;
        private readonly MatchSessionRegistry _matches;
        private readonly IClock _clock;
        private readonly ChatOptions _options;
        private readonly ModerationOptions _moderation;
        private readonly ILogger<ChatService> _log;

        public ChatService(
            BackgammonDbContext db,
            ChatWritePipeline pipeline,
            ChatGroupRegistry groups,
            ChatRateLimiter limiter,
            IContentFilter filter,
            MatchSessionRegistry matches,
            IClock clock,
            IOptions<ChatOptions> options,
            IOptions<ModerationOptions> moderation,
            ILogger<ChatService> log)
        {
            _db = db ?? throw new ArgumentNullException(nameof(db));
            _pipeline = pipeline ?? throw new ArgumentNullException(nameof(pipeline));
            _groups = groups ?? throw new ArgumentNullException(nameof(groups));
            _limiter = limiter ?? throw new ArgumentNullException(nameof(limiter));
            _filter = filter ?? throw new ArgumentNullException(nameof(filter));
            _matches = matches ?? throw new ArgumentNullException(nameof(matches));
            _clock = clock ?? throw new ArgumentNullException(nameof(clock));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _moderation = (moderation ?? throw new ArgumentNullException(nameof(moderation))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public async Task<HelloResultDto> HelloAsync(string playerId, CancellationToken cancellationToken)
        {
            var player = await LoadPlayerAsync(playerId, cancellationToken).ConfigureAwait(false);

            var pending = await _db.MessageDeliveries
                .CountAsync(d => d.RecipientId == playerId && d.DeliveredAtUtc == null, cancellationToken)
                .ConfigureAwait(false);

            var friendRequests = await _db.Friendships
                .CountAsync(
                    f => f.AddresseeId == playerId && f.Status == FriendshipStatus.Pending,
                    cancellationToken)
                .ConfigureAwait(false);

            var required = _options.RequiredTermsVersion;
            return new HelloResultDto
            {
                PendingMessageCount = pending,
                PendingFriendRequestCount = friendRequests,
                ServerProtocolVersion = ProtocolVersion.Current,
                ServerTimeUnixMs = _clock.UtcNow.ToUnixTimeMilliseconds(),
                RequiresTermsAcceptance = required > 0 && player.TermsAcceptedVersion < required,
                RequiredTermsVersion = required,
            };
        }

        public async Task<SendMessageResultDto> SendMessageAsync(
            string playerId,
            SendMessageRequest request,
            CancellationToken cancellationToken)
        {
            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            if (!_options.Enabled)
            {
                throw new GameException(ErrorCode.ChatNotAllowed, "Free-text chat is disabled on this server.");
            }

            var channel = ChatChannelId.Parse(request.ChannelId);
            var player = await LoadPlayerAsync(playerId, cancellationToken).ConfigureAwait(false);

            await AuthorizeAsync(playerId, channel, cancellationToken).ConfigureAwait(false);
            EnsureCanSpeak(player);

            var clientMessageId = NormalizeClientMessageId(request.ClientMessageId);

            var existing = await _db.ChatMessages
                .FirstOrDefaultAsync(
                    m => m.SenderId == playerId && m.ClientMessageId == clientMessageId,
                    cancellationToken)
                .ConfigureAwait(false);

            if (existing is not null)
            {
                return new SendMessageResultDto
                {
                    Message = ToDto(existing, playerId),
                    WasDuplicate = true,
                    WasMasked = existing.OriginalContent is not null,
                };
            }

            _limiter.Enforce(playerId, channel.Value);

            var content = request.Content ?? string.Empty;
            if (content.Length > _options.MaxContentLength)
            {
                throw new GameException(ErrorCode.ChatContentInvalid, "The message is too long.");
            }

            var verdict = _filter.Inspect(content);
            if (verdict.Verdict == ContentFilterVerdict.Reject)
            {
                await RecordViolationAsync(player, verdict.Reason, cancellationToken).ConfigureAwait(false);
                throw new GameException(ErrorCode.ChatContentRejected, "The message was rejected by the content filter.");
            }

            var now = _clock.UtcNow;
            var entity = new ChatMessageEntity
            {
                Id = "c_" + Guid.NewGuid().ToString("N"),
                ChannelId = channel.Value,
                ChannelKind = channel.Kind,
                SenderId = playerId,
                SenderDisplayName = player.DisplayName,
                Content = verdict.Text,
                OriginalContent = verdict.Verdict == ContentFilterVerdict.Mask ? content : null,
                ClientMessageId = clientMessageId,
                IsHidden = false,
                CreatedAtUtc = now,
            };

            var stored = await _pipeline.AppendAsync(entity, cancellationToken).ConfigureAwait(false);
            var dto = ToDto(stored, playerId);

            // IsMine is per-recipient, so the fan-out copy must not carry the sender's view.
            var forOthers = ToDto(stored, viewerId: null);

            if (channel.Kind == ChatChannelKind.Direct)
            {
                await RecordDeliveryAsync(stored, channel, playerId, cancellationToken).ConfigureAwait(false);
            }

            _groups.Broadcast(channel.Value, playerId, receiver => receiver.OnChatMessage(forOthers));

            if (channel.Kind == ChatChannelKind.Direct)
            {
                var other = channel.OtherDirectParticipant(playerId);
                _groups.SendToPlayer(other, receiver => receiver.OnChatMessage(forOthers));
            }

            return new SendMessageResultDto
            {
                Message = dto,
                WasDuplicate = false,
                WasMasked = verdict.Verdict == ContentFilterVerdict.Mask,
            };
        }

        public async Task<GetMessagesResultDto> GetMessagesAsync(
            string playerId,
            GetMessagesRequest request,
            CancellationToken cancellationToken)
        {
            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            var channel = ChatChannelId.Parse(request.ChannelId);
            await AuthorizeAsync(playerId, channel, cancellationToken).ConfigureAwait(false);

            var limit = Math.Clamp(request.Limit, 1, 200);
            var after = Math.Max(0, request.AfterSequence);

            var rows = await _db.ChatMessages
                .Where(m => m.ChannelId == channel.Value && m.Sequence > after && !m.IsHidden)
                .OrderBy(m => m.Sequence)
                .Take(limit + 1)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var hasMore = rows.Count > limit;
            if (hasMore)
            {
                rows.RemoveAt(rows.Count - 1);
            }

            return new GetMessagesResultDto
            {
                Messages = rows.Select(m => ToDto(m, playerId)).ToArray(),
                HasMore = hasMore,
            };
        }

        public async Task<ChannelMembersDto> JoinChannelAsync(
            string playerId,
            JoinChannelRequest request,
            CancellationToken cancellationToken)
        {
            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            var channel = ChatChannelId.Parse(request.ChannelId);
            await AuthorizeAsync(playerId, channel, cancellationToken).ConfigureAwait(false);

            if (channel.Kind == ChatChannelKind.Room)
            {
                var room = await _db.ChatRooms
                    .FirstOrDefaultAsync(r => r.Id == channel.Key, cancellationToken)
                    .ConfigureAwait(false);

                if (room is null || !room.IsEnabled)
                {
                    throw new GameException(ErrorCode.ChatChannelNotFound, "The room does not exist.");
                }

                if (_groups.MemberCount(channel.Value) >= room.MaxMembers)
                {
                    throw new GameException(ErrorCode.ChatChannelFull, "The room is full.");
                }
            }

            return await BuildMembersAsync(channel, cancellationToken).ConfigureAwait(false);
        }

        public Task LeaveChannelAsync(string playerId, LeaveChannelRequest request)
        {
            if (request is null)
            {
                throw new GameException(ErrorCode.InvalidRequest, "request is required.");
            }

            var channel = ChatChannelId.Parse(request.ChannelId);
            _groups.RemoveChannelMember(channel.Value, playerId);
            return Task.CompletedTask;
        }

        public async Task<ChatRoomsDto> ListRoomsAsync(CancellationToken cancellationToken)
        {
            var rooms = await _db.ChatRooms
                .Where(r => r.IsEnabled)
                .OrderBy(r => r.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return new ChatRoomsDto
            {
                Rooms = rooms.Select(r => new ChatRoomDto
                {
                    RoomId = r.Id,
                    DisplayName = r.DisplayName,
                    Language = r.Language,
                    MaxMembers = r.MaxMembers,
                    MemberCount = _groups.MemberCount(ChatChannelId.ForRoom(r.Id).Value),
                }).ToArray(),
            };
        }

        public async Task<PendingMessagesResultDto> GetPendingMessagesAsync(
            string playerId,
            GetPendingMessagesRequest request,
            CancellationToken cancellationToken)
        {
            var limit = Math.Clamp(request?.Limit ?? 50, 1, _options.MaxPendingMessages);

            var pending = await _db.MessageDeliveries
                .Where(d => d.RecipientId == playerId && d.DeliveredAtUtc == null)
                .OrderBy(d => d.Id)
                .Take(limit + 1)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var truncated = pending.Count > limit;
            if (truncated)
            {
                pending.RemoveAt(pending.Count - 1);
            }

            if (pending.Count == 0)
            {
                return new PendingMessagesResultDto { Truncated = false };
            }

            var messageIds = pending.Select(d => d.MessageId).ToList();
            var messages = await _db.ChatMessages
                .Where(m => messageIds.Contains(m.Id) && !m.IsHidden)
                .OrderBy(m => m.CreatedAtUtc)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var now = _clock.UtcNow;
            foreach (var delivery in pending)
            {
                delivery.DeliveredAtUtc = now;
            }

            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            return new PendingMessagesResultDto
            {
                Messages = messages.Select(m => ToDto(m, playerId)).ToArray(),
                Truncated = truncated,
            };
        }

        /// <summary>Hides a message after moderation and tells everyone who already saw it.</summary>
        public async Task HideMessageAsync(string messageId, CancellationToken cancellationToken)
        {
            var message = await _db.ChatMessages
                .FirstOrDefaultAsync(m => m.Id == messageId, cancellationToken)
                .ConfigureAwait(false);

            if (message is null || message.IsHidden)
            {
                return;
            }

            message.IsHidden = true;
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _groups.Broadcast(
                message.ChannelId,
                null,
                receiver => receiver.OnChatMessageHidden(message.ChannelId, message.Id));
        }

        // ---------------------------------------------------------------------

        private async Task AuthorizeAsync(string playerId, ChatChannelId channel, CancellationToken cancellationToken)
        {
            switch (channel.Kind)
            {
                case ChatChannelKind.Match:
                {
                    var session = _matches.Get(channel.Key);
                    if (session is null)
                    {
                        throw new GameException(ErrorCode.ChatChannelNotFound, "The match does not exist.");
                    }

                    var seated = string.Equals(session.White.PlayerId, playerId, StringComparison.Ordinal)
                        || string.Equals(session.Black.PlayerId, playerId, StringComparison.Ordinal);

                    if (!seated)
                    {
                        throw new GameException(ErrorCode.ChatChannelNotFound, "The match does not exist.");
                    }

                    return;
                }

                case ChatChannelKind.Room:
                {
                    var exists = await _db.ChatRooms
                        .AnyAsync(r => r.Id == channel.Key && r.IsEnabled, cancellationToken)
                        .ConfigureAwait(false);

                    if (!exists)
                    {
                        throw new GameException(ErrorCode.ChatChannelNotFound, "The room does not exist.");
                    }

                    return;
                }

                case ChatChannelKind.Direct:
                {
                    if (!channel.IsDirectParticipant(playerId))
                    {
                        throw new GameException(ErrorCode.ChatChannelNotFound, "The channel does not exist.");
                    }

                    var other = channel.OtherDirectParticipant(playerId);
                    await EnsureFriendsAsync(playerId, other, cancellationToken).ConfigureAwait(false);
                    return;
                }

                default:
                    throw new GameException(ErrorCode.ChatChannelNotFound, "The channel does not exist.");
            }
        }

        private async Task EnsureFriendsAsync(string playerId, string otherId, CancellationToken cancellationToken)
        {
            var blocked = await _db.Blocks
                .AnyAsync(
                    b => (b.BlockerId == playerId && b.BlockedId == otherId)
                        || (b.BlockerId == otherId && b.BlockedId == playerId),
                    cancellationToken)
                .ConfigureAwait(false);

            if (blocked)
            {
                throw new GameException(ErrorCode.FriendBlocked, "Direct messages are not available with this player.");
            }

            var pairKey = FriendshipPair.Key(playerId, otherId);
            var friends = await _db.Friendships
                .AnyAsync(f => f.PairKey == pairKey && f.Status == FriendshipStatus.Accepted, cancellationToken)
                .ConfigureAwait(false);

            if (!friends)
            {
                throw new GameException(ErrorCode.NotFriends, "Direct messages are only available between friends.");
            }
        }

        private void EnsureCanSpeak(PlayerEntity player)
        {
            if (player.IsBanned)
            {
                throw new GameException(ErrorCode.AccountDisabled, "This account is not allowed to chat.");
            }

            var required = _options.RequiredTermsVersion;
            if (required > 0 && player.TermsAcceptedVersion < required)
            {
                throw new GameException(ErrorCode.TermsNotAccepted, "The user-content terms must be accepted first.");
            }

            if (player.MuteUntilUtc is { } until && until > _clock.UtcNow)
            {
                throw new GameException(ErrorCode.ChatMuted, "You are muted and cannot send messages right now.");
            }
        }

        private async Task RecordViolationAsync(PlayerEntity player, string? reason, CancellationToken cancellationToken)
        {
            var now = _clock.UtcNow;
            var window = TimeSpan.FromMinutes(_moderation.ViolationWindowMinutes);

            if (player.ChatViolationWindowStartUtc is null || now - player.ChatViolationWindowStartUtc.Value > window)
            {
                player.ChatViolationWindowStartUtc = now;
                player.ChatViolationCount = 0;
            }

            player.ChatViolationCount++;

            var rule = _moderation.MuteEscalation
                .Where(r => r.Violations <= player.ChatViolationCount)
                .OrderByDescending(r => r.Violations)
                .FirstOrDefault();

            if (rule is not null)
            {
                var until = now.AddMinutes(rule.Minutes);
                if (player.MuteUntilUtc is null || player.MuteUntilUtc < until)
                {
                    player.MuteUntilUtc = until;
                }
            }

            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            _log.LogInformation(
                "Chat violation for player {PlayerId}: reason={Reason} count={Count} mutedUntil={MutedUntil}",
                player.Id,
                reason ?? "unknown",
                player.ChatViolationCount,
                player.MuteUntilUtc);
        }

        private async Task RecordDeliveryAsync(
            ChatMessageEntity message,
            ChatChannelId channel,
            string senderId,
            CancellationToken cancellationToken)
        {
            var recipient = channel.OtherDirectParticipant(senderId);
            if (_groups.IsOnline(recipient))
            {
                return;
            }

            _db.MessageDeliveries.Add(new MessageDeliveryEntity
            {
                MessageId = message.Id,
                RecipientId = recipient,
                DeliveredAtUtc = null,
            });

            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<ChannelMembersDto> BuildMembersAsync(ChatChannelId channel, CancellationToken cancellationToken)
        {
            var ids = _groups.MemberIds(channel.Value);
            if (ids.Count == 0)
            {
                return new ChannelMembersDto { ChannelId = channel.Value };
            }

            var players = await _db.Players
                .Where(p => ids.Contains(p.Id))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            return new ChannelMembersDto
            {
                ChannelId = channel.Value,
                Members = players.Select(p => new ChannelMemberDto
                {
                    PlayerId = p.Id,
                    DisplayName = p.DisplayName,
                    Rating = p.Rating,
                    IsOnline = true,
                }).ToArray(),
            };
        }

        private async Task<PlayerEntity> LoadPlayerAsync(string playerId, CancellationToken cancellationToken)
        {
            return await _db.Players
                .FirstOrDefaultAsync(p => p.Id == playerId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new GameException(ErrorCode.AccountNotFound, "account not found");
        }

        private static string NormalizeClientMessageId(string? value)
        {
            if (string.IsNullOrWhiteSpace(value) || value!.Length > 64)
            {
                throw new GameException(ErrorCode.InvalidRequest, "clientMessageId is required.");
            }

            return value;
        }

        private static ChatMessageDto ToDto(ChatMessageEntity entity, string? viewerId)
        {
            return new ChatMessageDto
            {
                MessageId = entity.Id,
                ChannelId = entity.ChannelId,
                ChannelKind = entity.ChannelKind,
                Sequence = entity.Sequence,
                SenderId = entity.SenderId,
                SenderDisplayName = entity.SenderDisplayName,
                Content = entity.Content,
                ServerTimeUnixMs = entity.CreatedAtUtc.ToUnixTimeMilliseconds(),
                IsMine = viewerId is not null && string.Equals(entity.SenderId, viewerId, StringComparison.Ordinal),
            };
        }
    }
}
