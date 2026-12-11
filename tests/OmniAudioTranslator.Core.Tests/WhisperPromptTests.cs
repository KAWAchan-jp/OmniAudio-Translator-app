using OmniAudioTranslator.Core.Transcription;

namespace OmniAudioTranslator.Core.Tests;

public class WhisperPromptTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \r\n\t  ")]
    public void Normalize_EmptyInput_ReturnsNull(string? text)
    {
        Assert.Null(WhisperPrompt.Normalize(text));
    }

    [Fact]
    public void Normalize_CommaSeparated_KeepsCommas()
    {
        Assert.Equal("Mario, Link, Zelda", WhisperPrompt.Normalize("Mario, Link, Zelda"));
    }

    [Fact]
    public void Normalize_Multiline_JoinsWithComma()
    {
        Assert.Equal("Mario, Link, Zelda", WhisperPrompt.Normalize("Mario\nLink\r\nZelda"));
    }

    [Fact]
    public void Normalize_CollapsesWhitespace()
    {
        Assert.Equal("Mario Kart", WhisperPrompt.Normalize("  Mario   Kart  "));
    }

    [Fact]
    public void Normalize_TrimsTrailingCommasAndBlankLines()
    {
        Assert.Equal("Mario, Link", WhisperPrompt.Normalize("Mario,\n\nLink,\n"));
    }

    [Fact]
    public void Normalize_LongCommaList_CutsAtLastComma()
    {
        string terms = string.Join(",", Enumerable.Range(0, 200).Select(i => $"term{i:000}"));

        string? normalized = WhisperPrompt.Normalize(terms);

        Assert.NotNull(normalized);
        Assert.True(normalized!.Length <= WhisperPrompt.MaxLength);
        Assert.False(normalized.EndsWith(','));
    }

    [Fact]
    public void Normalize_LongSingleWord_CutsAtMaxLength()
    {
        string text = new('a', WhisperPrompt.MaxLength + 100);

        string? normalized = WhisperPrompt.Normalize(text);

        Assert.NotNull(normalized);
        Assert.Equal(WhisperPrompt.MaxLength, normalized!.Length);
    }

    [Fact]
    public void Normalize_JapaneseTerms_KeepsText()
    {
        Assert.Equal("春日野穹, 岡部倫太郎", WhisperPrompt.Normalize("春日野穹\n岡部倫太郎"));
    }
}
