using System;
using System.Collections.Generic;

namespace Backgammon.Rules.Social
{
    /// <summary>How a term is matched against the folded text.</summary>
    public enum TermMatchMode : byte
    {
        /// <summary>
        /// The term must be a whole word. Used for short or ambiguous terms where a prefix
        /// match would hit legitimate words (<c>sik</c> must not match <c>sikke</c>).
        /// </summary>
        Exact = 0,

        /// <summary>
        /// The term must start a word but may be followed by anything. This is what makes
        /// Turkish agglutination work: <c>orospu</c> also catches <c>orospuluk</c>.
        /// </summary>
        Prefix = 1,

        /// <summary>
        /// The term may appear anywhere, with no word-boundary requirement. Only safe for
        /// long, unambiguous terms; it also catches <c>buorospu</c> written without a space.
        /// </summary>
        Anywhere = 2,
    }

    /// <summary>One entry in a profanity term list.</summary>
    public sealed class ProfanityTerm
    {
        /// <summary>Creates a term. <paramref name="text"/> is folded on construction.</summary>
        public ProfanityTerm(string text, TermMatchMode mode, ContentFilterVerdict severity)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new ArgumentException("A term must not be empty.", nameof(text));
            }

            if (severity == ContentFilterVerdict.Allow)
            {
                throw new ArgumentException("A term must mask or reject.", nameof(severity));
            }

            var folded = TextNormalizer.NormalizeWord(text);
            if (folded.Length == 0)
            {
                throw new ArgumentException("A term must contain at least one letter or digit.", nameof(text));
            }

            Text = folded;
            Mode = mode;
            Severity = severity;
        }

        /// <summary>The folded form that is actually matched.</summary>
        public string Text { get; }

        /// <summary>Boundary rule applied to a candidate match.</summary>
        public TermMatchMode Mode { get; }

        /// <summary>What happens on a match: <see cref="ContentFilterVerdict.Mask"/> or <see cref="ContentFilterVerdict.Reject"/>.</summary>
        public ContentFilterVerdict Severity { get; }

        /// <inheritdoc />
        public override string ToString() => Text + " (" + Mode + ", " + Severity + ")";
    }

    /// <summary>
    /// The term list shipped with <c>Backgammon.Rules</c>. It is deliberately part of the
    /// shared library so the Unity client masks exactly what the server masks.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This is a <b>starting point</b>, not a complete list. Operations must extend it through
    /// <c>Chat:Filter:AdditionalTerms</c> (see <c>docs/RUNBOOK.md</c> §12.7) and review it
    /// before every store submission.
    /// </para>
    /// <para>
    /// Severity policy: ordinary profanity is <b>masked</b> (the message still goes through,
    /// which keeps false positives harmless), while slurs and dehumanising terms are
    /// <b>rejected</b> outright and count towards the mute escalation.
    /// </para>
    /// </remarks>
    public static class ProfanityTermList
    {
        private static readonly ProfanityTerm[] Terms =
        {
            // ---- Turkish: ordinary profanity (masked) -------------------------
            new ProfanityTerm("amk", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("amq", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("aq", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("orospu", TermMatchMode.Anywhere, ContentFilterVerdict.Mask),
            new ProfanityTerm("oruspu", TermMatchMode.Anywhere, ContentFilterVerdict.Mask),
            new ProfanityTerm("siktir", TermMatchMode.Anywhere, ContentFilterVerdict.Mask),
            new ProfanityTerm("sikti", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("sikerim", TermMatchMode.Anywhere, ContentFilterVerdict.Mask),
            new ProfanityTerm("sikeyim", TermMatchMode.Anywhere, ContentFilterVerdict.Mask),
            new ProfanityTerm("sikik", TermMatchMode.Anywhere, ContentFilterVerdict.Mask),
            new ProfanityTerm("sikis", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("sik", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("yavsak", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("salak", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("aptal", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("gerizekali", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("gerzek", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("ahmak", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("beyinsiz", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("serefsiz", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("seref yoksunu", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("namussuz", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("haysiyetsiz", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("got", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("gotveren", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("gotlek", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("gotunu", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("amina", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("amcik", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("tasak", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("yarrak", TermMatchMode.Anywhere, ContentFilterVerdict.Mask),
            new ProfanityTerm("dalyarak", TermMatchMode.Anywhere, ContentFilterVerdict.Mask),
            new ProfanityTerm("pezevenk", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("kahpe", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("kaltak", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("surtuk", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("fahise", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("ibne", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("pic", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("sokayim", TermMatchMode.Anywhere, ContentFilterVerdict.Mask),
            new ProfanityTerm("sokim", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("cehennem ol", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("defol", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("kes lan", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("sus lan", TermMatchMode.Exact, ContentFilterVerdict.Mask),

            // ---- Turkish: slurs and threats (rejected) ------------------------
            new ProfanityTerm("anani", TermMatchMode.Prefix, ContentFilterVerdict.Reject),
            new ProfanityTerm("ananin", TermMatchMode.Prefix, ContentFilterVerdict.Reject),
            new ProfanityTerm("bacini", TermMatchMode.Prefix, ContentFilterVerdict.Reject),
            new ProfanityTerm("kardesini", TermMatchMode.Prefix, ContentFilterVerdict.Reject),
            new ProfanityTerm("oldururum", TermMatchMode.Prefix, ContentFilterVerdict.Reject),
            new ProfanityTerm("gebertir", TermMatchMode.Prefix, ContentFilterVerdict.Reject),
            new ProfanityTerm("vururum", TermMatchMode.Prefix, ContentFilterVerdict.Reject),
            new ProfanityTerm("intihar et", TermMatchMode.Exact, ContentFilterVerdict.Reject),
            new ProfanityTerm("kendini as", TermMatchMode.Exact, ContentFilterVerdict.Reject),

            // ---- English: ordinary profanity (masked) -------------------------
            new ProfanityTerm("fuck", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("fuk", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("shit", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("bitch", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("bastard", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("asshole", TermMatchMode.Anywhere, ContentFilterVerdict.Mask),
            new ProfanityTerm("dick", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("cunt", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("whore", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("slut", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("prick", TermMatchMode.Exact, ContentFilterVerdict.Mask),
            new ProfanityTerm("wanker", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("twat", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("retard", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("moron", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("idiot", TermMatchMode.Prefix, ContentFilterVerdict.Mask),
            new ProfanityTerm("stupid", TermMatchMode.Prefix, ContentFilterVerdict.Mask),

            // ---- English: slurs and threats (rejected) ------------------------
            new ProfanityTerm("nigger", TermMatchMode.Anywhere, ContentFilterVerdict.Reject),
            new ProfanityTerm("nigga", TermMatchMode.Anywhere, ContentFilterVerdict.Reject),
            new ProfanityTerm("faggot", TermMatchMode.Anywhere, ContentFilterVerdict.Reject),
            new ProfanityTerm("kys", TermMatchMode.Exact, ContentFilterVerdict.Reject),
            new ProfanityTerm("kill yourself", TermMatchMode.Exact, ContentFilterVerdict.Reject),
            new ProfanityTerm("go die", TermMatchMode.Exact, ContentFilterVerdict.Reject),
        };

        /// <summary>The default term list. Immutable; safe to share across threads.</summary>
        public static IReadOnlyList<ProfanityTerm> Default => Terms;
    }
}
