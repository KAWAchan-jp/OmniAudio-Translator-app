using OmniAudioTranslator.Core.Settings;

namespace OmniAudioTranslator.Core.Tests;

public class TranslationGlossarySettingsTests
{
    [Fact]
    public void SaveThenLoadTranslationGlossary_NormalizesAndRoundTrips()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        try
        {
            var store = new SettingsStore(path);

            store.SaveTranslationGlossary("  Jon Snow=ジョン・スノー\r\n\r\nゾンビ→ゾンビ  ");

            Assert.Equal("Jon Snow=ジョン・スノー\nゾンビ=ゾンビ", store.LoadTranslationGlossary());
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    [Fact]
    public void LoadTranslationGlossary_NoFileYet_ReturnsEmpty()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        var store = new SettingsStore(path);

        Assert.Equal(string.Empty, store.LoadTranslationGlossary());
    }
}
