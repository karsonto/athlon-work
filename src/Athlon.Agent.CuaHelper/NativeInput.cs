using System.Runtime.InteropServices;

namespace Athlon.Agent.CuaHelper;

/// <summary>
/// Win32 input injection owned by the helper process.
///
/// <c>SendInput</c> needs a desktop-attached process, not specifically the UI process, so moving it
/// here keeps the host thread free while the pointer animation gate lives on the host side.
/// </summary>
internal static class NativeInput
{
    private const uint InputMouse = 0;
    private const uint InputKeyboard = 1;
    private const uint MouseMove = 0x0001;
    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;
    private const uint MouseRightDown = 0x0008;
    private const uint MouseRightUp = 0x0010;
    private const uint MouseWheel = 0x0800;
    private const uint MouseVirtualDesk = 0x4000;
    private const uint MouseAbsolute = 0x8000;
    private const uint KeyEventKeyUp = 0x0002;
    private const uint KeyEventUnicode = 0x0004;
    private const int SmXVirtualScreen = 76;
    private const int SmYVirtualScreen = 77;
    private const int SmCxVirtualScreen = 78;
    private const int SmCyVirtualScreen = 79;

    /// <summary>
    /// True for actions that move the real pointer, i.e. the ones the host may animate or veto before
    /// they land. Keyboard actions proceed without the prepare gate.
    /// </summary>
    public static bool IsPointerAction(string action) =>
        action is "click" or "double_click" or "right_click" or "scroll" or "drag"
            or "mouse_down" or "mouse_up";

