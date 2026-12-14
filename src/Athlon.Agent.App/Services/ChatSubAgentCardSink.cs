using Athlon.Agent.Core.SubAgents;

namespace Athlon.Agent.App.Services;

/// <summary>Routes a sub-agent card update to the parent session that is on screen.</summary>
public sealed class ChatSubAgentCardSink(SessionUiCache cache) : ISubAgentCardSink
{
    public void Publish(SubAgentCardUpdate update)
    {
        if (string.IsNullOrWhiteSpace(update.ParentSessionId)
            || string.IsNullOrWhiteSpace(update.ToolCallId))
        {
            return;
        }

        if (!cache.TryGet(update.ParentSessionId, out var controller) || controller is null)
        {
            return;
        }

        controller.PublishSubAgentCard(update);
    }
}
