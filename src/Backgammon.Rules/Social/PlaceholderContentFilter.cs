using System;
using System.Collections.Generic;
using System.Text;

namespace Backgammon.Rules.Social
{
    /// <summary>
    /// PLACEHOLDER content filter. It is not a real profanity filter: it only enforces the
    /// structural rules (length, control characters, repeated-character spam) and masks a
    /// tiny hard-coded word list so the pipeline can be exercised end to end.
    /// </summary>
    /// <remarks>
    /// The production filter (a real word list, Turkish stemming, evasion handling) is
    /// plugged in later through <see cref="IContentFilter"/>; nothing else changes.
    /// </remarks>
    public sealed class PlaceholderContentFilter : IContentFilter
    {
        /// <summary>Longest message the filter accepts, in characters.</summary>
        public const int MaxLength = 500;

        /// <summary>Shortest message the filter accepts, in characters.</summary>
        public const int MinLength = 1;

        /// <summary>Mask character used to replace filtered words.</summary>
        public const char MaskCharacter = '*';

        private static readonly string[] BlockedWords =
        {
            "amk",
            "aq",
            "orospu",
            "siktir",
            "yavsak",
            "fuck",
            "shit",
            "bitch",
        };

        private static readonly HashSet<string> BlockedSet =
            new HashSet<string>(BlockedWords, StringComparer.OrdinalIgnoreCase);

        /// <inheritdoc />
        public string Name => "placeholder-mask";

        /// <inheritdoc />
        public ContentFilterResult Inspect(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return ContentFilterResult.Reject("empty");
            }

            var trimmed = text!.Trim();
            if (trimmed.Length < MinLength)
            {
                return ContentFilterResult.Reject("too-short");
            }

            if (trimmed.Length > MaxLength)
            {
                return ContentFilterResult.Reject("too-long");
            }

            if (ContainsControlCharacter(trimmed))
            {
                return ContentFilterResult.Reject("control-character");
            }

            if (IsRepeatedCharacterSpam(trimmed))
            {
                return ContentFilterResult.Reject("repeated-characters");
            }

            var masked = MaskBlockedWords(trimmed);
            return string.Equals(masked, trimmed, StringComparison.Ordinal)
                ? ContentFilterResult.Allow(trimmed)
                : ContentFilterResult.Mask(masked, "blocked-word");
        }

        private static bool ContainsControlCharacter(string text)
        {
            foreach (var c in text)
            {
                if (char.IsControl(c) && c != '\n' && c != '\t')
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsRepeatedCharacterSpam(string text)
        {
            if (text.Length < 12)
            {
                return false;
            }

            var run = 1;
            for (var i = 1; i < text.Length; i++)
            {
                if (text[i] == text[i - 1])
                {
                    run++;
                    if (run >= 12)
                    {
                        return true;
                    }
                }
                else
                {
                    run = 1;
                }
            }

            return false;
        }

        private static string MaskBlockedWords(string text)
        {
            var builder = new StringBuilder(text.Length);
            var index = 0;

            while (index < text.Length)
            {
                var end = index;
                while (end < text.Length && IsWordCharacter(text[end]))
                {
                    end++;
                }

                if (end == index)
                {
                    builder.Append(text[index]);
                    index++;
                    continue;
                }

                var word = text.Substring(index, end - index);
                if (BlockedSet.Contains(word))
                {
                    builder.Append(MaskCharacter, word.Length);
                }
                else
                {
                    builder.Append(word);
                }

                index = end;
            }

            return builder.ToString();
        }

        private static bool IsWordCharacter(char c) =>
            char.IsLetterOrDigit(c) || c == '\'' || c == '-';
    }
}
