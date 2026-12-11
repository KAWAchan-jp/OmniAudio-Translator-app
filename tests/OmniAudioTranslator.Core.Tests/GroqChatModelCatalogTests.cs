using OmniAudioTranslator.Core.Translation;

namespace OmniAudioTranslator.Core.Tests;

public class GroqChatModelCatalogTests
{
    [Fact]
    public void DefaultModel_IsDefined()
    {
        Assert.True(GroqChatModelCatalog.IsDefined(GroqChatModelCatalog.DefaultModel));
    }

    [Fact]
    public void Resolve_KnownModel_ReturnsIt()
    {
        Assert.Equal("qwen/qwen3.8-27b", GroqChatModelCatalog.Resolve("qwen/qwen3.8-27b"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("unknown/model")]
    public void Resolve_UnknownModel_ReturnsDefault(string? modelId)
    {
        Assert.Equal(GroqChatModelCatalog.DefaultModel, GroqChatModelCatalog.Resolve(modelId));
    }
}
