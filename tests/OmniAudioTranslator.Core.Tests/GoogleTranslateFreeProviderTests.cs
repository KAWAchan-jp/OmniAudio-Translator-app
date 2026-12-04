using System.Net;
using OmniAudioTranslator.Core.Translation;

namespace OmniAudioTranslator.Core.Tests;

public class GoogleTranslateFreeProviderTests
{
    [Fact]
    public async Task TranslateAsync_ParsesTranslatedTextFromResponse()
    {
        var handler = new FakeHttpMessageHandler(
            HttpStatusCode.OK,
            """[[["こんにちは","Hello",null,null,3]],null,"en"]""");
        using var provider = new GoogleTranslateFreeProvider(new HttpClient(handler));

        string result = await provider.TranslateAsync("Hello", "ja");

        Assert.Equal("こんにちは", result);
        Assert.Contains("tl=ja", handler.LastRequest!.RequestUri!.Query);
        Assert.Contains("q=Hello", handler.LastRequest.RequestUri!.Query);
        Assert.Contains("client=gtx", handler.LastRequest.RequestUri!.Query);
    }

    [Fact]
    public async Task TranslateAsync_SendsBrowserLikeHeaders()
    {
        // 素のHttpClientはUser-Agentが無く、Googleの自動アクセス判定に引っかかりやすい。
        var handler = new FakeHttpMessageHandler(
            HttpStatusCode.OK,
            """[[["こんにちは","Hello",null,null,3]],null,"en"]""");
        using var provider = new GoogleTranslateFreeProvider(new HttpClient(handler));

        await provider.TranslateAsync("Hello", "ja");

        Assert.Contains("Mozilla/5.0", string.Join(" ", handler.LastRequest!.Headers.GetValues("User-Agent")));
        Assert.True(handler.LastRequest.Headers.Contains("Referer"));
    }

    [Fact]
    public async Task TranslateAsync_ConcatenatesMultipleSegments()
    {
        var handler = new FakeHttpMessageHandler(
            HttpStatusCode.OK,
            """[[["こんにちは、","Hello, ",null,null,3],["元気ですか？","how are you?",null,null,3]],null,"en"]""");
        using var provider = new GoogleTranslateFreeProvider(new HttpClient(handler));

        string result = await provider.TranslateAsync("Hello, how are you?", "ja");

        Assert.Equal("こんにちは、元気ですか？", result);
    }

    [Fact]
    public async Task TranslateAsync_TooManyRequests_ThrowsWithIsRateLimitedTrue()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.TooManyRequests, "{}");
        using var provider = new GoogleTranslateFreeProvider(new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<TranslationProviderException>(() => provider.TranslateAsync("Hello", "ja"));

        Assert.True(ex.IsRateLimited);
    }

    [Fact]
    public async Task TranslateAsync_ServerError_ThrowsWithIsRateLimitedFalse()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.InternalServerError, "boom");
        using var provider = new GoogleTranslateFreeProvider(new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<TranslationProviderException>(() => provider.TranslateAsync("Hello", "ja"));

        Assert.False(ex.IsRateLimited);
    }

    [Fact]
    public async Task TranslateAsync_RateLimited_FallsBackToSecondaryHost()
    {
        // 429やブロックはホスト単位で判定されることがあるため、別ホスト(clients5)で1回だけ再試行する。
        var handler = new SequencedHttpMessageHandler(
            (HttpStatusCode.TooManyRequests, "{}"),
            (HttpStatusCode.OK, """[["こんにちは","en"]]"""));
        using var provider = new GoogleTranslateFreeProvider(new HttpClient(handler));

        string result = await provider.TranslateAsync("Hello", "ja");

        Assert.Equal("こんにちは", result);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Contains("translate.googleapis.com", handler.Requests[0].RequestUri!.Host);
        Assert.Contains("clients5.google.com", handler.Requests[1].RequestUri!.Host);
    }

    [Fact]
    public async Task TranslateAsync_AfterFallback_DoesNotRetryPrimaryHost()
    {
        // ブロックは数十分続く。毎チャンクでプライマリを叩き直すとブロックを延長するだけなので、
        // 一度フォールバックしたら同じインスタンスではプライマリを試さない。
        var handler = new SequencedHttpMessageHandler(
            (HttpStatusCode.TooManyRequests, "{}"),
            (HttpStatusCode.OK, """[["こんにちは","en"]]"""),
            (HttpStatusCode.OK, """[["さようなら","en"]]"""));
        using var provider = new GoogleTranslateFreeProvider(new HttpClient(handler));

        await provider.TranslateAsync("Hello", "ja");
        string second = await provider.TranslateAsync("Goodbye", "ja");

        Assert.Equal("さようなら", second);
        Assert.Equal(3, handler.Requests.Count);
        Assert.Contains("clients5.google.com", handler.Requests[2].RequestUri!.Host);
    }

    [Fact]
    public async Task TranslateAsync_BlockPageReturnedAs200WithHtml_ThrowsRateLimited()
    {
        // ブロックページはリダイレクト後に200で返ることがある。JSONパース例外にせずレート制限として扱う。
        var handler = new FakeHttpMessageHandler(
            HttpStatusCode.OK,
            """<html><body><h1>We're sorry...</h1><p>your computer or network may be sending automated queries.</p></body></html>""");
        using var provider = new GoogleTranslateFreeProvider(new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<TranslationProviderException>(() => provider.TranslateAsync("Hello", "ja"));

        Assert.True(ex.IsRateLimited);
    }

    [Fact]
    public async Task TranslateAsync_UnreadableSuccessBody_DoesNotThrowJsonException()
    {
        // 仕様変更で想定外の本文が来ても、JsonExceptionを素通しせず翻訳エラーとして扱う
        // (パース例外が字幕パイプラインまで抜けると落ちるため)。
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, "null");
        using var provider = new GoogleTranslateFreeProvider(new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<TranslationProviderException>(() => provider.TranslateAsync("Hello", "ja"));

        Assert.False(ex.IsRateLimited);
    }
}
