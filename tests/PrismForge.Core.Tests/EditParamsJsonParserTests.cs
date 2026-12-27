using PrismForge.Core.Data;
using PrismForge.Core.Models;
using PrismForge.Core.Pipeline;
using Xunit;

namespace PrismForge.Core.Tests;

public sealed class EditParamsJsonParserTests
{
    [Fact]
    public void ParseEditParamsJson_ExtractsJsonFromMarkdownFence()
    {
        string raw = """
            Sure! Here are the settings:
            ```json
            {"exposure": 0.4, "shadows": 30, "highlights": -25, "contrast": 999}
            ```
            """;

        var parsed = EditParamsJsonParser.ParseEditParamsJson(raw, EditParams.Default);
        Assert.NotNull(parsed);
        Assert.Equal(0.4f, parsed!.Exposure, 2);
        Assert.Equal(30, parsed.Shadows);
        Assert.Equal(-25, parsed.Highlights);
        Assert.Equal(100, parsed.Contrast); // clamped
    }

    [Fact]
    public void ParseEditParamsJson_InvalidReturnsNull()
    {
        Assert.Null(EditParamsJsonParser.ParseEditParamsJson("not json at all", EditParams.Default));
        Assert.Null(EditParamsJsonParser.ParseEditParamsJson("{ broken", EditParams.Default));
    }

    [Fact]
    public void LocalPromptHeuristics_InterpretsCommonIntents()
    {
        var warm = LocalPromptHeuristics.Interpret("Lift shadows & warm sunset", EditParams.Default);
        Assert.True(warm.Warmth > 0);
        Assert.True(warm.Shadows > 0);
        Assert.True(warm.Highlights < 0);

        var bw = LocalPromptHeuristics.Interpret("Convert to black and white", EditParams.Default);
        Assert.Equal(-100, bw.Saturation);

        var reset = LocalPromptHeuristics.Interpret("reset to original", warm);
        Assert.True(reset.IsDefault);
    }

    [Fact]
    public void LoopbackGuard_AllowsLocalhostOnly()
    {
        Assert.True(LocalLlmBridge.IsAllowedLoopbackEndpoint("http://127.0.0.1:11434/v1/chat/completions"));
        Assert.True(LocalLlmBridge.IsAllowedLoopbackEndpoint("http://localhost:8080/v1/chat/completions"));
        Assert.False(LocalLlmBridge.IsAllowedLoopbackEndpoint("https://api.openai.com/v1/chat/completions"));
    }
}
