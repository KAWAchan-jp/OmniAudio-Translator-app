using System.Text.Json;
using OmniAudioTranslator.Core.Groq;

namespace OmniAudioTranslator.Core.Tests;

public class GroqTokenUsageTests
{
    [Fact]
    public void FromJson_ParsesChatUsage()
    {
        using var document = JsonDocument.Parse(
            """{"usage":{"prompt_tokens":12,"completion_tokens":8,"total_tokens":20}}""");

        GroqTokenUsage usage = GroqTokenUsage.FromJson(document.RootElement);

        Assert.Equal(12, usage.PromptTokens);
        Assert.Equal(8, usage.CompletionTokens);
        Assert.Equal(20, usage.TotalTokens);
        Assert.Equal(0, usage.AudioSeconds);
    }

    [Fact]
    public void FromJson_ParsesWhisperAudioSeconds()
    {
        using var document = JsonDocument.Parse(
            """{"duration":6.5,"usage":{"seconds":6.5}}""");

        GroqTokenUsage usage = GroqTokenUsage.FromJson(document.RootElement);

        Assert.Equal(6.5, usage.AudioSeconds, 3);
    }

    [Fact]
    public void FromJson_MissingUsage_ReturnsZero()
    {
        using var document = JsonDocument.Parse("""{"text":"ok"}""");

        GroqTokenUsage usage = GroqTokenUsage.FromJson(document.RootElement);

        Assert.Equal(0, usage.TotalTokens);
        Assert.Equal(0, usage.AudioSeconds);
    }

    [Fact]
    public void Add_SumsAllFields()
    {
        var first = new GroqTokenUsage(10, 5, 15, 0);
        var second = new GroqTokenUsage(20, 10, 30, 6.5);

        GroqTokenUsage total = first.Add(second);

        Assert.Equal(30, total.PromptTokens);
        Assert.Equal(15, total.CompletionTokens);
        Assert.Equal(45, total.TotalTokens);
        Assert.Equal(6.5, total.AudioSeconds, 3);
    }
}