    public static async Task ExecuteAsync(
        string action,
        int x,
        int y,
        int? endX,
        int? endY,
        string? text,
        string? key,
        int scrollDelta,
        int doubleClickIntervalMs,
        int dragArmDelayMs,
        int dragSteps,
        int dragStepDelayMs,
        int dragHoldDelayMs,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        switch (action)
        {
            case "click":
                MoveCursor(x, y);
                SendMouseClick(MouseLeftDown, MouseLeftUp);
                break;
            case "double_click":
                MoveCursor(x, y);
                SendMouseClick(MouseLeftDown, MouseLeftUp);
                await Task.Delay(Sanitize(doubleClickIntervalMs), cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                SendMouseClick(MouseLeftDown, MouseLeftUp);
                break;
            case "right_click":
                MoveCursor(x, y);
                SendMouseClick(MouseRightDown, MouseRightUp);
                break;
            case "type_text":
                if (text is null)
                {
                    throw new ArgumentException("type_text requires text.");
                }

                SendUnicodeText(text);
                break;
            case "key":
            case "hotkey":
                SendKeyExpression(key);
                break;
            case "scroll":
                MoveCursor(x, y);
                SendMouse(MouseWheel, unchecked((uint)scrollDelta));
                break;
            case "drag":
                if (endX is null || endY is null)
                {
                    throw new ArgumentException("drag requires endX and endY.");
                }

                await DragAsync(
                        x,
                        y,
                        endX.Value,
                        endY.Value,
                        dragArmDelayMs,
                        dragSteps,
                        dragStepDelayMs,
                        dragHoldDelayMs,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;
            case "mouse_down":
                MoveCursor(x, y);
                SendMouse(MouseLeftDown, 0);
                TrackButton(MouseLeftDown);
                break;
            case "mouse_up":
                SendMouse(MouseLeftUp, 0);
                UntrackButton(MouseLeftDown);
                break;
            case "key_down":
                foreach (var virtualKey in ParseKeyExpression(key))
                {
                    Send([KeyboardInputFor(virtualKey, 0)]);
                    TrackKey(virtualKey);
                }

                break;
            case "key_up":
                foreach (var virtualKey in ParseKeyExpression(key))
                {
                    Send([KeyboardInputFor(virtualKey, KeyEventKeyUp)]);
                    UntrackKey(virtualKey);
                }

                break;
            case "release_inputs":
                ReleaseHeldInputs();
                break;
            default:
                throw new ArgumentException($"Unsupported action '{action}'.");
        }
    }

    private static int Sanitize(int value) => Math.Max(0, value);

    private static readonly object HeldGate = new();
    private static readonly List<uint> HeldButtons = [];
    private static readonly List<ushort> HeldKeys = [];

    static NativeInput()
    {
        // A helper that dies while a button is down would leave the desktop stuck, so every exit path
        // releases what this process pressed.
        AppDomain.CurrentDomain.ProcessExit += (_, _) =>
        {
            try
            {
                ReleaseHeldInputs();
            }
            catch
            {
                // Process teardown: nothing useful left to do.
            }
        };
    }

    /// <summary>Splits a hotkey expression such as <c>CTRL+S</c> into virtual-key codes.</summary>
    private static ushort[] ParseKeyExpression(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new ArgumentException("key requires key.");
        }

        return expression
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(ParseVirtualKey)
            .ToArray();
    }

    private static void TrackButton(uint downFlag)
    {
        lock (HeldGate)
        {
            if (!HeldButtons.Contains(downFlag))
            {
                HeldButtons.Add(downFlag);
            }
        }
    }

    private static void UntrackButton(uint downFlag)
    {
        lock (HeldGate)
        {
            HeldButtons.Remove(downFlag);
        }
    }

    private static void TrackKey(ushort virtualKey)
    {
        lock (HeldGate)
        {
            if (!HeldKeys.Contains(virtualKey))
            {
                HeldKeys.Add(virtualKey);
            }
        }
    }

    private static void UntrackKey(ushort virtualKey)
    {
        lock (HeldGate)
        {
            HeldKeys.Remove(virtualKey);
        }
    }

    /// <summary>Releases everything this process left down. Best-effort on failure paths.</summary>
    /// <summary>Releases every button/key this process left down. Safe to call from Abort.</summary>
    public static void ReleaseHeldInputs()
    {
        uint[] buttons;
        ushort[] keys;
        lock (HeldGate)
        {
            buttons = HeldButtons.ToArray();
            keys = HeldKeys.ToArray();
            HeldButtons.Clear();
            HeldKeys.Clear();
        }

        try
        {
            foreach (var button in buttons)
            {
                SendMouse(button == MouseRightDown ? MouseRightUp : MouseLeftUp, 0);
            }
        }
        catch
        {
            // Preserve the caller's failure.
        }

        try
        {
            if (keys.Length > 0)
            {
                Send(keys
                    .Reverse()
                    .Select(virtualKey => KeyboardInputFor(virtualKey, KeyEventKeyUp))
                    .ToArray());
            }
        }
        catch
        {
            // Preserve the caller's failure.
        }
    }

    private static async Task DragAsync(
        int startX,
        int startY,
        int endX,
        int endY,
        int armDelayMs,
        int steps,
        int stepDelayMs,
        int holdDelayMs,
        CancellationToken cancellationToken)
    {
        MoveCursor(startX, startY);
        var mouseDown = false;
        try
        {
            SendMouse(MouseLeftDown, 0);
            mouseDown = true;
            // Let the target arm press-and-drag before movement starts.
            await Task.Delay(Sanitize(armDelayMs), cancellationToken).ConfigureAwait(false);

            var path = BuildDragPath(startX, startY, endX, endY, steps);
            foreach (var (pointX, pointY) in path)
            {
                cancellationToken.ThrowIfCancellationRequested();
                MoveCursor(pointX, pointY);
                await Task.Delay(Sanitize(stepDelayMs), cancellationToken).ConfigureAwait(false);
            }

            await Task.Delay(Sanitize(holdDelayMs), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            if (mouseDown)
            {
                TrySendMouseUp(MouseLeftUp);
            }
        }
    }

    /// <summary>Interpolated drag path, exclusive of the start point and inclusive of the end.</summary>
    private static IEnumerable<(int X, int Y)> BuildDragPath(int startX, int startY, int endX, int endY, int steps)
    {
        var count = Math.Max(1, steps);
        for (var index = 1; index <= count; index++)
        {
            var ratio = index / (double)count;
            yield return (
                (int)Math.Round(startX + ((endX - startX) * ratio)),
                (int)Math.Round(startY + ((endY - startY) * ratio)));
        }
    }

    private static void MoveCursor(int x, int y)
    {
        var left = GetSystemMetrics(SmXVirtualScreen);
        var top = GetSystemMetrics(SmYVirtualScreen);
        var width = Math.Max(1, GetSystemMetrics(SmCxVirtualScreen));
        var height = Math.Max(1, GetSystemMetrics(SmCyVirtualScreen));
        var normalizedX = (int)Math.Round((x - left) * 65535d / Math.Max(1, width - 1));
        var normalizedY = (int)Math.Round((y - top) * 65535d / Math.Max(1, height - 1));
        SendMouse(
            MouseMove | MouseAbsolute | MouseVirtualDesk,
            0,
            Math.Clamp(normalizedX, 0, 65535),
            Math.Clamp(normalizedY, 0, 65535));
    }

    private static void SendMouse(uint flags, uint mouseData, int dx = 0, int dy = 0) =>
        Send([MouseInputFor(flags, mouseData, dx, dy)]);

    private static Input MouseInputFor(uint flags, uint mouseData, int dx = 0, int dy = 0) =>
        new()
        {
            Type = InputMouse,
            Union = new InputUnion
            {
                Mouse = new MouseInput
                {
                    Dx = dx,
                    Dy = dy,
                    MouseData = mouseData,
                    Flags = flags
                }
            }
        };

    private static void SendMouseClick(uint downFlag, uint upFlag)
    {
        try
        {
            Send([MouseInputFor(downFlag, 0), MouseInputFor(upFlag, 0)]);
        }
        catch
        {
            TrySendMouseUp(upFlag);
            throw;
        }
    }

    private static void SendUnicodeText(string text)
    {
        var inputs = new List<Input>(text.Length * 2);
        foreach (var character in text)
        {
            inputs.Add(KeyboardInputFor(character, KeyEventUnicode));
            inputs.Add(KeyboardInputFor(character, KeyEventUnicode | KeyEventKeyUp));
        }

        try
        {
            Send(inputs.ToArray());
        }
        catch
        {
            try
            {
                Send(text
                    .Select(character => KeyboardInputFor(character, KeyEventUnicode | KeyEventKeyUp))
                    .ToArray());
            }
            catch
            {
                // Preserve the original SendInput error.
            }

            throw;
        }
    }

    private static void SendKeyExpression(string? expression)
    {
        if (string.IsNullOrWhiteSpace(expression))
        {
            throw new ArgumentException("key/hotkey requires key.");
        }

        var parts = expression.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var virtualKeys = parts.Select(ParseVirtualKey).ToArray();
        if (virtualKeys.Length == 0)
        {
            throw new ArgumentException("No valid key was provided.");
        }

        var inputs = new List<Input>(virtualKeys.Length * 2);
        foreach (var virtualKey in virtualKeys)
        {
            inputs.Add(KeyboardInputFor(virtualKey, 0));
        }

        for (var index = virtualKeys.Length - 1; index >= 0; index--)
        {
            inputs.Add(KeyboardInputFor(virtualKeys[index], KeyEventKeyUp));
        }

        try
        {
            Send(inputs.ToArray());
        }
        catch
        {
            // SendInput can report a partial write; release keys so Ctrl/Alt/Shift are not left down.
            TryReleaseKeys(virtualKeys);
            throw;
        }
    }

    private static ushort ParseVirtualKey(string key)
    {
        var normalized = key.Trim().ToUpperInvariant();
        if (normalized.Length == 1)
        {
            var code = VkKeyScan(normalized[0]);
            if (code != -1)
            {
                return (ushort)(code & 0xFF);
            }
        }

        return normalized switch
        {
            "CTRL" or "CONTROL" => 0x11,
            "SHIFT" => 0x10,
            "ALT" => 0x12,
            "WIN" or "WINDOWS" => 0x5B,
            "ENTER" or "RETURN" => 0x0D,
            "TAB" => 0x09,
            "ESC" or "ESCAPE" => 0x1B,
            "BACKSPACE" => 0x08,
            "DELETE" or "DEL" => 0x2E,
            "SPACE" => 0x20,
            "UP" => 0x26,
            "DOWN" => 0x28,
            "LEFT" => 0x25,
            "RIGHT" => 0x27,
            "HOME" => 0x24,
            "END" => 0x23,
            "PAGEUP" => 0x21,
            "PAGEDOWN" => 0x22,
            "F1" => 0x70,
            "F2" => 0x71,
            "F3" => 0x72,
            "F4" => 0x73,
            "F5" => 0x74,
            "F6" => 0x75,
            "F7" => 0x76,
            "F8" => 0x77,
            "F9" => 0x78,
            "F10" => 0x79,
            "F11" => 0x7A,
            "F12" => 0x7B,
            _ => throw new ArgumentException($"Unsupported key '{key}'.")
        };
    }

    private static Input KeyboardInputFor(char character, uint flags) =>
        new()
        {
            Type = InputKeyboard,
            Union = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    Scan = character,
                    Flags = flags
                }
            }
        };

