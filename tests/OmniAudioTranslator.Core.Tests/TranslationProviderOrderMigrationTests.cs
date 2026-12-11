using OmniAudioTranslator.Core.Settings;

namespace OmniAudioTranslator.Core.Tests;

public class TranslationProviderOrderMigrationTests
{
    [Theory]
    [InlineData(1, 3, 4)] // 旧v1: 3=Gemini -> 新: 4=Gemini
    [InlineData(1, 4, 3)] // 旧v1: 4=Groq -> 新: 3=Groq
    [InlineData(0, 4, 4)] // 旧v0: 4=Gemini -> v1 3=Gemini -> v2 4=Gemini
    [InlineData(0, 3, 2)] // 旧v0: 3=DeepL -> v1 2=DeepL -> v2 2=DeepL
    [InlineData(1, 1, 1)] // Googleは変更なし
    public void LoadTranslationSelections_MigratesProviderOrder(int version, int oldIndex, int expected)
    {
        string path = Path.Combine(Path.GetTempPath(), $"omniaudio-settings-{Guid.NewGuid()}.json");
        try
        {
            string json =
                $"{{\"SourceLanguage\":\"ja\",\"TargetLanguage\":\"en\",\"TranslationProviderSelectionVersion\":{version},\"TranslationProviderIndex\":{oldIndex}}}";
            File.WriteAllText(path, json);
            var store = new SettingsStore(path);

            Assert.Equal(expected, store.LoadTranslationSelections().TranslationProviderIndex);
            // 変換結果が保存され、次回起動で再変換されないこと。
            Assert.Equal(expected, store.LoadTranslationSelections().TranslationProviderIndex);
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
