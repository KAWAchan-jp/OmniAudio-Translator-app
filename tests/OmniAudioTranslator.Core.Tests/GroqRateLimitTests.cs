using System.Net;
using OmniAudioTranslator.Core.Groq;

namespace OmniAudioTranslator.Core.Tests;

public class GroqRateLimitTests
{
    [Fact]
    public void FromHeaders_ParsesRequestAndTokenWindows()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.TryAddWithoutValidation("x-ratelimit-limit-requests", "1000");
        response.Headers.TryAddWithoutValidation("x-ratelimit-remaining-requests", "987");
        response.Headers.TryAddWithoutValidation("x-ratelimit-reset-requests", "2m59.56s");
        response.Headers.TryAddWithoutValidation("x-ratelimit-limit-tokens", "8000");
        response.Headers.TryAddWithoutValidation("x-ratelimit-remaining-tokens", "7990");
        response.Headers.TryAddWithoutValidation("x-ratelimit-reset-tokens", "7.66s");

        GroqRateLimitSnapshot? snapshot = GroqRateLimitSnapshot.FromHeaders(response.Headers);

        Assert.NotNull(snapshot);
        Assert.Equal(1000, snapshot.Value.LimitRequests);
        Assert.Equal(987, snapshot.Value.RemainingRequests);
        Assert.Equal(179.56, snapshot.Value.ResetRequests!.Value.TotalSeconds, 3);
        Assert.Equal(8000, snapshot.Value.LimitTokens);
        Assert.Equal(7990, snapshot.Value.RemainingTokens);
        Assert.Equal(7.66, snapshot.Value.ResetTokens!.Value.TotalSeconds, 2);
    }

    [Fact]
    public void FromHeaders_NoRateLimitHeaders_ReturnsNull()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK);

        Assert.Null(GroqRateLimitSnapshot.FromHeaders(response.Headers));
    }

    [Fact]
    public void FromHeaders_MissingValuesStayNull()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.TryAddWithoutValidation("x-ratelimit-limit-requests", "1000");
        response.Headers.TryAddWithoutValidation("x-ratelimit-remaining-requests", "0");

        GroqRateLimitSnapshot? snapshot = GroqRateLimitSnapshot.FromHeaders(response.Headers);

        Assert.NotNull(snapshot);
        Assert.Equal(0, snapshot.Value.RemainingRequests);
        Assert.Null(snapshot.Value.ResetRequests);
        Assert.Null(snapshot.Value.LimitTokens);
    }

    [Fact]
    public void FromHeaders_ParsesHourDuration()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Headers.TryAddWithoutValidation("x-ratelimit-reset-requests", "1h2m3.5s");

        GroqRateLimitSnapshot? snapshot = GroqRateLimitSnapshot.FromHeaders(response.Headers);

        Assert.NotNull(snapshot);
        Assert.Equal(3723.5, snapshot.Value.ResetRequests!.Value.TotalSeconds, 1);
    }
}
