using Athlon.Agent.Infrastructure.Ssh;
using Renci.SshNet.Common;
using Xunit;

namespace Athlon.Agent.Tests;

public sealed class SshWorkspaceClientReconnectTests
{
    [Fact]
    public void IsDisconnectException_RecognizesDroppedSshSessions()
    {
        Assert.True(SshWorkspaceClient.IsDisconnectException(new InvalidOperationException("SSH not connected")));
        Assert.True(SshWorkspaceClient.IsDisconnectException(new SshConnectionException("connection lost")));
        Assert.True(SshWorkspaceClient.IsDisconnectException(
            new InvalidOperationException("wrapper", new ObjectDisposedException("SshClient"))));
        Assert.False(SshWorkspaceClient.IsDisconnectException(new InvalidOperationException("Outside workspace")));
    }
}
