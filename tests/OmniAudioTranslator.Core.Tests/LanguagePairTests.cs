using OmniAudioTranslator.Core.Translation;

namespace OmniAudioTranslator.Core.Tests;

public class LanguagePairTests
{
    [Theory]
    [InlineData("ja", "ja", null, true)]
    [InlineData("ja", "ja", "en", true)]
    [InlineData("JA", "ja", null, true)]
    [InlineData("en", "ja", null, false)]
    [InlineData("auto", "ja", "ja", true)]
    [InlineData("auto", "ja", "JA", true)]
    [InlineData("auto", "ja", "en", false)]
    [InlineData("auto", "ja", null, false)]
    [InlineData("ja", "auto", "ja", false)]
    [InlineData("", "ja", "ja", true)]
    public void IsSameLanguage_ReturnsExpected(
        string sourceLanguage,
        string targetLanguage,
        string? detectedLanguage,
        bool expected)
    {
        Assert.Equal(
            expected,
            LanguagePair.IsSameLanguage(sourceLanguage, targetLanguage, detectedLanguage));
    }
}
