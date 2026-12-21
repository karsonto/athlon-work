using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.CuaHelper;

/// <summary>
/// The helper's UI Automation implementation.
///
/// The host used to own <see cref="AutomationElement"/> objects directly, which made the feature
/// inseparable from the WPF process. Here the elements stay in this process and the host only ever
/// sees a capture <em>token</em> plus element ids, so an action can be replayed from a different
/// process without marshalling COM across the boundary.
/// </summary>
internal sealed class UiAutomationTree
{
    /// <summary>
    /// Captures retained for later actions. A newer capture of the same window invalidates older
    /// trees on the host side, but tokens are kept briefly so a lagging call still resolves.
    /// </summary>
    private const int RetainedTokens = 16;

    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, AutomationElement>> _captures =
        new(StringComparer.Ordinal);

    private readonly ConcurrentQueue<string> _captureOrder = new();

    private long _nextToken;

    public sealed record CaptureOutcome(
        string Token,
        string Json,
        IReadOnlyCollection<string> ElementIds,
        string ForegroundWindowTitle,
        string ForegroundProcessName,
        long ForegroundWindowHandle,
        // True when part of the tree could not be read. The rows are still usable; the flag tells the
        // caller the tree is not the whole truth, so it re-reads instead of concluding a control is
        // absent because it is missing from a partial list.
        bool Partial = false);

    public CaptureOutcome Capture(
        int maxDepth,
        int maxNodes,
        int? monitorLeft,
        int? monitorTop,
        int? monitorWidth,
        int? monitorHeight,
        int? imageWidth,
        int? imageHeight,
        long rootHandle)
    {
        var foreground = rootHandle != 0 ? new IntPtr(rootHandle) : GetForegroundWindow();
        if (foreground == IntPtr.Zero)
        {
            return Empty();
        }

        AutomationElement? root;
        try
        {
            root = AutomationElement.FromHandle(foreground);
        }
        catch (ElementNotAvailableException)
        {
            return Empty();
        }

        if (root is null)
        {
            return Empty();
        }

        var elements = new Dictionary<string, AutomationElement>(StringComparer.Ordinal);
        var nodes = new StringBuilder();
        var walker = TreeWalker.ControlViewWalker;
        var nextId = 1;
        var nodeCount = 0;
        var partial = false;

        void Visit(AutomationElement element, string? parentId, int depth)
        {
            if (depth > maxDepth || nodeCount >= maxNodes)
            {
                partial = true;
                return;
            }

            try
            {
                var current = element.Current;
                var bounds = current.BoundingRectangle;
                var include = ComputerUseUiNodeFilter.ShouldInclude(
                    isRoot: depth == 0,
                    isOffscreen: current.IsOffscreen,
                    boundsWidth: bounds.IsEmpty ? 0 : bounds.Width,
                    boundsHeight: bounds.IsEmpty ? 0 : bounds.Height,
                    monitorLeft,
                    monitorTop,
                    monitorWidth,
                    monitorHeight,
                    bounds.IsEmpty ? null : bounds.Left,
                    bounds.IsEmpty ? null : bounds.Top);

                string? id = null;
                if (include)
                {
                    id = $"ui_{nextId++}";
                    elements[id] = element;
                    if (nodeCount > 0)
                    {
                        nodes.Append(',');
                    }

                    nodes.Append('\n');
                    ComputerUseUiTreeWriter.WriteNode(
                        nodes,
                        id,
                        parentId,
                        depth,
                        current.Name,
                        NormalizeControlType(current.ControlType),
                        current.AutomationId,
                        current.IsEnabled,
                        current.IsOffscreen,
                        current.IsKeyboardFocusable,
                        bounds.IsEmpty ? null : (int)Math.Round(bounds.Left),
                        bounds.IsEmpty ? null : (int)Math.Round(bounds.Top),
                        bounds.IsEmpty ? null : (int)Math.Round(bounds.Width),
                        bounds.IsEmpty ? null : (int)Math.Round(bounds.Height),
                        monitorLeft,
                        monitorTop,
                        monitorWidth,
                        monitorHeight,
                        imageWidth,
                        imageHeight);
                    nodeCount++;
                }

                // Keep walking past filtered parents so a later included ancestor still exposes
                // its nested on-screen controls.
                var childParentId = id ?? parentId;
                var child = walker.GetFirstChild(element);
                while (child is not null && nodeCount < maxNodes)
                {
                    Visit(child, childParentId, depth + 1);
                    child = walker.GetNextSibling(child);
                }
            }
            catch (ElementNotAvailableException)
            {
                // The desktop changed mid-walk; keep whatever was collected so far, but say so.
                partial = true;
            }
        }

        Visit(root, null, 0);

        var token = $"h-ui-{Interlocked.Increment(ref _nextToken)}";
        Remember(token, elements);
        return new CaptureOutcome(
            token,
            nodeCount == 0 ? "[]" : $"[{nodes}\n]",
            elements.Keys.ToArray(),
            SafeName(root),
            ResolveProcessName(root),
            foreground.ToInt64(),
            partial);
    }

