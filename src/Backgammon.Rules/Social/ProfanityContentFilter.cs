using System;
using System.Collections.Generic;
using System.Text;

namespace Backgammon.Rules.Social
{
    /// <summary>
    /// Production content filter: structural validation plus profanity matching over a
    /// folded, evasion-resistant form of the text.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Matching runs on <see cref="TextNormalizer"/> output, which lower-cases, folds Turkish
    /// and Latin diacritics, maps leetspeak digits and symbols, drops separators and collapses
    /// repeated characters. That single step defeats the common evasions
    /// (<c>o.r.o.s.p.u</c>, <c>0r0spu</c>, <c>orooospu</c>, <c>OROSPU</c>) without any
    /// per-evasion rules.
    /// </para>
    /// <para>
    /// The filter is stateless and thread-safe. It never throws for user input: malformed
    /// input is reported through the verdict.
    /// </para>
    /// <para>
    /// Severity policy: ordinary profanity is masked so the message still arrives (a false
    /// positive is then harmless), while slurs and threats are rejected and count towards the
    /// mute escalation.
    /// </para>
    /// </remarks>
    public sealed class ProfanityContentFilter : IContentFilter
    {
        /// <summary>Longest message the filter accepts, in characters.</summary>
        public const int MaxLength = 500;

        /// <summary>Shortest message the filter accepts, in characters.</summary>
        public const int MinLength = 1;

        /// <summary>Mask character used to replace filtered words.</summary>
        public const char MaskCharacter = '*';

        /// <summary>Upper bound on distinct matches per message, to bound worst-case work.</summary>
        private const int MaxMatches = 64;

        private readonly ProfanityTerm[] _terms;
        private readonly HashSet<string> _whitelist;

        /// <summary>Creates a filter over the built-in term list.</summary>
        public ProfanityContentFilter()
            : this(ProfanityTermList.Default, null, null)
        {
        }

        /// <summary>
        /// Creates a filter over <paramref name="terms"/> plus optional operator additions and
        /// a whitelist of words that must never be masked.
        /// </summary>
        /// <param name="terms">Base term list. Must not be null.</param>
        /// <param name="additionalTerms">
        /// Extra terms supplied by configuration. Each is treated as
        /// <see cref="TermMatchMode.Prefix"/> with <see cref="ContentFilterVerdict.Mask"/>.
        /// Blank entries are ignored.
        /// </param>
        /// <param name="whitelist">
        /// Words that are never masked even when they contain a term. Compared in folded form.
        /// </param>
        public ProfanityContentFilter(
            IEnumerable<ProfanityTerm> terms,
            IEnumerable<string>? additionalTerms = null,
            IEnumerable<string>? whitelist = null)
        {
            if (terms is null)
            {
                throw new ArgumentNullException(nameof(terms));
            }

            var all = new List<ProfanityTerm>(terms);
            if (additionalTerms is not null)
            {
                foreach (var raw in additionalTerms)
                {
                    if (string.IsNullOrWhiteSpace(raw))
                    {
                        continue;
                    }

                    var folded = TextNormalizer.NormalizeWord(raw);
                    if (folded.Length < 2)
                    {
                        continue;
                    }

                    all.Add(new ProfanityTerm(folded, TermMatchMode.Prefix, ContentFilterVerdict.Mask));
                }
            }

            // Longest first so a longer term wins the overlap and the mask covers all of it.
            all.Sort((a, b) => b.Text.Length.CompareTo(a.Text.Length));
            _terms = all.ToArray();

            _whitelist = new HashSet<string>(StringComparer.Ordinal);
            if (whitelist is not null)
            {
                foreach (var raw in whitelist)
                {
                    var folded = TextNormalizer.NormalizeWord(raw);
                    if (folded.Length > 0)
                    {
                        _whitelist.Add(folded);
                    }
                }
            }
        }

        /// <inheritdoc />
        public string Name => "profanity-mask";

