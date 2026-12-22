using System;
using System.Runtime.InteropServices;

namespace XIVGolf.Rendering;

/// <summary>
/// Reads mouse buttons / keys straight from Windows. Needed for clicks on the game world: Dalamud only passes mouse
/// buttons to ImGui while the cursor is over an ImGui window, so ImGui never sees a click on the scenery.
/// Read-only: nothing is sent or blocked.
/// </summary>
internal static class NativeInput
{
    public const int VkLeftButton = 0x01;
    public const int VkRightButton = 0x02;
    public const int VkShift = 0x10;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hWnd, out uint processId);

    public static bool IsDown(int virtualKey) => (GetAsyncKeyState(virtualKey) & 0x8000) != 0;

    /// <summary>The game window (this process) is the active window, so a click is meant for it.</summary>
    public static bool GameHasFocus()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == nint.Zero)
            return false;
        GetWindowThreadProcessId(hwnd, out var pid);
        return pid == (uint)Environment.ProcessId;
    }
}
