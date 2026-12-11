using OmniAudioTranslator.Core.Settings;
using OmniAudioTranslator.Core.Translation;

namespace OmniAudioTranslator.Core.Tests;

public class GroqTranslationSettingsTests
{
    [Fact]
    public void SaveThenLoadGroqTranslationModel_RoundTrips()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        try
        {
            var store = new SettingsStore(path);

            store.SaveGroqTranslationModel("qwen/qwen3.8-27b");

            Assert.Equal("qwen/qwen3.8-27b", store.LoadGroqTranslationModel());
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
    public void LoadGroqTranslationModel_NoFileYet_ReturnsDefault()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        var store = new SettingsStore(path);

        Assert.Equal(GroqChatModelCatalog.DefaultModel, store.LoadGroqTranslationModel());
    }

    [Fact]
    public void SaveGroqTranslationModel_UnknownModel_FallsBackToDefault()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        try
        {
            var store = new SettingsStore(path);

            store.SaveGroqTranslationModel("unknown/model");

            Assert.Equal(GroqChatModelCatalog.DefaultModel, store.LoadGroqTranslationModel());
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
    public void SaveThenLoadTranslationSelections_GroqIndex_RoundTrips()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        try
        {
            var store = new SettingsStore(path);

            store.SaveTranslationSelections("ja", "en", 3);

            Assert.Equal(("ja", "en", 3), store.LoadTranslationSelections());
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
    public void LoadTranslationSelections_OutOfRangeIndex_FallsBackToNone()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        try
        {
            var store = new SettingsStore(path);
            store.SaveTranslationSelections("ja", "en", 5);

            Assert.Equal(0, store.LoadTranslationSelections().TranslationProviderIndex);
        }
        finally
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }
}
