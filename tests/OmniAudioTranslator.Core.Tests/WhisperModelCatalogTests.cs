using OmniAudioTranslator.Core.Transcription;
using Whisper.net.Ggml;
using Xunit;

namespace OmniAudioTranslator.Core.Tests;

public sealed class WhisperModelCatalogTests
{
    [Fact]
    public void DefaultModel_IsLargeV3Turbo()
    {
        Assert.Equal("large-v3-turbo", WhisperModelCatalog.DefaultModelId);
        Assert.Equal(GgmlType.LargeV3Turbo, WhisperModelCatalog.Resolve(WhisperModelCatalog.DefaultModelId).GgmlType);
    }

    [Theory]
    [InlineData("large-v3-turbo", GgmlType.LargeV3Turbo)]
    [InlineData("large-v3", GgmlType.LargeV3)]
    [InlineData("medium", GgmlType.Medium)]
    [InlineData("small", GgmlType.Small)]
    public void Resolve_KnownModel_ReturnsMatchingType(string id, GgmlType expected)
    {
        Assert.Equal(expected, WhisperModelCatalog.Resolve(id).GgmlType);
    }

    [Theory]
    [InlineData("")]
    [InlineData("unknown")]
    [InlineData(null)]
    public void Resolve_UnknownModel_FallsBackToDefault(string? id)
    {
        Assert.Equal(WhisperModelCatalog.DefaultModelId, WhisperModelCatalog.Resolve(id).Id);
    }

    [Fact]
    public void IsDefined_OnlyTrueForCatalogedModels()
    {
        Assert.True(WhisperModelCatalog.IsDefined("large-v3-turbo"));
        Assert.False(WhisperModelCatalog.IsDefined("tiny"));
        Assert.False(WhisperModelCatalog.IsDefined(null));
    }

    [Fact]
    public void Options_AllHavePositiveVramAndUniqueIds()
    {
        Assert.All(WhisperModelCatalog.Options, o => Assert.True(o.RecommendedVramMegabytes > 0));

        var ids = WhisperModelCatalog.Options.Select(o => o.Id).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }
}
