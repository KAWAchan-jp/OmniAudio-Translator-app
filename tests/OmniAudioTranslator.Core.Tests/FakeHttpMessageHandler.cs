using System.Net;

namespace OmniAudioTranslator.Core.Tests;

/// <summary>翻訳プロバイダのHTTPユニットテスト用。実際にはリクエストを送らず、固定の応答を返す。</summary>
internal sealed class FakeHttpMessageHandler(
    HttpStatusCode statusCode,
    string responseBody,
    IDictionary<string, string>? headers = null) : HttpMessageHandler
{
    public HttpRequestMessage? LastRequest { get; private set; }

    public string? LastRequestBody { get; private set; }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        LastRequest = request;
        LastRequestBody = request.Content is null
            ? null
            : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(responseBody),
        };

        if (headers is not null)
        {
            foreach (KeyValuePair<string, string> header in headers)
            {
                response.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return response;
    }
}

/// <summary>
/// 呼び出し順に異なる応答を返すハンドラ。プライマリの失敗→フォールバック成功のような
/// 経路を検証するために使う。
/// </summary>
internal sealed class SequencedHttpMessageHandler(params (HttpStatusCode StatusCode, string Body)[] responses)
    : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        (HttpStatusCode statusCode, string body) = responses[Requests.Count - 1];

        return Task.FromResult(new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(body),
        });
    }
}