        /// <summary>Number of terms the filter matches against, including configured additions.</summary>
        public int TermCount => _terms.Length;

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

            var normalized = TextNormalizer.Normalize(trimmed);
            if (normalized.IsEmpty)
            {
                // Nothing but separators or emoji: no profanity is possible.
                return ContentFilterResult.Allow(trimmed);
            }

            var matches = FindMatches(trimmed, normalized);
            if (matches.Count == 0)
            {
                return ContentFilterResult.Allow(trimmed);
            }

            var rejected = false;
            foreach (var match in matches)
            {
                if (match.Severity == ContentFilterVerdict.Reject)
                {
                    rejected = true;
                    break;
                }
            }

            if (rejected)
            {
                return ContentFilterResult.Reject("slur-or-threat");
            }

            return ContentFilterResult.Mask(MaskSpans(trimmed, matches), "profanity");
        }

        private List<Match> FindMatches(string original, NormalizedText normalized)
        {
            var matches = new List<Match>();
            var haystack = normalized.Value;

            foreach (var term in _terms)
            {
                var needle = term.Text;
                var from = 0;

                while (from <= haystack.Length - needle.Length)
                {
                    var at = haystack.IndexOf(needle, from, StringComparison.Ordinal);
                    if (at < 0)
                    {
                        break;
                    }

                    from = at + 1;

                    if (!SatisfiesBoundary(original, normalized, at, needle.Length, term.Mode))
                    {
                        continue;
                    }

                    var start = normalized.OriginalStart[at];
                    var end = normalized.OriginalEnd[at + needle.Length - 1];

                    if (IsWhitelisted(original, start, end))
                    {
                        continue;
                    }

                    matches.Add(new Match(start, end, term.Severity));
                    if (matches.Count >= MaxMatches)
                    {
                        return matches;
                    }
                }
            }

            return matches;
        }

        private static bool SatisfiesBoundary(
            string original,
            NormalizedText normalized,
            int at,
            int length,
            TermMatchMode mode)
        {
            if (mode == TermMatchMode.Anywhere)
            {
                return true;
            }

            var start = normalized.OriginalStart[at];
            if (start > 0 && TextNormalizer.IsWordCharacter(original[start - 1]))
            {
                return false;
            }

            if (mode == TermMatchMode.Prefix)
            {
                return true;
            }

            var end = normalized.OriginalEnd[at + length - 1];
            return end >= original.Length || !TextNormalizer.IsWordCharacter(original[end]);
        }

        private bool IsWhitelisted(string original, int start, int end)
        {
            if (_whitelist.Count == 0)
            {
                return false;
            }

            var wordStart = start;
            while (wordStart > 0 && TextNormalizer.IsWordCharacter(original[wordStart - 1]))
            {
                wordStart--;
            }

            var wordEnd = end;
            while (wordEnd < original.Length && TextNormalizer.IsWordCharacter(original[wordEnd]))
            {
                wordEnd++;
            }

            if (wordEnd <= wordStart)
            {
                return false;
            }

            var word = TextNormalizer.NormalizeWord(original.Substring(wordStart, wordEnd - wordStart));
            return word.Length > 0 && _whitelist.Contains(word);
        }

        private static string MaskSpans(string original, List<Match> matches)
        {
            var builder = new StringBuilder(original);
            foreach (var match in matches)
            {
                for (var i = match.Start; i < match.End && i < builder.Length; i++)
                {
                    if (!char.IsWhiteSpace(builder[i]))
                    {
                        builder[i] = MaskCharacter;
                    }
                }
            }

            return builder.ToString();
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

        private readonly struct Match
        {
            public Match(int start, int end, ContentFilterVerdict severity)
            {
                Start = start;
                End = end;
                Severity = severity;
            }

            /// <summary>Inclusive start index in the original text.</summary>
            public int Start { get; }

            /// <summary>Exclusive end index in the original text.</summary>
            public int End { get; }

            public ContentFilterVerdict Severity { get; }
        }
    }
}