    public bool TryGetClickablePoint(string token, string elementId, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (!TryResolve(token, elementId, out var element))
        {
            return false;
        }

        try
        {
            if (element.TryGetClickablePoint(out var point))
            {
                x = (int)Math.Round(point.X);
                y = (int)Math.Round(point.Y);
                return true;
            }

            var bounds = element.Current.BoundingRectangle;
            if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0)
            {
                x = (int)Math.Round(bounds.Left + (bounds.Width / 2));
                y = (int)Math.Round(bounds.Top + (bounds.Height / 2));
                return true;
            }
        }
        catch (ElementNotAvailableException)
        {
        }

        return false;
    }

    /// <summary>
    /// Drives an element through its own pattern. Probing and invoking happen together so no
    /// time-of-check/time-of-use gap exists between "which pattern is available" and "use it".
    /// </summary>
    public ComputerUseElementActionResult TryExecuteElementAction(
        string token,
        string elementId,
        string action,
        string? key,
        int scrollDelta,
        string? text)
    {
        if (!TryResolve(token, elementId, out var element))
        {
            return ComputerUseElementActionResult.Unavailable();
        }

        var patterns = ComputerUseElementActionResolver.CandidatePatterns(action, key);
        if (patterns.Count == 0)
        {
            return ComputerUseElementActionResult.Unavailable();
        }

        if (ComputerUseElementActionResolver.IsActivationKey(key))
        {
            // Activation keys map onto the click patterns; the host already validated the key.
            patterns = ComputerUseElementActionResolver.CandidatePatterns("click", key: null);
        }

        foreach (var candidate in patterns)
        {
            var outcome = TryApplyPattern(element, candidate, scrollDelta, text);
            if (outcome is not null)
            {
                return outcome;
            }
        }

        return ComputerUseElementActionResult.Unavailable();
    }

    public bool IsElementAvailable(string token, string elementId) =>
        TryResolve(token, elementId, out var element) && IsAvailable(element);

    public bool TryGetElementBounds(
        string token,
        string elementId,
        out int x,
        out int y,
        out int width,
        out int height)
    {
        x = 0;
        y = 0;
        width = 0;
        height = 0;
        if (!TryResolve(token, elementId, out var element))
        {
            return false;
        }

        try
        {
            var bounds = element.Current.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            {
                return false;
            }

            x = (int)Math.Round(bounds.Left);
            y = (int)Math.Round(bounds.Top);
            width = (int)Math.Round(bounds.Width);
            height = (int)Math.Round(bounds.Height);
            return true;
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
    }

    /// <summary>
    /// Role, accessible name and bounds as they are right now. Name is <c>Current.Name</c>, never
    /// the value pattern, so a field the caller is about to type into stays the same target.
    /// </summary>
    public bool TryDescribeElement(string token, string elementId, out ComputerUseElementIdentity identity)
    {
        identity = new ComputerUseElementIdentity(string.Empty, string.Empty, 0, 0, 0, 0, false);
        if (!TryResolve(token, elementId, out var element))
        {
            return false;
        }

        try
        {
            var current = element.Current;
            var role = NormalizeControlType(current.ControlType);
            var name = current.Name ?? string.Empty;
            var bounds = current.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            {
                identity = new ComputerUseElementIdentity(role, name, 0, 0, 0, 0, false);
                return true;
            }

            identity = new ComputerUseElementIdentity(
                role,
                name,
                (int)Math.Round(bounds.Left),
                (int)Math.Round(bounds.Top),
                (int)Math.Round(bounds.Width),
                (int)Math.Round(bounds.Height),
                true);
            return true;
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
    }

    public bool MatchesCurrentDesktop(string? token, string? elementId, string? name)
    {
        if (!string.IsNullOrWhiteSpace(token)
            && !string.IsNullOrWhiteSpace(elementId)
            && IsElementAvailable(token!, elementId!))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        // Waits target a control that may postdate the retained capture, so look again now.
        var snapshot = Capture(8, 600, null, null, null, null, null, null, 0);
        foreach (var id in snapshot.ElementIds)
        {
            if (!TryResolve(snapshot.Token, id, out var element))
            {
                continue;
            }

            try
            {
                if (element.Current.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            catch (ElementNotAvailableException)
            {
            }
        }

        return false;
    }

    public (long Handle, string Title, string ProcessName) GetForegroundWindowIdentity()
    {
        var handle = GetForegroundWindow();
        if (handle == IntPtr.Zero)
        {
            return (0, string.Empty, string.Empty);
        }

        try
        {
            var element = AutomationElement.FromHandle(handle);
            return element is null
                ? (handle.ToInt64(), string.Empty, string.Empty)
                : (handle.ToInt64(), SafeName(element), ResolveProcessName(element));
        }
        catch (ElementNotAvailableException)
        {
            return (handle.ToInt64(), string.Empty, string.Empty);
        }
    }

    private bool TryResolve(string token, string elementId, out AutomationElement element)
    {
        element = null!;
        if (string.IsNullOrWhiteSpace(token)
            || string.IsNullOrWhiteSpace(elementId)
            || !_captures.TryGetValue(token, out var elements))
        {
            return false;
        }

        return elements.TryGetValue(elementId, out element!);
    }

    private void Remember(string token, IReadOnlyDictionary<string, AutomationElement> elements)
    {
        _captures[token] = elements;
        _captureOrder.Enqueue(token);
        while (_captureOrder.Count > RetainedTokens && _captureOrder.TryDequeue(out var stale))
        {
            _captures.TryRemove(stale, out _);
        }
    }

    private static ComputerUseElementActionResult? TryApplyPattern(
        AutomationElement element,
        ComputerUseElementPattern pattern,
        int scrollDelta,
        string? text)
    {
        switch (pattern)
        {
            case ComputerUseElementPattern.Invoke:
                if (!element.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke))
                {
                    return null;
                }

                ((InvokePattern)invoke).Invoke();
                return ComputerUseElementActionResult.Success();
            case ComputerUseElementPattern.SelectionItem:
                if (!element.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var selection))
                {
                    return null;
                }

                ((SelectionItemPattern)selection).Select();
                return ComputerUseElementActionResult.Success();
            case ComputerUseElementPattern.Toggle:
                if (!element.TryGetCurrentPattern(TogglePattern.Pattern, out var toggle))
                {
                    return null;
                }

                ((TogglePattern)toggle).Toggle();
                return ComputerUseElementActionResult.Success();
            case ComputerUseElementPattern.ExpandCollapse:
                if (!element.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out var expand))
                {
                    return null;
                }

                ((ExpandCollapsePattern)expand).Expand();
                return ComputerUseElementActionResult.Success();
            case ComputerUseElementPattern.Value:
                if (text is null || !element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
                {
                    return null;
                }

                var valuePattern = (ValuePattern)value;
                if (valuePattern.Current.IsReadOnly)
                {
                    return ComputerUseElementActionResult.ReadOnly();
                }

                valuePattern.SetValue(text);
                // Masked or validating controls accept SetValue and then rewrite the text, so read
                // the value back instead of trusting the call.
                var written = valuePattern.Current.Value;
                return string.Equals(written, text, StringComparison.Ordinal)
                    ? ComputerUseElementActionResult.Success()
                    : ComputerUseElementActionResult.WriteNotApplied(written);
            case ComputerUseElementPattern.Scroll:
                if (!element.TryGetCurrentPattern(ScrollPattern.Pattern, out var scroll))
                {
                    return null;
                }

                var scrollPattern = (ScrollPattern)scroll;
                if (scrollPattern.Current.VerticallyScrollable)
                {
                    scrollPattern.Scroll(
                        ScrollAmount.NoAmount,
                        scrollDelta >= 0 ? ScrollAmount.SmallIncrement : ScrollAmount.SmallDecrement);
                    return ComputerUseElementActionResult.Success();
                }

                if (scrollPattern.Current.HorizontallyScrollable)
                {
                    scrollPattern.Scroll(
                        scrollDelta >= 0 ? ScrollAmount.SmallIncrement : ScrollAmount.SmallDecrement,
                        ScrollAmount.NoAmount);
                    return ComputerUseElementActionResult.Success();
                }

                return null;
            case ComputerUseElementPattern.ScrollItem:
                if (!element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out var scrollItem))
                {
                    return null;
                }

                ((ScrollItemPattern)scrollItem).ScrollIntoView();
                return ComputerUseElementActionResult.Success();
            case ComputerUseElementPattern.Text:
                if (!element.TryGetCurrentPattern(TextPattern.Pattern, out var textPatternObj))
                {
                    return null;
                }

                var textPattern = (TextPattern)textPatternObj;
                if (string.IsNullOrEmpty(text))
                {
                    textPattern.DocumentRange.Select();
                    return ComputerUseElementActionResult.Success();
                }

                var found = textPattern.DocumentRange.FindText(text, backward: false, ignoreCase: true);
                if (found is null)
                {
                    return ComputerUseElementActionResult.Unavailable();
                }

                found.Select();
                return ComputerUseElementActionResult.Success();
            default:
                return null;
        }
    }

    private static bool IsAvailable(AutomationElement element)
    {
        try
        {
            _ = element.Current.ProcessId;
            return true;
        }
        catch (ElementNotAvailableException)
        {
            return false;
        }
    }

    private static string SafeName(AutomationElement element)
    {
        try
        {
            return element.Current.Name;
        }
        catch (ElementNotAvailableException)
        {
            return string.Empty;
        }
    }

    private static string NormalizeControlType(ControlType? controlType) =>
        controlType?.ProgrammaticName.Replace("ControlType.", string.Empty, StringComparison.Ordinal)
        ?? "Unknown";

    private static string ResolveProcessName(AutomationElement root)
    {
        try
        {
            var processId = root.Current.ProcessId;
            return processId > 0 ? Process.GetProcessById(processId).ProcessName : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    private static CaptureOutcome Empty() =>
        new(string.Empty, "[]", Array.Empty<string>(), string.Empty, string.Empty, 0);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
}