    private static Input KeyboardInputFor(ushort virtualKey, uint flags) =>
        new()
        {
            Type = InputKeyboard,
            Union = new InputUnion
            {
                Keyboard = new KeyboardInput
                {
                    VirtualKey = virtualKey,
                    Flags = flags
                }
            }
        };

    private static void Send(Input[] inputs)
    {
        var sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>());
        if (sent != inputs.Length)
        {
            throw new InvalidOperationException(
                "Windows rejected the requested input. The target may be elevated or on the secure desktop.");
        }
    }

    private static void TrySendMouseUp(uint upFlag)
    {
        try
        {
            SendMouse(upFlag, 0);
        }
        catch
        {
            // Preserve the original drag failure; this is a best-effort safety release.
        }
    }

    private static void TryReleaseKeys(IReadOnlyList<ushort> virtualKeys)
    {
        try
        {
            var releases = virtualKeys
                .Reverse()
                .Select(key => KeyboardInputFor(key, KeyEventKeyUp))
                .ToArray();
            Send(releases);
        }
        catch
        {
            // Preserve the original SendInput error.
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputUnion Union;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public MouseInput Mouse;

        [FieldOffset(0)]
        public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int Dx;
        public int Dy;
        public uint MouseData;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint numberOfInputs, Input[] inputs, int sizeOfInput);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScan(char character);
}
