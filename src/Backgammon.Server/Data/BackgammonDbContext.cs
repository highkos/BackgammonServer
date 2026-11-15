using System;
using System.Collections.Generic;
using Backgammon.Contracts.Dto;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Backgammon.Server.Data
{
    public sealed class PlayerEntity
    {
        public string Id { get; set; } = string.Empty;

        public string DisplayName { get; set; } = string.Empty;

        /// <summary>Upper-cased display name, used for the uniqueness index.</summary>
        public string DisplayNameNormalized { get; set; } = string.Empty;

        /// <summary>HMAC of the device identifier. The raw identifier is never stored.</summary>
        public string DeviceHash { get; set; } = string.Empty;

        public int Rating { get; set; }

        public bool IsBot { get; set; }

        public DateTimeOffset CreatedAtUtc { get; set; }

        public DateTimeOffset LastSeenAtUtc { get; set; }

        /// <summary>Chat is refused while this is in the future.</summary>
        public DateTimeOffset? MuteUntilUtc { get; set; }

        /// <summary>Number of filter rejections inside the current violation window.</summary>
        public int ChatViolationCount { get; set; }

        /// <summary>Start of the rolling violation window used for mute escalation.</summary>
        public DateTimeOffset? ChatViolationWindowStartUtc { get; set; }

        /// <summary>User-content terms version the player has accepted; 0 means none.</summary>
        public int TermsAcceptedVersion { get; set; }

        public DateTimeOffset? TermsAcceptedAtUtc { get; set; }

        /// <summary>When true, friends do not see this player's online state.</summary>
        public bool HidePresence { get; set; }

        /// <summary>Set by a human moderator. Checked at token issue and hub connect.</summary>
        public bool IsBanned { get; set; }
    }

    public sealed class MatchEntity
    {
        public string Id { get; set; } = string.Empty;

        public string WhitePlayerId { get; set; } = string.Empty;

        public string BlackPlayerId { get; set; } = string.Empty;

        public bool WhiteIsBot { get; set; }

        public bool BlackIsBot { get; set; }

        public MatchPhase Phase { get; set; }

        public int StateVersion { get; set; }

        public int TargetPoints { get; set; }

        public int ScoreWhite { get; set; }

        public int ScoreBlack { get; set; }

        public CheckerColor Winner { get; set; }

        public MatchEndReason EndReason { get; set; }

        /// <summary>Serialized <see cref="MatchStateDto"/>. Written at the end of every turn.</summary>
        public string StateJson { get; set; } = string.Empty;

        public DateTimeOffset CreatedAtUtc { get; set; }

        public DateTimeOffset UpdatedAtUtc { get; set; }

        public DateTimeOffset? FinishedAtUtc { get; set; }

        public bool RatingApplied { get; set; }
    }

    /// <summary>Audit trail of every dice roll. Used for anti-cheat review.</summary>
    public sealed class MatchDiceRollEntity
    {
        public long Id { get; set; }

        public string MatchId { get; set; } = string.Empty;

        public int StateVersion { get; set; }

        public byte Die1 { get; set; }

        public byte Die2 { get; set; }

        public bool IsDouble { get; set; }

        public DateTimeOffset CreatedAtUtc { get; set; }
    }

    /// <summary>Audit trail of every accepted sub-move.</summary>
    public sealed class MatchMoveEntity
    {
        public long Id { get; set; }

        public string MatchId { get; set; } = string.Empty;

        public int StateVersion { get; set; }

        public string PlayerId { get; set; } = string.Empty;

        public long ClientSeq { get; set; }

        public int MoveIndex { get; set; }

        public sbyte From { get; set; }

        public sbyte To { get; set; }

        public byte Die { get; set; }

        public DateTimeOffset CreatedAtUtc { get; set; }
    }

    public sealed class RatingHistoryEntity
    {
        public long Id { get; set; }

        public string PlayerId { get; set; } = string.Empty;

        public string MatchId { get; set; } = string.Empty;

        public int RatingBefore { get; set; }

        public int RatingAfter { get; set; }

        public DateTimeOffset CreatedAtUtc { get; set; }
    }

    /// <summary>One persisted free-text chat message.</summary>
    public sealed class ChatMessageEntity
    {
        public string Id { get; set; } = string.Empty;

        /// <summary><c>match:{id}</c>, <c>room:{id}</c> or <c>dm:{low}:{high}</c>.</summary>
        public string ChannelId { get; set; } = string.Empty;

        public ChatChannelKind ChannelKind { get; set; }

        /// <summary>Monotonic within <see cref="ChannelId"/>.</summary>
        public long Sequence { get; set; }

        public string SenderId { get; set; } = string.Empty;

        /// <summary>Display name frozen at send time, so history survives a rename.</summary>
        public string SenderDisplayName { get; set; } = string.Empty;

        /// <summary>Final, filtered text that clients receive.</summary>
        public string Content { get; set; } = string.Empty;

        /// <summary>Pre-filter text, kept only when the filter masked or rejected something.</summary>
        public string? OriginalContent { get; set; }

        /// <summary>Client-generated idempotency key.</summary>
        public string ClientMessageId { get; set; } = string.Empty;

        public bool IsHidden { get; set; }

        public DateTimeOffset CreatedAtUtc { get; set; }
    }

    /// <summary>Per-recipient delivery state, used for offline direct messages.</summary>
    public sealed class MessageDeliveryEntity
    {
        public long Id { get; set; }

        public string MessageId { get; set; } = string.Empty;

        public string RecipientId { get; set; } = string.Empty;

        public DateTimeOffset? DeliveredAtUtc { get; set; }

        public DateTimeOffset? ReadAtUtc { get; set; }
    }

    /// <summary>A configured public chat room. Seeded from configuration, never user-created.</summary>
    public sealed class ChatRoomEntity
    {
        public string Id { get; set; } = string.Empty;

        public string DisplayName { get; set; } = string.Empty;

        public string Language { get; set; } = string.Empty;

        public bool IsEnabled { get; set; }

        public int MaxMembers { get; set; }

        public DateTimeOffset CreatedAtUtc { get; set; }
    }

    /// <summary>A friend request or an established friendship. One row per player pair.</summary>
    public sealed class FriendshipEntity
    {
        public string Id { get; set; } = string.Empty;

        public string RequesterId { get; set; } = string.Empty;

        public string AddresseeId { get; set; } = string.Empty;

        /// <summary>Order-independent pair key, so a pair can only ever have one row.</summary>
        public string PairKey { get; set; } = string.Empty;

        public FriendshipStatus Status { get; set; }

        public DateTimeOffset CreatedAtUtc { get; set; }

        public DateTimeOffset? RespondedAtUtc { get; set; }
    }

    /// <summary>A one-way block. Blocking is silent: the blocked player is never told.</summary>
    public sealed class BlockEntity
    {
        public long Id { get; set; }

        public string BlockerId { get; set; } = string.Empty;

        public string BlockedId { get; set; } = string.Empty;

        public DateTimeOffset CreatedAtUtc { get; set; }
    }

    /// <summary>A user-content report, for Google Play UGC compliance.</summary>
    public sealed class ReportEntity
    {
        public string Id { get; set; } = string.Empty;

        public string ReporterId { get; set; } = string.Empty;

        public ReportTargetType TargetType { get; set; }

        public string TargetId { get; set; } = string.Empty;

        /// <summary>Derived owner of the target, so moderation can query by player.</summary>
        public string? TargetPlayerId { get; set; }

        public ReportReason Reason { get; set; }

        public string? Note { get; set; }

        /// <summary>Copy of the reported text at report time, so later edits cannot hide it.</summary>
        public string? ContentSnapshot { get; set; }

        public ReportStatus Status { get; set; }

        public DateTimeOffset CreatedAtUtc { get; set; }

        public DateTimeOffset? ReviewedAtUtc { get; set; }

        public string? ReviewerNote { get; set; }
    }

    /// <summary>A ranked season. At most one row has <see cref="IsActive"/> set.</summary>
    public sealed class SeasonEntity
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public DateTimeOffset StartsAtUtc { get; set; }

        public DateTimeOffset EndsAtUtc { get; set; }

        public bool IsActive { get; set; }
    }

    /// <summary>Per-season rating and win counters for one player.</summary>
    public sealed class PlayerSeasonStatEntity
    {
        public long Id { get; set; }

        public string SeasonId { get; set; } = string.Empty;

        public string PlayerId { get; set; } = string.Empty;

        public int Rating { get; set; }

        public int PeakRating { get; set; }

        public int GamesPlayed { get; set; }

        public int GamesWon { get; set; }

        /// <summary>Filled in when the season closes.</summary>
        public int? FinalRank { get; set; }
    }

    /// <summary>A materialised leaderboard page, regenerated periodically (ADR-032).</summary>
    public sealed class LeaderboardSnapshotEntity
    {
        public long Id { get; set; }

        public LeaderboardScope Scope { get; set; }

        public string? SeasonId { get; set; }

        public int Rank { get; set; }

        public string PlayerId { get; set; } = string.Empty;

        public string DisplayName { get; set; } = string.Empty;

        public int Rating { get; set; }

        public int GamesPlayed { get; set; }

        public DateTimeOffset GeneratedAtUtc { get; set; }
    }

    public sealed class BackgammonDbContext : DbContext
    {
        public BackgammonDbContext(DbContextOptions<BackgammonDbContext> options)
            : base(options)
        {
        }

        public DbSet<PlayerEntity> Players => Set<PlayerEntity>();

        public DbSet<MatchEntity> Matches => Set<MatchEntity>();

        public DbSet<MatchDiceRollEntity> MatchDiceRolls => Set<MatchDiceRollEntity>();

        public DbSet<MatchMoveEntity> MatchMoves => Set<MatchMoveEntity>();

        public DbSet<RatingHistoryEntity> RatingHistory => Set<RatingHistoryEntity>();

        public DbSet<ChatMessageEntity> ChatMessages => Set<ChatMessageEntity>();

        public DbSet<MessageDeliveryEntity> MessageDeliveries => Set<MessageDeliveryEntity>();

        public DbSet<ChatRoomEntity> ChatRooms => Set<ChatRoomEntity>();

        public DbSet<FriendshipEntity> Friendships => Set<FriendshipEntity>();

        public DbSet<BlockEntity> Blocks => Set<BlockEntity>();

        public DbSet<ReportEntity> Reports => Set<ReportEntity>();

        public DbSet<SeasonEntity> Seasons => Set<SeasonEntity>();

        public DbSet<PlayerSeasonStatEntity> PlayerSeasonStats => Set<PlayerSeasonStatEntity>();

        public DbSet<LeaderboardSnapshotEntity> LeaderboardSnapshots => Set<LeaderboardSnapshotEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            if (modelBuilder == null)
            {
                throw new ArgumentNullException(nameof(modelBuilder));
            }

            modelBuilder.Entity<PlayerEntity>(e =>
            {
                e.ToTable("Players");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).HasMaxLength(64);
                e.Property(x => x.DisplayName).HasMaxLength(32).IsRequired();
                e.Property(x => x.DisplayNameNormalized).HasMaxLength(32).IsRequired();
                e.Property(x => x.DeviceHash).HasMaxLength(64).IsRequired();
                e.HasIndex(x => x.DisplayNameNormalized).IsUnique();
                e.HasIndex(x => x.DeviceHash).IsUnique();
            });

            modelBuilder.Entity<MatchEntity>(e =>
            {
                e.ToTable("Matches");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).HasMaxLength(64);
                e.Property(x => x.WhitePlayerId).HasMaxLength(64).IsRequired();
                e.Property(x => x.BlackPlayerId).HasMaxLength(64).IsRequired();
                e.Property(x => x.StateJson).IsRequired();
                e.HasIndex(x => x.Phase);
                e.HasIndex(x => x.WhitePlayerId);
                e.HasIndex(x => x.BlackPlayerId);
            });

            modelBuilder.Entity<MatchDiceRollEntity>(e =>
            {
                e.ToTable("MatchDiceRolls");
                e.HasKey(x => x.Id);
                e.Property(x => x.MatchId).HasMaxLength(64).IsRequired();
                e.HasIndex(x => x.MatchId);
            });

            modelBuilder.Entity<MatchMoveEntity>(e =>
            {
                e.ToTable("MatchMoves");
                e.HasKey(x => x.Id);
                e.Property(x => x.MatchId).HasMaxLength(64).IsRequired();
                e.Property(x => x.PlayerId).HasMaxLength(64).IsRequired();
                e.HasIndex(x => x.MatchId);
            });

            modelBuilder.Entity<RatingHistoryEntity>(e =>
            {
                e.ToTable("RatingHistory");
                e.HasKey(x => x.Id);
                e.Property(x => x.PlayerId).HasMaxLength(64).IsRequired();
                e.Property(x => x.MatchId).HasMaxLength(64).IsRequired();
                e.HasIndex(x => x.PlayerId);
            });

            modelBuilder.Entity<ChatMessageEntity>(e =>
            {
                e.ToTable("ChatMessages");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).HasMaxLength(64);
                e.Property(x => x.ChannelId).HasMaxLength(160).IsRequired();
                e.Property(x => x.SenderId).HasMaxLength(64).IsRequired();
                e.Property(x => x.SenderDisplayName).HasMaxLength(32).IsRequired();
                e.Property(x => x.Content).HasMaxLength(2000).IsRequired();
                e.Property(x => x.OriginalContent).HasMaxLength(2000);
                e.Property(x => x.ClientMessageId).HasMaxLength(64).IsRequired();
                e.HasIndex(x => new { x.SenderId, x.ClientMessageId }).IsUnique();
                e.HasIndex(x => new { x.ChannelId, x.Sequence }).IsUnique();
                e.HasIndex(x => new { x.ChannelId, x.CreatedAtUtc });
                e.HasIndex(x => x.CreatedAtUtc);
            });

            modelBuilder.Entity<MessageDeliveryEntity>(e =>
            {
                e.ToTable("MessageDeliveries");
                e.HasKey(x => x.Id);
                e.Property(x => x.MessageId).HasMaxLength(64).IsRequired();
                e.Property(x => x.RecipientId).HasMaxLength(64).IsRequired();
                e.HasIndex(x => new { x.MessageId, x.RecipientId }).IsUnique();
                e.HasIndex(x => new { x.RecipientId, x.DeliveredAtUtc });
            });

            modelBuilder.Entity<ChatRoomEntity>(e =>
            {
                e.ToTable("ChatRooms");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).HasMaxLength(32);
                e.Property(x => x.DisplayName).HasMaxLength(64).IsRequired();
                e.Property(x => x.Language).HasMaxLength(8).IsRequired();
            });

            modelBuilder.Entity<FriendshipEntity>(e =>
            {
                e.ToTable("Friendships");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).HasMaxLength(64);
                e.Property(x => x.RequesterId).HasMaxLength(64).IsRequired();
                e.Property(x => x.AddresseeId).HasMaxLength(64).IsRequired();
                e.Property(x => x.PairKey).HasMaxLength(129).IsRequired();
                e.HasIndex(x => x.PairKey).IsUnique();
                e.HasIndex(x => new { x.RequesterId, x.Status });
                e.HasIndex(x => new { x.AddresseeId, x.Status });
            });

            modelBuilder.Entity<BlockEntity>(e =>
            {
                e.ToTable("Blocks");
                e.HasKey(x => x.Id);
                e.Property(x => x.BlockerId).HasMaxLength(64).IsRequired();
                e.Property(x => x.BlockedId).HasMaxLength(64).IsRequired();
                e.HasIndex(x => new { x.BlockerId, x.BlockedId }).IsUnique();
                e.HasIndex(x => x.BlockedId);
            });

            modelBuilder.Entity<ReportEntity>(e =>
            {
                e.ToTable("Reports");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).HasMaxLength(64);
                e.Property(x => x.ReporterId).HasMaxLength(64).IsRequired();
                e.Property(x => x.TargetId).HasMaxLength(64).IsRequired();
                e.Property(x => x.TargetPlayerId).HasMaxLength(64);
                e.Property(x => x.Note).HasMaxLength(500);
                e.Property(x => x.ContentSnapshot).HasMaxLength(2000);
                e.Property(x => x.ReviewerNote).HasMaxLength(500);
                e.HasIndex(x => new { x.ReporterId, x.TargetType, x.TargetId }).IsUnique();
                e.HasIndex(x => new { x.Status, x.CreatedAtUtc });
                e.HasIndex(x => x.TargetId);
            });

            modelBuilder.Entity<SeasonEntity>(e =>
            {
                e.ToTable("Seasons");
                e.HasKey(x => x.Id);
                e.Property(x => x.Id).HasMaxLength(32);
                e.Property(x => x.Name).HasMaxLength(64).IsRequired();
                e.HasIndex(x => x.IsActive).IsUnique().HasFilter("\"IsActive\" = 1");
            });

            modelBuilder.Entity<PlayerSeasonStatEntity>(e =>
            {
                e.ToTable("PlayerSeasonStats");
                e.HasKey(x => x.Id);
                e.Property(x => x.SeasonId).HasMaxLength(32).IsRequired();
                e.Property(x => x.PlayerId).HasMaxLength(64).IsRequired();
                e.HasIndex(x => new { x.SeasonId, x.PlayerId }).IsUnique();
                e.HasIndex(x => new { x.SeasonId, x.Rating });
            });

            modelBuilder.Entity<LeaderboardSnapshotEntity>(e =>
            {
                e.ToTable("LeaderboardSnapshots");
                e.HasKey(x => x.Id);
                e.Property(x => x.SeasonId).HasMaxLength(32);
                e.Property(x => x.PlayerId).HasMaxLength(64).IsRequired();
                e.Property(x => x.DisplayName).HasMaxLength(32).IsRequired();
                e.HasIndex(x => new { x.Scope, x.SeasonId, x.Rank });
                e.HasIndex(x => x.GeneratedAtUtc);
            });

            ApplyUtcTimestampConvention(modelBuilder);
        }

        /// <summary>
        /// Stores every <see cref="DateTimeOffset"/> as UTC Unix milliseconds.
        /// </summary>
        /// <remarks>
        /// SQLite has no native date type and EF Core cannot translate a range comparison on
        /// a <see cref="DateTimeOffset"/> column, so retention and rate-limit windows would
        /// have to be evaluated in memory. Storing an integer makes <c>&gt;=</c> and
        /// <c>&lt;</c> translate to plain SQL and keeps the values chronologically ordered.
        /// Every timestamp in this schema is written as UTC, so no offset is lost.
        /// </remarks>
        private static void ApplyUtcTimestampConvention(ModelBuilder modelBuilder)
        {
            var converter = new ValueConverter<DateTimeOffset, long>(
                value => value.ToUnixTimeMilliseconds(),
                value => DateTimeOffset.FromUnixTimeMilliseconds(value));

            var nullableConverter = new ValueConverter<DateTimeOffset?, long?>(
                value => value.HasValue ? value.Value.ToUnixTimeMilliseconds() : null,
                value => value.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds(value.Value) : null);

            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(DateTimeOffset))
                    {
                        property.SetValueConverter(converter);
                    }
                    else if (property.ClrType == typeof(DateTimeOffset?))
                    {
                        property.SetValueConverter(nullableConverter);
                    }
                }
            }
        }
    }
}
