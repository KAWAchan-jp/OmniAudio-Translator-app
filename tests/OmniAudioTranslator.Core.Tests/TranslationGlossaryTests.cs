using OmniAudioTranslator.Core.Translation;

namespace OmniAudioTranslator.Core.Tests;

public class TranslationGlossaryTests
{
    [Fact]
    public void Normalize_TrimsRemovesEmptyAndComments_AndConvertsArrow()
    {
        string result = TranslationGlossary.Normalize(
            "  Jon Snow=ジョン・スノー  \r\n\r\n# comment\nゾンビ→ゾンビ\n");

        Assert.Equal("Jon Snow=ジョン・スノー\nゾンビ=ゾンビ", result);
    }

    [Fact]
    public void Normalize_TruncatesLongLine()
    {
        string result = TranslationGlossary.Normalize(new string('a', 250));

        Assert.Equal(TranslationGlossary.MaxLineLength, result.Length);
    }

    [Fact]
    public void Normalize_TruncatesAtLineBoundary()
    {
        var lines = Enumerable.Range(0, 300).Select(index => $"{index}=term{index}").ToArray();

        string result = TranslationGlossary.Normalize(string.Join('\n', lines));

        Assert.True(result.Length <= TranslationGlossary.MaxLength);
        Assert.False(result.EndsWith('='));
    }

    [Fact]
    public void BuildSystemInstruction_EmptyGlossary_ReturnsEmpty()
    {
        Assert.Equal(string.Empty, TranslationGlossary.BuildSystemInstruction(""));
        Assert.Equal(string.Empty, TranslationGlossary.BuildSystemInstruction(null));
    }

    [Fact]
    public void BuildSystemInstruction_WithGlossary_IncludesInstructionAndEntries()
    {
        string result = TranslationGlossary.BuildSystemInstruction("Jon Snow=ジョン・スノー");

        Assert.Contains("glossary", result);
        Assert.Contains("Jon Snow=ジョン・スノー", result);
    }
}
