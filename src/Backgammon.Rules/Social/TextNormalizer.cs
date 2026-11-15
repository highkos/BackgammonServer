using System;
using System.Collections.Generic;

namespace Backgammon.Rules.Social
{
    /// <summary>
    /// A string reduced to the form the content filter matches against, together with a map
    /// back to the original character ranges so a match can be masked in the original text.
    /// </summary>
    /// <remarks>
    /// <see cref="Value"/> contains only folded letters and digits. Separators (spaces,
    /// punctuation, emoji) are dropped and runs of the same folded character are collapsed,
    /// which is what makes <c>o.r.o.s.p.u</c> and <c>orooospu</c> match <c>orospu</c>.
    /// </remarks>
    public sealed class NormalizedText
    {
        /// <summary>An empty result, used for null or blank input.</summary>
        public static readonly NormalizedText Empty =
            new NormalizedText(string.Empty, Array.Empty<int>(), Array.Empty<int>());

        internal NormalizedText(string value, int[] originalStart, int[] originalEnd)
        {
            Value = value;
            OriginalStart = originalStart;
            OriginalEnd = originalEnd;
        }

        /// <summary>Folded, separator-free, repeat-collapsed text.</summary>
        public string Value { get; }

        /// <summary>For each character of <see cref="Value"/>, the first original index it came from.</summary>
        public int[] OriginalStart { get; }

        /// <summary>For each character of <see cref="Value"/>, the exclusive end of the original run.</summary>
        public int[] OriginalEnd { get; }

        /// <summary>Number of folded characters.</summary>
        public int Length => Value.Length;

        /// <summary>True when nothing survived folding.</summary>
        public bool IsEmpty => Value.Length == 0;
    }

    /// <summary>
    /// Folds user text into a canonical form for profanity matching. Pure, allocation-light
    /// and deterministic, so the Unity client produces exactly the same result as the server.
    /// </summary>
    /// <remarks>
    /// Folding is applied per original character, which keeps the index map exact even when a
    /// character expands (for example <c>ß</c> or a compatibility ligature).
    /// </remarks>
    public static class TextNormalizer
    {
        /// <summary>
        /// Substitutions applied before case folding. Digits and symbols are the usual
        /// leetspeak evasions in Turkish and English chat.
        /// </summary>
        private static readonly Dictionary<char, char> LeetMap = new Dictionary<char, char>
        {
            ['0'] = 'o',
            ['1'] = 'i',
            ['3'] = 'e',
            ['4'] = 'a',
            ['5'] = 's',
            ['6'] = 'g',
            ['7'] = 't',
            ['8'] = 'b',
            ['9'] = 'g',
            ['@'] = 'a',
            ['$'] = 's',
            ['!'] = 'i',
            ['|'] = 'i',
            ['+'] = 't',
            ['\u20AC'] = 'e', // euro sign
            ['\u00A3'] = 'l', // pound sign
            ['\u00A5'] = 'y', // yen sign
        };

