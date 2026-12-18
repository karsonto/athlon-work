using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Infrastructure.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the durable side of application consent: a refusal must survive a restart, and revoking
/// must send the next use back through the approval ask.
/// </summary>
public sealed class ComputerUseGrantStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(
        Path.GetTempPath(),
        $"cua-grants-{Guid.NewGuid():N}.json");

    [Fact]
    public async Task RecordsDecisionAndSurvivesReload()
    {
        var store = new JsonCuaApplicationGrantStore(_path);
        Assert.Equal(CuaGrantDecision.Unknown, await store.DecideAsync("notepad.exe"));

        await store.RecordAsync("notepad.exe", "Notepad", CuaGrantDecision.Denied);

        var reloaded = new JsonCuaApplicationGrantStore(_path);
        Assert.Equal(CuaGrantDecision.Denied, await reloaded.DecideAsync("notepad.exe"));
        var grants = await reloaded.ListAsync();
        Assert.Single(grants);
        Assert.Equal("Notepad", grants[0].DisplayName);
    }

    [Fact]
    public async Task RevokeSendsTheNextUseBackToUnknown()
    {
        var store = new JsonCuaApplicationGrantStore(_path);
        await store.RecordAsync("notepad.exe", "Notepad", CuaGrantDecision.Allowed);

        await store.RevokeAsync("notepad.exe");

        Assert.Equal(CuaGrantDecision.Unknown, await store.DecideAsync("notepad.exe"));
        Assert.Empty(await store.ListAsync());
    }

    [Fact]
    public async Task CorruptFileFallsBackToNoDecisions()
    {
        await File.WriteAllTextAsync(_path, "{ not json");

        var store = new JsonCuaApplicationGrantStore(_path);

        Assert.Equal(CuaGrantDecision.Unknown, await store.DecideAsync("notepad.exe"));
    }

    public void Dispose()
    {
        if (File.Exists(_path))
        {
            File.Delete(_path);
        }
    }
}
