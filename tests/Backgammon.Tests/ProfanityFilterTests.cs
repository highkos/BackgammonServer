using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Backgammon.Rules.Social;
using Xunit;

namespace Backgammon.Tests;

public sealed class TextNormalizerTests
{
    [Theory]
    [InlineData("OROSPU", "orospu")]
    [InlineData("OrOspU", "orospu")]
    [InlineData("o.r.o.s.p.u", "orospu")]
    [InlineData("o r o s p u", "orospu")]
    [InlineData("0r0spu", "orospu")]
    [InlineData("orooospu", "orospu")]
    [InlineData("or0\u00F6spu", "orospu")]
    [InlineData("\u015Ferefsiz", "serefsiz")]
    [InlineData("\u015EEREFS\u0130Z", "serefsiz")]
    [InlineData("\u0130STANBUL", "istanbul")]
    [InlineData("g\u00F6t", "got")]
    [InlineData("pi\u00E7", "pic")]
    [InlineData("$1kt1r", "siktir")]
    public void Normalize_FoldsEvasions(string input, string expected)
    {
        Assert.Equal(expected, TextNormalizer.Normalize(input).Value);
    }

    [Fact]
    public void Normalize_KeepsIndexMapAlignedWithOriginal()
    {
        const string input = "o.r.o.s.p.u";
        var normalized = TextNormalizer.Normalize(input);

        Assert.Equal("orospu", normalized.Value);
        Assert.Equal(normalized.Length, normalized.OriginalStart.Length);
        Assert.Equal(normalized.Length, normalized.OriginalEnd.Length);

        // Every folded character must map back to a real character of the input.
        for (var i = 0; i < normalized.Length; i++)
        {
            Assert.InRange(normalized.OriginalStart[i], 0, input.Length - 1);
            Assert.True(normalized.OriginalEnd[i] > normalized.OriginalStart[i]);
        }

        Assert.Equal(0, normalized.OriginalStart[0]);
        Assert.Equal(input.Length, normalized.OriginalEnd[normalized.Length - 1]);
    }

