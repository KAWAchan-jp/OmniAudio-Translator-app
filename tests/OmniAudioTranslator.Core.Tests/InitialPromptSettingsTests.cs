using OmniAudioTranslator.Core.Settings;
using OmniAudioTranslator.Core.Transcription;

namespace OmniAudioTranslator.Core.Tests;

public class InitialPromptSettingsTests
{
    [Fact]
    public void LoadInitialPrompt_NoFileYet_ReturnsDisabledAndEmpty()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        var store = new SettingsStore(path);

        (bool enabled, string text) = store.LoadInitialPrompt();

        Assert.False(enabled);
        Assert.Equal(string.Empty, text);
    }

    [Fact]
    public void SaveThenLoadInitialPrompt_RoundTrips()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        try
        {
            var store = new SettingsStore(path);

            store.SaveInitialPrompt(true, "Mario, Link");

            (bool enabled, string text) = store.LoadInitialPrompt();
            Assert.True(enabled);
            Assert.Equal("Mario, Link", text);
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
    public void SaveInitialPrompt_NormalizesText()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        try
        {
            var store = new SettingsStore(path);

            store.SaveInitialPrompt(true, "  Mario\n Link  ");

            Assert.Equal("Mario, Link", store.LoadInitialPrompt().Text);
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
    public void SaveInitialPrompt_DoesNotClobberTranscriptionSelection()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        try
        {
            var store = new SettingsStore(path);
            store.SaveTranscriptionSelection(1, WhisperModelCatalog.DefaultModelId, "whisper-large-v3");

            store.SaveInitialPrompt(true, "Mario");

            (int providerIndex, string whisperModel, string groqModel) = store.LoadTranscriptionSelection();
            Assert.Equal(1, providerIndex);
            Assert.Equal(WhisperModelCatalog.DefaultModelId, whisperModel);
            Assert.Equal("whisper-large-v3", groqModel);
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
    public void SaveInitialPrompt_DisabledEmpty_ClearsText()
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        try
        {
            var store = new SettingsStore(path);
            store.SaveInitialPrompt(true, "Mario");

            store.SaveInitialPrompt(false, "   ");

            (bool enabled, string text) = store.LoadInitialPrompt();
            Assert.False(enabled);
            Assert.Equal(string.Empty, text);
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
