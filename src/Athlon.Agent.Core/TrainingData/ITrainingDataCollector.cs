using Athlon.Agent.Core.Events;

namespace Athlon.Agent.Core.TrainingData;

/// <summary>
/// 训练数据采集器接口。由 AgentRuntime / UI 在关键点位旁路调用；失败不得影响主路径。
/// </summary>
public interface ITrainingDataCollector
{
    /// <summary>
    /// 保存一轮对话回合的轨迹（纠错 / DPO / reward）。默认按 Completed 处理。
    /// </summary>
    Task RecordTurnAsync(AgentSession session, CancellationToken cancellationToken = default) =>
        RecordTurnAsync(session, TurnOutcomeKind.Completed, cancellationToken);

    /// <summary>
    /// 保存一轮对话回合，并附带 turn outcome（cancelled / failed / max_tool_rounds 写负向 reward）。
    /// </summary>
    Task RecordTurnAsync(
        AgentSession session,
        TurnOutcomeKind outcome,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// 保存完整会话为一条 SFT 样本（会话结束/切换时调用；内部去重）。
    /// </summary>
    Task RecordSessionAsync(AgentSession session, int totalTokens, CancellationToken cancellationToken = default);

    /// <summary>
    /// 记录显式人类反馈（赞踩等）。
    /// </summary>
    Task RecordFeedbackAsync(TrainingFeedbackSample feedback, CancellationToken cancellationToken = default);
}
