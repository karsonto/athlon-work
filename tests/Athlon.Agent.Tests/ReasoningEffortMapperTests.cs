using Athlon.Agent.Infrastructure.Chat;

namespace Athlon.Agent.Tests;

public sealed class ReasoningEffortMapperTests
{
    [Theory]
    [InlineData("deepseek-flash", true)]
    [InlineData("DeepSeek-V4-Pro", true)]
    [InlineData("Qwen3.8-27B", true)]
    [InlineData("qwen3.8-flash", true)]
    [InlineData("athlon-coder", true)]
    [InlineData("ahtlon-coder", true)]
    [InlineData("gpt-4.1-mini", false)]
    [InlineData("claude-sonnet-4", false)]
    public void SupportsModel_AllowsAliasesAndDeepSeekQwen(string model, bool expected) =>
        Assert.Equal(expected, ReasoningEffortMapper.SupportsModel(model));

    [Theory]
    [InlineData(null, "high")]
    [InlineData("", "high")]
    [InlineData("OFF", "off")]
    [InlineData("none", "off")]
    [InlineData("minimal", "low")]
    [InlineData("medium", "high")]
    [InlineData("xhigh", "max")]
    [InlineData("max", "max")]
    public void Normalize_MapsAliases(string? raw, string expected) =>
        Assert.Equal(expected, ReasoningEffortMapper.Normalize(raw));

    [Fact]
    public void Apply_DeepSeekOff_DisablesThinking()
    {
        var payload = new Dictionary<string, object?>();
        ReasoningEffortMapper.Apply(payload, "deepseek-flash", "off");
        Assert.Equal("none", payload["reasoning_effort"]);
        var thinking = Assert.IsType<Dictionary<string, object?>>(payload["thinking"]);
        Assert.Equal("disabled", thinking["type"]);
    }

    [Fact]
    public void Apply_QwenMax_UsesXhigh()
    {
        var payload = new Dictionary<string, object?>();
        ReasoningEffortMapper.Apply(payload, "Qwen3.8-27B", "max");
        Assert.Equal(true, payload["enable_thinking"]);
        Assert.Equal("xhigh", payload["reasoning_effort"]);
        var kwargs = Assert.IsType<Dictionary<string, object?>>(payload["chat_template_kwargs"]);
        Assert.Equal("xhigh", kwargs["reasoning_effort"]);
    }

    [Fact]
    public void Apply_AthlonCoderAlias_EmitsDualSglangFields()
    {
        var payload = new Dictionary<string, object?>();
        ReasoningEffortMapper.Apply(payload, "athlon-coder", "high");

        var thinking = Assert.IsType<Dictionary<string, object?>>(payload["thinking"]);
        Assert.Equal("enabled", thinking["type"]);
        Assert.Equal("high", payload["reasoning_effort"]);
        Assert.Equal(true, payload["enable_thinking"]);
        var kwargs = Assert.IsType<Dictionary<string, object?>>(payload["chat_template_kwargs"]);
        Assert.Equal(true, kwargs["enable_thinking"]);
        Assert.Equal("medium", kwargs["reasoning_effort"]);
    }
}