    [Fact]
    public void Normalize_CollapsedRunCoversWholeOriginalSpan()
    {
        const string input = "orooospu";
        var normalized = TextNormalizer.Normalize(input);

        Assert.Equal("orospu", normalized.Value);
        // The three 'o's collapse into one entry whose span covers all of them.
        Assert.Equal(2, normalized.OriginalStart[2]);
        Assert.Equal(5, normalized.OriginalEnd[2]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    [InlineData("\uD83C\uDFB2\uD83C\uDFB2")]
    public void Normalize_ReturnsEmptyForNonWordInput(string? input)
    {
        Assert.True(TextNormalizer.Normalize(input).IsEmpty);
    }
}

public sealed class ProfanityContentFilterTests
{
    private readonly ProfanityContentFilter _filter = new();

    [Theory]
    [InlineData("zar 6-5 geldi")]
    [InlineData("iyi oyun, tebrikler")]
    [InlineData("sikke gibi dizdim taslari")]
    [InlineData("piknik yaparken oynayalim")]
    [InlineData("gotik bir tahta tasarimi")]
    [InlineData("amsterdam da oynanir mi")]
    [InlineData("siklon geliyor")]
    [InlineData("bu hamle cok iyiydi")]
    public void AllowsOrdinaryText(string text)
    {
        var result = _filter.Inspect(text);

        Assert.Equal(ContentFilterVerdict.Allow, result.Verdict);
        Assert.Equal(text, result.Text);
    }

    [Theory]
    [InlineData("bu ne bicim shit bir hamle")]
    [InlineData("orospu gibi oynuyorsun")]
    [InlineData("siktir git buradan")]
    [InlineData("yavsak herif")]
    [InlineData("salak misin sen")]
    public void MasksTurkishAndEnglishProfanity(string text)
    {
        var result = _filter.Inspect(text);

        Assert.Equal(ContentFilterVerdict.Mask, result.Verdict);
        Assert.Contains(ProfanityContentFilter.MaskCharacter, result.Text);
        Assert.Equal(text.Length, result.Text.Length);
    }

    [Theory]
    [InlineData("o.r.o.s.p.u")]
    [InlineData("0r0spu")]
    [InlineData("orooospu")]
    [InlineData("OROSPU")]
    [InlineData("o r o s p u")]
    [InlineData("$1kt1r")]
    public void MasksEvasionAttempts(string text)
    {
        var result = _filter.Inspect(text);

        Assert.Equal(ContentFilterVerdict.Mask, result.Verdict);
        Assert.DoesNotContain("orospu", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("siktir", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void MasksTurkishAgglutination()
    {
        var result = _filter.Inspect("orospuluk yapma");

        Assert.Equal(ContentFilterVerdict.Mask, result.Verdict);
        Assert.StartsWith("******", result.Text, StringComparison.Ordinal);
        Assert.EndsWith("luk yapma", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void MaskPreservesWhitespaceAndLength()
    {
        const string text = "sen tam bir orospu cocugusun";
        var result = _filter.Inspect(text);

        Assert.Equal(ContentFilterVerdict.Mask, result.Verdict);
        Assert.Equal(text.Length, result.Text.Length);
        Assert.Equal(text.Count(char.IsWhiteSpace), result.Text.Count(char.IsWhiteSpace));
    }

    [Theory]
    [InlineData("nigger")]
    [InlineData("you are a faggot")]
    [InlineData("kys")]
    [InlineData("kill yourself")]
    [InlineData("kendini as")]
    public void RejectsSlursAndThreats(string text)
    {
        var result = _filter.Inspect(text);

        Assert.Equal(ContentFilterVerdict.Reject, result.Verdict);
        Assert.Equal(string.Empty, result.Text);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }

    [Fact]
    public void RejectWinsOverMaskWhenBothPresent()
    {
        var result = _filter.Inspect("orospu ve nigger");

        Assert.Equal(ContentFilterVerdict.Reject, result.Verdict);
    }

    [Fact]
    public void MultiWordThreatDoesNotMatchLongerWord()
    {
        // "kendini asla affetme" is legitimate; the Exact boundary must not fire.
        var result = _filter.Inspect("kendini asla affetme");

        Assert.Equal(ContentFilterVerdict.Allow, result.Verdict);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void RejectsEmptyText(string text)
    {
        Assert.Equal(ContentFilterVerdict.Reject, _filter.Inspect(text).Verdict);
    }

    [Fact]
    public void RejectsOverlongText()
    {
        var text = new string('a', ProfanityContentFilter.MaxLength + 1);
        Assert.Equal(ContentFilterVerdict.Reject, _filter.Inspect(text).Verdict);
    }

    [Fact]
    public void RejectsControlCharacters()
    {
        Assert.Equal(ContentFilterVerdict.Reject, _filter.Inspect("selam\u0007dunya").Verdict);
    }

    [Fact]
    public void RejectsRepeatedCharacterSpam()
    {
        Assert.Equal(ContentFilterVerdict.Reject, _filter.Inspect(new string('x', 20)).Verdict);
    }

    [Fact]
    public void AllowsNewlinesAndTabs()
    {
        Assert.Equal(ContentFilterVerdict.Allow, _filter.Inspect("satir1\nsatir2\tsatir3").Verdict);
    }

    [Fact]
    public void AllowsEmojiOnlyMessage()
    {
        Assert.Equal(ContentFilterVerdict.Allow, _filter.Inspect("\uD83C\uDFB2\uD83C\uDFB2\uD83C\uDFB2").Verdict);
    }

    [Fact]
    public void WhitelistProtectsLegitimateWord()
    {
        var withoutWhitelist = new ProfanityContentFilter(
            ProfanityTermList.Default,
            additionalTerms: new[] { "kartal" });

        var withWhitelist = new ProfanityContentFilter(
            ProfanityTermList.Default,
            additionalTerms: new[] { "kartal" },
            whitelist: new[] { "kartal" });

        Assert.Equal(ContentFilterVerdict.Mask, withoutWhitelist.Inspect("kartal").Verdict);
        Assert.Equal(ContentFilterVerdict.Allow, withWhitelist.Inspect("kartal").Verdict);
    }

    [Fact]
    public void WhitelistIsComparedInFoldedForm()
    {
        var filter = new ProfanityContentFilter(
            ProfanityTermList.Default,
            additionalTerms: new[] { "kartal" },
            whitelist: new[] { "KARTAL" });

        Assert.Equal(ContentFilterVerdict.Allow, filter.Inspect("kartal").Verdict);
    }

    [Fact]
    public void AdditionalTermsAreMasked()
    {
        var filter = new ProfanityContentFilter(
            ProfanityTermList.Default,
            additionalTerms: new[] { "zartavla" });

        var result = filter.Inspect("bu bir zartavla oyunu");

        Assert.Equal(ContentFilterVerdict.Mask, result.Verdict);
        Assert.DoesNotContain("zartavla", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AdditionalTermsIgnoreBlankEntries()
    {
        var filter = new ProfanityContentFilter(
            ProfanityTermList.Default,
            additionalTerms: new[] { "", "   ", "!!!" });

        Assert.Equal(_filter.TermCount, filter.TermCount);
    }

    [Fact]
    public void TermCountIncludesConfiguredAdditions()
    {
        var filter = new ProfanityContentFilter(
            ProfanityTermList.Default,
            additionalTerms: new[] { "zartavla", "zurtavla" });

        Assert.Equal(_filter.TermCount + 2, filter.TermCount);
    }

    [Fact]
    public void InspectIsDeterministic()
    {
        const string text = "o.r.o.s.p.u ve $1kt1r";

        var first = _filter.Inspect(text);
        var second = _filter.Inspect(text);

        Assert.Equal(first.Verdict, second.Verdict);
        Assert.Equal(first.Text, second.Text);
    }

    [Fact]
    public async Task InspectIsThreadSafe()
    {
        var inputs = new[]
        {
            "orospu", "siktir", "iyi oyun", "nigger", "sikke", "0r0spu", "piknik",
        };

        var expected = inputs.Select(i => _filter.Inspect(i).Text).ToArray();

        var results = await Task.WhenAll(
            Enumerable.Range(0, 200).Select(_ => Task.Run(() =>
                inputs.Select(i => _filter.Inspect(i).Text).ToArray())));

        foreach (var result in results)
        {
            Assert.Equal(expected, result);
        }
    }

    [Fact]
    public void TermListHasNoDuplicateFoldedText()
    {
        var duplicates = ProfanityTermList.Default
            .GroupBy(t => t.Text, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToArray();

        Assert.Empty(duplicates);
    }

    [Fact]
    public void TermListEntriesAreFolded()
    {
        foreach (var term in ProfanityTermList.Default)
        {
            Assert.Equal(term.Text, TextNormalizer.NormalizeWord(term.Text));
            Assert.NotEqual(ContentFilterVerdict.Allow, term.Severity);
            Assert.True(term.Text.Length >= 2, "Term too short: " + term.Text);
        }
    }

    [Fact]
    public void ProfanityTermRejectsEmptyText()
    {
        Assert.Throws<ArgumentException>(() => new ProfanityTerm("  ", TermMatchMode.Exact, ContentFilterVerdict.Mask));
    }

    [Fact]
    public void ProfanityTermRejectsAllowSeverity()
    {
        Assert.Throws<ArgumentException>(() => new ProfanityTerm("x", TermMatchMode.Exact, ContentFilterVerdict.Allow));
    }

    [Fact]
    public void FilterNameIsStable()
    {
        Assert.Equal("profanity-mask", _filter.Name);
    }
}