        /// <summary>
        /// Diacritic folding for Turkish and Western European letters. Keys are already
        /// lower-cased; <see cref="char.ToLowerInvariant(char)"/> runs first.
        /// </summary>
        private static readonly Dictionary<char, char> FoldMap = new Dictionary<char, char>
        {
            // Turkish
            ['\u0131'] = 'i', // dotless i
            ['\u0130'] = 'i', // capital dotted I: ToLowerInvariant cannot fold it to one char
            ['\u015F'] = 's', // s-cedilla
            ['\u011F'] = 'g', // g-breve
            ['\u00FC'] = 'u',
            ['\u00F6'] = 'o',
            ['\u00E7'] = 'c',
            ['\u00E2'] = 'a',
            ['\u00EE'] = 'i',
            ['\u00FB'] = 'u',

            // Latin-1 supplement and Latin Extended-A
            ['\u00E0'] = 'a',
            ['\u00E1'] = 'a',
            ['\u00E3'] = 'a',
            ['\u00E4'] = 'a',
            ['\u00E5'] = 'a',
            ['\u00E6'] = 'a',
            ['\u00E8'] = 'e',
            ['\u00E9'] = 'e',
            ['\u00EA'] = 'e',
            ['\u00EB'] = 'e',
            ['\u00EC'] = 'i',
            ['\u00ED'] = 'i',
            ['\u00EF'] = 'i',
            ['\u00F0'] = 'd',
            ['\u00F1'] = 'n',
            ['\u00F2'] = 'o',
            ['\u00F3'] = 'o',
            ['\u00F4'] = 'o',
            ['\u00F5'] = 'o',
            ['\u00F8'] = 'o',
            ['\u00F9'] = 'u',
            ['\u00FA'] = 'u',
            ['\u00FD'] = 'y',
            ['\u00FE'] = 't',
            ['\u00FF'] = 'y',
            ['\u00DF'] = 's', // sharp s
            ['\u0101'] = 'a',
            ['\u0107'] = 'c',
            ['\u010D'] = 'c',
            ['\u0111'] = 'd',
            ['\u0113'] = 'e',
            ['\u0119'] = 'e',
            ['\u011B'] = 'e',
            ['\u0123'] = 'g',
            ['\u012B'] = 'i',
            ['\u013E'] = 'l',
            ['\u0142'] = 'l',
            ['\u0144'] = 'n',
            ['\u0148'] = 'n',
            ['\u0151'] = 'o',
            ['\u0153'] = 'o',
            ['\u0159'] = 'r',
            ['\u015B'] = 's',
            ['\u0161'] = 's',
            ['\u0163'] = 't',
            ['\u0165'] = 't',
            ['\u016B'] = 'u',
            ['\u016F'] = 'u',
            ['\u0171'] = 'u',
            ['\u017A'] = 'z',
            ['\u017C'] = 'z',
            ['\u017E'] = 'z',
        };

        /// <summary>
        /// Folds <paramref name="text"/> into a matchable form. Never throws; null and blank
        /// input produce <see cref="NormalizedText.Empty"/>.
        /// </summary>
        public static NormalizedText Normalize(string? text)
        {
            if (string.IsNullOrEmpty(text))
            {
                return NormalizedText.Empty;
            }

            var chars = new List<char>(text!.Length);
            var starts = new List<int>(text.Length);
            var ends = new List<int>(text.Length);

            for (var i = 0; i < text.Length; i++)
            {
                if (!TryFold(text[i], out var folded))
                {
                    continue;
                }

                if (chars.Count > 0 && chars[chars.Count - 1] == folded)
                {
                    // Collapse the run but keep the original span, so masking covers all of it.
                    ends[ends.Count - 1] = i + 1;
                    continue;
                }

                chars.Add(folded);
                starts.Add(i);
                ends.Add(i + 1);
            }

            if (chars.Count == 0)
            {
                return NormalizedText.Empty;
            }

            return new NormalizedText(new string(chars.ToArray()), starts.ToArray(), ends.ToArray());
        }

        /// <summary>
        /// Folds a single word (no separators expected) into its canonical form. Used for
        /// whitelist comparisons.
        /// </summary>
        public static string NormalizeWord(string? word) => Normalize(word).Value;

        /// <summary>
        /// True when <paramref name="c"/> is a letter or digit in the original text, i.e. a
        /// character that can be part of a word. Used for word-boundary checks.
        /// </summary>
        public static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c);

        private static bool TryFold(char c, out char folded)
        {
            if (LeetMap.TryGetValue(c, out folded))
            {
                return true;
            }

            var lower = char.ToLowerInvariant(c);
            if (FoldMap.TryGetValue(lower, out folded))
            {
                return true;
            }

            if (char.IsLetterOrDigit(lower))
            {
                folded = lower;
                return true;
            }

            folded = '\0';
            return false;
        }
    }
}
