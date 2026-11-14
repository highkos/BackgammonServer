using System;
using System.Collections.Generic;
using MessagePack;

namespace Backgammon.Contracts.Dto
{
    /// <summary>
    /// A predefined quick-chat message. Free text is deliberately not supported in
    /// Stage 1: the client sends only an identifier from <see cref="QuickChatCatalog"/>.
    /// </summary>
    [MessagePackObject]
    public sealed class QuickChatMessageDto
    {
        [Key(0)]
        public string MatchId { get; set; } = string.Empty;

        [Key(1)]
        public string QuickChatId { get; set; } = string.Empty;

        [Key(2)]
        public string SenderPlayerId { get; set; } = string.Empty;

        [Key(3)]
        public long ServerTimeUnixMs { get; set; }
    }

    /// <summary>
    /// The closed set of quick-chat identifiers. Adding an entry is a protocol change
    /// (bump <c>ProtocolVersion</c>); removing one is not allowed.
    /// </summary>
    public static class QuickChatCatalog
    {
        public const string Hello = "hello";
        public const string GoodLuck = "good_luck";
        public const string NiceMove = "nice_move";
        public const string Oops = "oops";
        public const string Thinking = "thinking";
        public const string HurryUp = "hurry_up";
        public const string WellPlayed = "well_played";
        public const string Rematch = "rematch";
        public const string EmojiSmile = "emoji_smile";
        public const string EmojiCry = "emoji_cry";
        public const string EmojiAngry = "emoji_angry";
        public const string EmojiThumbsUp = "emoji_thumbs_up";

        private static readonly HashSet<string> Known = new HashSet<string>(StringComparer.Ordinal)
        {
            Hello,
            GoodLuck,
            NiceMove,
            Oops,
            Thinking,
            HurryUp,
            WellPlayed,
            Rematch,
            EmojiSmile,
            EmojiCry,
            EmojiAngry,
            EmojiThumbsUp,
        };

        public static bool IsKnown(string? id)
        {
            return id != null && Known.Contains(id);
        }

        public static IReadOnlyCollection<string> All => Known;
    }
}
