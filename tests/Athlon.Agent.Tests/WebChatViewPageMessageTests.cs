using System.Reflection;
using Athlon.Agent.App.Services.Chat;

namespace Athlon.Agent.Tests;

/// <summary>
/// Contract tests for the page → host message <c>type</c> registry.
/// <para>
/// The timeline and shell envelopes share one WebMessage pipe, so two constants that resolve to
/// the same string would silently overwrite a handler in <c>WebChatView.CreatePageMessageHandlers</c>.
/// These tests guard the constant surface without constructing the WPF control (which needs a
/// live WebView2 runtime).
/// </para>
/// </summary>
public sealed class WebChatViewPageMessageTests
{
    private static IReadOnlyDictionary<string, string> PageMessageConstants()
    {
        var type = typeof(WebBridgePageMessages);
        var constants = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            // Only literal const strings are page message types; skip anything else added later.
            if (field.IsLiteral && field.FieldType == typeof(string)
                && field.GetRawConstantValue() is string value)
            {
                constants[field.Name] = value;
            }
        }

        return constants;
    }

    [Fact]
    public void PageMessageConstants_AreNotEmpty()
    {
        var constants = PageMessageConstants();

        Assert.NotEmpty(constants);
        Assert.All(constants, pair => Assert.False(string.IsNullOrWhiteSpace(pair.Value)));
    }

    /// <summary>
    /// Two field names mapping to the same wire string would collide in the handler dictionary.
    /// </summary>
    [Fact]
    public void PageMessageConstants_HaveUniqueWireValues()
    {
        var constants = PageMessageConstants();

        var collisions = constants
            .GroupBy(pair => pair.Value, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => $"'{group.Key}' declared by {string.Join(", ", group.Select(pair => pair.Key))}")
            .ToArray();

        Assert.True(
            collisions.Length == 0,
            "Duplicate page message type strings: " + string.Join("; ", collisions));
    }

    /// <summary>
    /// Guards the constants that the host dispatch path must keep stable: the RPC envelope and the
    /// legacy clarify submit alias are both load-bearing wire values.
    /// </summary>
    [Theory]
    [InlineData(nameof(WebBridgePageMessages.RpcRequest), "rpcRequest")]
    [InlineData(nameof(WebBridgePageMessages.ReplayComplete), "replayComplete")]
    [InlineData(nameof(WebBridgePageMessages.ToolApproval), "toolApproval")]
    [InlineData(nameof(WebBridgePageMessages.PlanClarifySubmit), "planClarifySubmit")]
    public void PageMessageConstants_KeepStableWireValues(string fieldName, string expected)
    {
        var field = typeof(WebBridgePageMessages).GetField(fieldName, BindingFlags.Public | BindingFlags.Static);

        Assert.NotNull(field);
        Assert.Equal(expected, field!.GetRawConstantValue());
    }

    /// <summary>
    /// Every page message type must be reachable from the host dispatch code. The registry lives in a
    /// WPF partial that cannot be instantiated here, so this asserts the constants are wired by
    /// source reference instead — a constant nobody references is a silently dropped message.
    /// </summary>
    [Fact]
    public void PageMessageConstants_AreWiredByHostDispatch()
    {
        var controlsDir = Path.Combine(RepositoryRoot(), "src", "Athlon.Agent.App", "Controls");
        Assert.True(Directory.Exists(controlsDir), $"Expected Controls directory at '{controlsDir}'.");

        var sources = Directory
            .EnumerateFiles(controlsDir, "WebChatView*.cs", SearchOption.AllDirectories)
            .Select(File.ReadAllText)
            .ToArray();

        Assert.NotEmpty(sources);

        var unwired = PageMessageConstants()
            .Where(pair => !sources.Any(source =>
                source.Contains($"WebBridgePageMessages.{pair.Key}", StringComparison.Ordinal)))
            .Select(pair => pair.Key)
            .ToArray();

        Assert.True(
            unwired.Length == 0,
            "Page message constants not referenced anywhere under Controls/WebChatView*.cs: "
            + string.Join(", ", unwired));
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Athlon.Agent.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root (Athlon.Agent.slnx).");
    }
}
