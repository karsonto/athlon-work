namespace Athlon.Agent.App.Services;

/// <summary>
/// Shell-level recoverable error surface (slim banner + optional Resume).
/// </summary>
public interface IShellErrorPresenter
{
    void Show(string message, Func<Task>? retry = null);

    void Show(Exception exception, Func<Task>? retry = null);

    void Dismiss();
}
