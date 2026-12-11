using OmniAudioTranslator.Core.Translation;

namespace OmniAudioTranslator.Core.Tests;

public class TranslationCacheTests
{
    [Fact]
    public void TryGet_MissingKey_ReturnsFalse()
    {
        var cache = new TranslationCache();

        Assert.False(cache.TryGet("missing", out string translation));
        Assert.Equal(string.Empty, translation);
    }

    [Fact]
    public void Set_ThenTryGet_ReturnsTranslation()
    {
        var cache = new TranslationCache();
        cache.Set("k", "こんにちは");

        Assert.True(cache.TryGet("k", out string translation));
        Assert.Equal("こんにちは", translation);
    }

    [Fact]
    public void CreateKey_DifferentProviderOrTarget_ProducesDifferentKeys()
    {
        string googleJa = TranslationCache.CreateKey("Google", "ja", "hello");
        string deeplJa = TranslationCache.CreateKey("DeepL", "ja", "hello");
        string googleEn = TranslationCache.CreateKey("Google", "en", "hello");

        Assert.NotEqual(googleJa, deeplJa);
        Assert.NotEqual(googleJa, googleEn);
        Assert.NotEqual(deeplJa, googleEn);
    }

    [Fact]
    public void CreateKey_SameInputs_ProducesSameKey()
    {
        Assert.Equal(
            TranslationCache.CreateKey("Google", "ja", "hello"),
            TranslationCache.CreateKey("Google", "ja", "hello"));
    }

    [Fact]
    public void Set_ExceedingCapacity_EvictsLeastRecentlyUsed()
    {
        var cache = new TranslationCache(capacity: 2);
        cache.Set("a", "A");
        cache.Set("b", "B");
        cache.Set("c", "C");

        Assert.False(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("c", out _));
    }

    [Fact]
    public void TryGet_PromotesEntry_SoItSurvivesEviction()
    {
        var cache = new TranslationCache(capacity: 2);
        cache.Set("a", "A");
        cache.Set("b", "B");

        // a を参照して直近利用にする。次に追加される c で b が落ちる。
        Assert.True(cache.TryGet("a", out _));
        cache.Set("c", "C");

        Assert.True(cache.TryGet("a", out _));
        Assert.False(cache.TryGet("b", out _));
        Assert.True(cache.TryGet("c", out _));
    }

    [Fact]
    public void Set_ExistingKey_UpdatesValueWithoutGrowing()
    {
        var cache = new TranslationCache();
        cache.Set("k", "old");
        cache.Set("k", "new");

        Assert.True(cache.TryGet("k", out string translation));
        Assert.Equal("new", translation);
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Set_EmptyTranslation_IsIgnored()
    {
        var cache = new TranslationCache();
        cache.Set("k", string.Empty);

        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGet("k", out _));
    }

    [Fact]
    public void Clear_RemovesAllEntries()
    {
        var cache = new TranslationCache();
        cache.Set("a", "A");
        cache.Set("b", "B");

        cache.Clear();

        Assert.Equal(0, cache.Count);
        Assert.False(cache.TryGet("a", out _));
    }

    [Fact]
    public void Constructor_NonPositiveCapacity_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TranslationCache(0));
    }
}
