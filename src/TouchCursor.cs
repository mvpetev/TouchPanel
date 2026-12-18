using System.Runtime.InteropServices;

namespace TouchPanel;

// Touching the panel moves the mouse cursor to the touch point. With the mouse fence on, Windows clamps it to the
// edge of the main screen right above the panel, so the mouse "jumps" there. Windows can't be told to leave the
// cursor alone on touch, so this puts it back where the mouse left it once the finger is lifted.
//  - Real mouse movement is followed with a low-level mouse hook (the hook only watches; it never blocks input).
//  - Touch is recognised two ways: by the signature Windows puts on touch/pen-generated mouse input
//    (extra info 0xFF5157xx), and by the page reporting touch pointers (backup if the hook sees nothing).
//  - Moving the real mouse while touching cancels the restore: the mouse wins.
sealed class TouchCursor : IDisposable
{
    const int WH_MOUSE_LL = 14, WM_MOUSEMOVE = 0x0200;
    const long TouchSignatureMask = 0xFFFFFF00L, TouchSignature = 0xFF515700L;
    const int RestoreAfterMs = 250;          // quiet time after the last touch event before the cursor goes back
    const int PageTouchTimeoutMs = 5000;     // a lost "touch up" from the page can't block restores for longer

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct MSLLHOOKSTRUCT { public POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }
    delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr hMod, uint threadId);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);

    readonly HookProc proc;                  // kept in a field so the GC can't collect the delegate
    IntPtr hook;
    readonly System.Windows.Forms.Timer timer = new() { Interval = 50 };

    Point lastMouse;                         // where the real mouse last put the cursor
    bool touching;                           // a touch moved (or is moving) the cursor
    Point restoreTo;
    long lastTouchTick, pageTouchSince;
    bool pageTouchDown;
    bool loggedHook, loggedPage;

    /// <summary>The panel screen's bounds (empty when the panel is hidden): touch-clamped positions sit just above it.</summary>
    public Func<Rectangle> PanelScreen = () => Rectangle.Empty;
    public bool Enabled = true;

    public TouchCursor()
    {
        proc = Hook;
        hook = SetWindowsHookEx(WH_MOUSE_LL, proc, GetModuleHandle(null), 0);
        if (hook == IntPtr.Zero) Program.Log("TouchCursor: mouse hook failed, error " + Marshal.GetLastWin32Error());
        if (GetCursorPos(out var p)) lastMouse = new Point(p.X, p.Y);
        timer.Tick += (_, _) => Tick();
        timer.Start();
    }

    IntPtr Hook(int code, IntPtr w, IntPtr l)
    {
        if (code >= 0)
        {
            var s = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(l);
            if (((long)s.dwExtraInfo & TouchSignatureMask) == TouchSignature)
            {
                if (!loggedHook) { loggedHook = true; Program.Log("TouchCursor: touch seen by the mouse hook"); }
                OnTouch();
            }
            else if ((int)w == WM_MOUSEMOVE)
            {
                touching = false;             // the real mouse moved: leave the cursor where it goes
                lastMouse = new Point(s.pt.X, s.pt.Y);
            }
        }
        return CallNextHookEx(hook, code, w, l);
    }

    /// <summary>From the page: a touch pointer went down (true) or the last one came up (false).</summary>
    public void PageTouch(bool down)
    {
        if (!loggedPage && down) { loggedPage = true; Program.Log("TouchCursor: touch reported by the page"); }
        pageTouchDown = down;
        if (down) pageTouchSince = Environment.TickCount64;
        OnTouch();
    }

    void OnTouch()
    {
        if (!Enabled) return;
        if (!touching) { touching = true; restoreTo = lastMouse; }
        lastTouchTick = Environment.TickCount64;
    }

    void Tick()
    {
        long now = Environment.TickCount64;
        if (!GetCursorPos(out var c)) return;
        var cur = new Point(c.X, c.Y);
        if (!touching)
        {
            // Something other than the mouse moved the cursor (a game re-centring it, a program): take that as the
            // new home, unless a touch just happened or the cursor sits on the touch-clamp line above the panel.
            if (cur != lastMouse && now - lastTouchTick > 1500 && !OnClampLine(cur)) lastMouse = cur;
            return;
        }
        if (pageTouchDown && now - pageTouchSince < PageTouchTimeoutMs) return;      // finger still down
        if (now - lastTouchTick < RestoreAfterMs) return;
        touching = false; pageTouchDown = false;
        if (cur != restoreTo) SetCursorPos(restoreTo.X, restoreTo.Y);
    }

    // Touch on the panel (below the main screen) is clamped to the bottom row of the fence, within the panel's width.
    bool OnClampLine(Point p)
    {
        var ps = PanelScreen();
        return !ps.IsEmpty && p.Y == ps.Top - 1 && p.X >= ps.Left && p.X < ps.Right;
    }

    public void Dispose()
    {
        timer.Stop(); timer.Dispose();
        if (hook != IntPtr.Zero) { UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
    }
}
