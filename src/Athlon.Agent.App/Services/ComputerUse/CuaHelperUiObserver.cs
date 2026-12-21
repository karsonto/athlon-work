using System.Text.Json;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.App.Services.ComputerUse;

/// <summary>
/// Host-side <c>cua/operation-prepare</c> observer: draws the activity hint and honours the pointer
/// emergency stop before the helper posts input.
///
/// Returning false refuses the operation (helper does not act). Returning true after a best-effort
/// highlight matches dsh: listeners may delay briefly but must not block forever.
/// </summary>
public sealed class CuaHelperUiObserver(
    ICuaActivityHighlighter highlighter,
    ComputerUsePointerGate pointerGate,
    AppSettings settings) : ICuaHelperObserver
{
    public void OnSubmitted(CuaHelperOperation operation)
    {
        // Informational only — prepare is the gate.
    }

    public async ValueTask<bool> OnPreparingAsync(
        CuaHelperOperation operation,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(operation.InputKind, "pointer", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (pointerGate.IsSuspended)
        {
            return false;
        }

        TryHighlight(operation);

        var lead = settings.ComputerUse.ActivityIndicatorLeadMs;
        if (lead > 0)
        {
            try
            {
                await Task.Delay(lead, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        // Re-check after the lead delay: the user may have suspended mid-wait.
        return !pointerGate.IsSuspended;
    }

    private void TryHighlight(CuaHelperOperation operation)
    {
        if (!highlighter.IsEnabled)
        {
            return;
        }

        try
        {
            using var document = JsonDocument.Parse(
                string.IsNullOrWhiteSpace(operation.PayloadJson) ? "{}" : operation.PayloadJson);
            var root = document.RootElement;
            var x = ReadInt(root, "screenX") ?? ReadInt(root, "x");
            var y = ReadInt(root, "screenY") ?? ReadInt(root, "y");
            if (x is int px && y is int py)
            {
                highlighter.HighlightPoint(px, py, operation.Method);
            }
        }
        catch (Exception)
        {
            // Highlight failures must never refuse the operation by themselves.
        }
    }

    private static int? ReadInt(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value))
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var n) ? n : null;
    }
}
