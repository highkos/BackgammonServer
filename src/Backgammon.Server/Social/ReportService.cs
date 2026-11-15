using System;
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
    /// User-content reports, for Google Play UGC compliance.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A report always stores a snapshot of the reported text. Moderation must be able to
    /// judge what was actually said even if the author deletes or edits it afterwards.
    /// </para>
    /// <para>
    /// When enough distinct players report the same message it is hidden automatically and
    /// the report is left open for a human. Automatic hiding is reversible; automatic
    /// banning is not, so nothing here bans anyone.
    /// </para>
    /// </remarks>
    public sealed class ReportService
    {
        private const int MaxNoteLength = 500;

        private readonly IDbContextFactory<BackgammonDbContext> _factory;
        private readonly ChatGroupRegistry _chatGroups;
        private readonly ModerationOptions _options;
        private readonly ILogger<ReportService> _log;

        public ReportService(
            IDbContextFactory<BackgammonDbContext> factory,
            ChatGroupRegistry chatGroups,
            IOptions<ModerationOptions> options,
            ILogger<ReportService> log)
        {
            _factory = factory ?? throw new ArgumentNullException(nameof(factory));
            _chatGroups = chatGroups ?? throw new ArgumentNullException(nameof(chatGroups));
            _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
            _log = log ?? throw new ArgumentNullException(nameof(log));
        }

        public async Task<ReportResultDto> SubmitAsync(
            string reporterId,
            ReportTargetType targetType,
            string targetId,
            ReportReason reason,
            string? note,
            CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(targetId))
            {
                throw new GameException(ErrorCode.InvalidRequest, "A report target is required.");
            }

            if (note is not null && note.Length > MaxNoteLength)
            {
                throw new GameException(ErrorCode.InvalidRequest, "The note is too long.");
            }

            await using var db = await _factory.CreateDbContextAsync(ct).ConfigureAwait(false);

            var since = DateTimeOffset.UtcNow.AddDays(-1);
            var filedToday = await db.Reports
                .CountAsync(r => r.ReporterId == reporterId && r.CreatedAtUtc >= since, ct)
                .ConfigureAwait(false);

            if (filedToday >= _options.ReportsPerDay)
            {
                throw new GameException(ErrorCode.ReportRateLimited, "Daily report limit reached.");
            }

            var duplicate = await db.Reports
                .AnyAsync(
                    r => r.ReporterId == reporterId
                        && r.TargetType == targetType
                        && r.TargetId == targetId,
                    ct)
                .ConfigureAwait(false);

            if (duplicate)
            {
                throw new GameException(ErrorCode.ReportDuplicate, "You have already reported this.");
            }

            var (targetPlayerId, snapshot) = await ResolveTargetAsync(db, reporterId, targetType, targetId, ct)
                .ConfigureAwait(false);

            var entity = new ReportEntity
            {
                Id = Guid.NewGuid().ToString("N"),
                ReporterId = reporterId,
                TargetType = targetType,
                TargetId = targetId,
                TargetPlayerId = targetPlayerId,
                Reason = reason,
                Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim(),
                ContentSnapshot = snapshot,
                Status = ReportStatus.Open,
                CreatedAtUtc = DateTimeOffset.UtcNow,
            };

            db.Reports.Add(entity);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            if (targetType == ReportTargetType.Message)
            {
                await TryAutoHideAsync(db, targetId, ct).ConfigureAwait(false);
            }

            return new ReportResultDto { ReportId = entity.Id, Status = entity.Status };
        }

        private static async Task<(string? TargetPlayerId, string? Snapshot)> ResolveTargetAsync(
            BackgammonDbContext db,
            string reporterId,
            ReportTargetType targetType,
            string targetId,
            CancellationToken ct)
        {
            switch (targetType)
            {
                case ReportTargetType.Message:
                {
                    var message = await db.ChatMessages
                        .AsNoTracking()
                        .FirstOrDefaultAsync(m => m.Id == targetId, ct)
                        .ConfigureAwait(false);

                    if (message is null)
                    {
                        throw new GameException(ErrorCode.ReportTargetNotFound, "That message no longer exists.");
                    }

                    if (string.Equals(message.SenderId, reporterId, StringComparison.Ordinal))
                    {
                        throw new GameException(ErrorCode.InvalidRequest, "You cannot report your own message.");
                    }

                    return (message.SenderId, message.Content);
                }

                case ReportTargetType.Player:
                {
                    var player = await db.Players
                        .AsNoTracking()
                        .FirstOrDefaultAsync(p => p.Id == targetId, ct)
                        .ConfigureAwait(false);

                    if (player is null)
                    {
                        throw new GameException(ErrorCode.ReportTargetNotFound, "That player no longer exists.");
                    }

                    if (string.Equals(player.Id, reporterId, StringComparison.Ordinal))
                    {
                        throw new GameException(ErrorCode.InvalidRequest, "You cannot report yourself.");
                    }

                    return (player.Id, null);
                }

                case ReportTargetType.Match:
                {
                    var match = await db.Matches
                        .AsNoTracking()
                        .FirstOrDefaultAsync(m => m.Id == targetId, ct)
                        .ConfigureAwait(false);

                    if (match is null)
                    {
                        throw new GameException(ErrorCode.ReportTargetNotFound, "That match no longer exists.");
                    }

                    if (!string.Equals(match.WhitePlayerId, reporterId, StringComparison.Ordinal)
                        && !string.Equals(match.BlackPlayerId, reporterId, StringComparison.Ordinal))
                    {
                        throw new GameException(ErrorCode.NotAMatchParticipant, "You were not in that match.");
                    }

                    var opponent = string.Equals(match.WhitePlayerId, reporterId, StringComparison.Ordinal)
                        ? match.BlackPlayerId
                        : match.WhitePlayerId;

                    return (opponent, null);
                }

                default:
                    throw new GameException(ErrorCode.InvalidRequest, "Unknown report target.");
            }
        }

        private async Task TryAutoHideAsync(BackgammonDbContext db, string messageId, CancellationToken ct)
        {
            var distinctReporters = await db.Reports
                .AsNoTracking()
                .Where(r => r.TargetType == ReportTargetType.Message && r.TargetId == messageId)
                .Select(r => r.ReporterId)
                .Distinct()
                .CountAsync(ct)
                .ConfigureAwait(false);

            if (distinctReporters < _options.AutoHideReportThreshold)
            {
                return;
            }

            var message = await db.ChatMessages
                .FirstOrDefaultAsync(m => m.Id == messageId, ct)
                .ConfigureAwait(false);

            if (message is null || message.IsHidden)
            {
                return;
            }

            message.IsHidden = true;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            _chatGroups.Broadcast(
                message.ChannelId,
                excludedPlayerId: null,
                send: receiver => receiver.OnChatMessageHidden(message.ChannelId, message.Id));

            _log.LogInformation(
                "Chat message {MessageId} auto-hidden after {Count} distinct reports.",
                messageId,
                distinctReporters);
        }
    }
}
