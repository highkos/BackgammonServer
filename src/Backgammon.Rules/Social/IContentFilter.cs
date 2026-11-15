using System.Collections.Generic;

namespace Backgammon.Rules.Social
{
    /// <summary>
    /// Content moderation contract for free-text chat. Lives in <c>Backgammon.Rules</c>
    /// because it is pure, deterministic, dependency-free logic that the Unity client can
    /// also run for optimistic local masking (ADR-028).
    /// </summary>
    /// <remarks>
    /// Implementations must be stateless and thread-safe: the server calls them from many
    /// channel actors concurrently.
    /// </remarks>
    public interface IContentFilter
    {
        /// <summary>Stable identifier, e.g. <c>placeholder-mask</c>.</summary>
        string Name { get; }

        /// <summary>
        /// Inspects <paramref name="text"/> and returns a verdict. Never throws for
        /// user-supplied input; malformed input is reported through the verdict.
        /// </summary>
        ContentFilterResult Inspect(string? text);
    }

    /// <summary>Outcome of a content inspection.</summary>
    public readonly struct ContentFilterResult
    {
        private ContentFilterResult(ContentFilterVerdict verdict, string text, string? reason)
        {
            Verdict = verdict;
            Text = text;
            Reason = reason;
        }

        public ContentFilterVerdict Verdict { get; }

        /// <summary>The text to deliver. Equals the input when nothing was masked.</summary>
        public string Text { get; }

        /// <summary>Machine-readable reason, for logs only. Never sent to the sender verbatim.</summary>
        public string? Reason { get; }

        public static ContentFilterResult Allow(string text) =>
            new ContentFilterResult(ContentFilterVerdict.Allow, text, null);

        public static ContentFilterResult Mask(string maskedText, string reason) =>
            new ContentFilterResult(ContentFilterVerdict.Mask, maskedText, reason);

        public static ContentFilterResult Reject(string reason) =>
            new ContentFilterResult(ContentFilterVerdict.Reject, string.Empty, reason);
    }

    /// <summary>What the filter decided.</summary>
    public enum ContentFilterVerdict : byte
    {
        /// <summary>Deliver as-is.</summary>
        Allow = 0,

        /// <summary>Deliver <see cref="ContentFilterResult.Text"/> instead of the input.</summary>
        Mask = 1,

        /// <summary>Refuse the message entirely.</summary>
        Reject = 2,
    }

    /// <summary>
    /// League tier derived from rating. Pure function so the server and the client always
    /// agree on the badge a player sees.
    /// </summary>
    public static class LeagueTier
    {
        private static readonly int[] Boundaries = { 0, 1100, 1300, 1500, 1700, 1900 };

        /// <summary>Number of tiers, including the lowest.</summary>
        public const byte Count = 6;

        /// <summary>Rating boundaries, ascending. Tier <c>n</c> starts at <c>Thresholds[n]</c>.</summary>
        public static IReadOnlyList<int> Thresholds => Boundaries;

        /// <summary>Maps a rating to a zero-based tier index.</summary>
        public static byte FromRating(int rating)
        {
            byte tier = 0;
            for (var i = 1; i < Boundaries.Length; i++)
            {
                if (rating >= Boundaries[i])
                {
                    tier = (byte)i;
                }
            }

            return tier;
        }

        /// <summary>Human-readable tier name, used by the client and by admin reports.</summary>
        public static string NameOf(byte tier) => tier switch
        {
            0 => "Bronze",
            1 => "Silver",
            2 => "Gold",
            3 => "Platinum",
            4 => "Diamond",
            _ => "Master",
        };
    }
}
