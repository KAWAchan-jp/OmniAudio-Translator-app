using System.Net;
using OmniAudioTranslator.Core.Groq;
using OmniAudioTranslator.Core.Translation;

namespace OmniAudioTranslator.Core.Tests;

public class OpenAiCompatibleTranslationProviderTests
{
    private const string OkResponse = """{"choices":[{"message":{"content":"こんにちは"}}]}""";

    [Fact]
    public async Task TranslateAsync_ParsesContentAndSendsChatRequest()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, OkResponse);
        using var provider = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1",
            "openai/gpt-oss-20b",
            "test-key",
            new HttpClient(handler));

        string result = await provider.TranslateAsync("Hello", "ja");

        Assert.Equal("こんにちは", result);
        Assert.Equal("https://api.groq.com/openai/v1/chat/completions", handler.LastRequest!.RequestUri!.ToString());
        Assert.Equal("Bearer", handler.LastRequest.Headers.Authorization!.Scheme);
        Assert.Equal("test-key", handler.LastRequest.Headers.Authorization.Parameter);
        Assert.Contains("\"model\":\"openai/gpt-oss-20b\"", handler.LastRequestBody);
        Assert.Contains("Japanese", handler.LastRequestBody);
        Assert.Contains("Hello", handler.LastRequestBody);
    }

    [Fact]
    public async Task TranslateAsync_TrimsWhitespaceFromResponse()
    {
        var handler = new FakeHttpMessageHandler(
            HttpStatusCode.OK,
            """{"choices":[{"message":{"content":"  こんにちは\n"}}]}""");
        using var provider = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1", "openai/gpt-oss-20b", "test-key", new HttpClient(handler));

        Assert.Equal("こんにちは", await provider.TranslateAsync("Hello", "ja"));
    }

    [Fact]
    public async Task TranslateAsync_CapturesGroqRateLimitHeaders()
    {
        var handler = new FakeHttpMessageHandler(
            HttpStatusCode.OK,
            OkResponse,
            new Dictionary<string, string>
            {
                ["x-ratelimit-limit-requests"] = "1000",
                ["x-ratelimit-remaining-requests"] = "987",
                ["x-ratelimit-reset-requests"] = "2m59.56s",
                ["x-ratelimit-limit-tokens"] = "8000",
                ["x-ratelimit-remaining-tokens"] = "7990",
                ["x-ratelimit-reset-tokens"] = "7.66s",
            });
        using var provider = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1", "openai/gpt-oss-20b", "test-key", new HttpClient(handler));

        GroqRateLimitSnapshot? received = null;
        provider.RateLimitUpdated += snapshot => received = snapshot;

        await provider.TranslateAsync("Hello", "ja");

        Assert.NotNull(provider.LastRateLimit);
        Assert.Equal(987, provider.LastRateLimit!.Value.RemainingRequests);
        Assert.NotNull(received);
        Assert.Equal(987, received!.Value.RemainingRequests);
    }

    [Fact]
    public async Task TranslateAsync_AccumulatesUsageTokens()
    {
        const string response =
            """{"choices":[{"message":{"content":"こんにちは"}}],"usage":{"prompt_tokens":12,"completion_tokens":8,"total_tokens":20}}""";
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, response);
        using var provider = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1", "openai/gpt-oss-20b", "test-key", new HttpClient(handler));

        GroqTokenUsage? received = null;
        provider.UsageUpdated += usage => received = usage;

        await provider.TranslateAsync("Hello", "ja");
        await provider.TranslateAsync("Hello", "ja");

        Assert.Equal(24, provider.SessionUsage.PromptTokens);
        Assert.Equal(16, provider.SessionUsage.CompletionTokens);
        Assert.Equal(40, provider.SessionUsage.TotalTokens);
        Assert.NotNull(received);
        Assert.Equal(40, received!.Value.TotalTokens);
    }

    [Fact]
    public async Task TranslateAsync_IncludesGlossaryInPromptAndCacheKey()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, OkResponse);
        using var provider = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1",
            "openai/gpt-oss-20b",
            "test-key",
            new HttpClient(handler),
            glossary: "Jon Snow=John Snow");

        await provider.TranslateAsync("Hello", "ja");

        Assert.Contains("Jon Snow=John Snow", handler.LastRequestBody);
        Assert.Contains("glossary", handler.LastRequestBody);
        Assert.Contains("Jon Snow", provider.CacheKey);
    }

    [Fact]
    public void CacheKey_DiffersByGlossary()
    {
        using var first = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1", "openai/gpt-oss-20b", "test-key", glossary: "A=B");
        using var second = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1", "openai/gpt-oss-20b", "test-key", glossary: "A=C");

        Assert.NotEqual(first.CacheKey, second.CacheKey);
    }

    [Fact]
    public async Task TranslateAsync_TooManyRequests_IsRateLimited()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.TooManyRequests, "{}");
        using var provider = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1", "openai/gpt-oss-20b", "test-key", new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<TranslationProviderException>(
            () => provider.TranslateAsync("Hello", "ja"));

        Assert.True(ex.IsRateLimited);
    }

    [Fact]
    public async Task TranslateAsync_ServerError_IsNotRateLimitedAndIncludesStatus()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.InternalServerError, "boom");
        using var provider = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1", "openai/gpt-oss-20b", "test-key", new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<TranslationProviderException>(
            () => provider.TranslateAsync("Hello", "ja"));

        Assert.False(ex.IsRateLimited);
        Assert.Contains("500", ex.Message);
    }

    [Fact]
    public async Task TranslateAsync_MalformedResponse_ThrowsTranslationProviderException()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, "not json");
        using var provider = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1", "openai/gpt-oss-20b", "test-key", new HttpClient(handler));

        await Assert.ThrowsAsync<TranslationProviderException>(
            () => provider.TranslateAsync("Hello", "ja"));
    }

    [Fact]
    public void CacheKey_IncludesBaseUrlAndModel()
    {
        using var first = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1", "openai/gpt-oss-20b", "test-key");
        using var second = new OpenAiCompatibleTranslationProvider(
            "https://api.groq.com/openai/v1", "qwen/qwen3.8-27b", "test-key");

        Assert.NotEqual(first.CacheKey, second.CacheKey);
        Assert.Equal(OpenAiCompatibleTranslationProvider.GroqMinimumChunkMillis, first.MinimumChunkMillis);
    }
}
