using System.ComponentModel;
using System.Runtime.InteropServices;

namespace WalkieTalkie;

/// <summary>
/// Global low-level keyboard hook: watches the talk key (hold) and the buzz key (press)
/// in any application, and swallows them so they don't also type into the active app.
/// </summary>
sealed class PushToTalkHook : IDisposable
{
    const int WH_KEYBOARD_LL = 13;
    const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;

    delegate IntPtr LowLevelKeyboardProc(int nCode, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")]
    static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")]
    static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string? lpModuleName);

    readonly LowLevelKeyboardProc proc; // keep a reference so the GC doesn't collect it
    IntPtr hook;
    bool talkDown, buzzDown;

    public volatile Keys TalkKey;
    public volatile Keys BuzzKey;
    /// <summary>While true, keys pass through untouched (e.g. while the settings window is open).</summary>
    public volatile bool Suspended;

    public event Action? TalkPressed;
    public event Action? TalkReleased;
    public event Action? BuzzPressed;

    public PushToTalkHook(Keys talk, Keys buzz)
    {
        TalkKey = talk;
        BuzzKey = buzz;
        proc = Callback;
        hook = SetWindowsHookEx(WH_KEYBOARD_LL, proc, GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
    }

    IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && !Suspended)
        {
            var k = (Keys)Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam).vkCode;
            int msg = (int)wParam;
            bool isDown = msg is WM_KEYDOWN or WM_SYSKEYDOWN;
            bool isUp = msg is WM_KEYUP or WM_SYSKEYUP;

            if (k == TalkKey)
            {
                if (isDown && !talkDown) { talkDown = true; TalkPressed?.Invoke(); } // ignore auto-repeat
                if (isUp && talkDown) { talkDown = false; TalkReleased?.Invoke(); }
                return 1;
            }
            if (BuzzKey != Keys.None && k == BuzzKey)
            {
                if (isDown && !buzzDown) { buzzDown = true; BuzzPressed?.Invoke(); }
                if (isUp) buzzDown = false;
                return 1;
            }
        }
        else if (nCode >= 0 && Suspended && talkDown)
        {
            // Settings opened while holding the key: make sure we stop transmitting.
            talkDown = false;
            TalkReleased?.Invoke();
        }
        return CallNextHookEx(hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
    }
}
