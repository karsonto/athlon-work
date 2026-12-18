namespace Athlon.Agent.App.Services;

/// <summary>
/// Host surface a code-block card uses to acknowledge a copy action. Resolved from the main
/// window's DataContext, so the enhancer never depends on a concrete view model.
/// </summary>
public interface ICodeBlockNoticeHost
{
    /// <summary>Shows the "copied" notice. Contract: must not throw.</summary>
    void ShowCopyNotice(string message);
}
