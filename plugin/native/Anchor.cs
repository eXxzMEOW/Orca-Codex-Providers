using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Screen = System.Windows.Forms.Screen;
using Rectangle = System.Drawing.Rectangle;

// Orca 1.4.313 gives workers a status command, but no popup or anchor rect.
// Use the client edge of Orca itself, never another application's window.
internal sealed class Anchor
{
    [StructLayout(LayoutKind.Sequential)] private struct Point { public int X,Y; }
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr hwnd, ref Point point);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr mode);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr dc, int x, int y);

    private readonly IntPtr owner;
    private readonly Rectangle work;
    private readonly double scale;
    private readonly int left, bottom;
    internal readonly bool Dark, CanFocus;

    internal static void EnableDpi()
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch (EntryPointNotFoundException) { }
    }

    private static IntPtr OrcaWindow(IntPtr foreground)
    {
        uint pid;
        GetWindowThreadProcessId(foreground, out pid);
        IntPtr main = IntPtr.Zero;
        foreach (Process process in Process.GetProcessesByName("Orca"))
        using (process)
        {
            try
            {
                if (pid == process.Id && foreground != IntPtr.Zero) return foreground;
                IntPtr handle = process.MainWindowHandle;
                if (handle != IntPtr.Zero && !IsIconic(handle)) main = handle;
            }
            catch (InvalidOperationException) { }
        }
        return main;
    }

    // Only the color of the blank bottom margin of the status bar is needed.
    private static bool IsDark(IntPtr hwnd, Rect area)
    {
        IntPtr dc = GetDC(hwnd);
        if (dc == IntPtr.Zero) return true;
        try
        {
            uint rgb = GetPixel(dc, Math.Max(1, area.Right / 2), area.Bottom - 3);
            if (rgb == 0xffffffff) return true;
            return (rgb & 255)*3 + ((rgb >> 8) & 255)*6 + ((rgb >> 16) & 255) < 1350;
        }
        finally { ReleaseDC(hwnd, dc); }
    }

    internal Anchor()
    {
        IntPtr foreground = GetForegroundWindow();
        owner = OrcaWindow(foreground);
        CanFocus = owner != IntPtr.Zero && owner == foreground;
        work = (owner == IntPtr.Zero ? Screen.PrimaryScreen : Screen.FromHandle(owner)).WorkingArea;
        scale = 1;
        try { if (owner != IntPtr.Zero) scale = Math.Max(1, GetDpiForWindow(owner)/96.0); }
        catch (EntryPointNotFoundException) { }
        Rect area;
        Point origin = new Point();
        if (owner == IntPtr.Zero || !GetClientRect(owner, out area) || !ClientToScreen(owner, ref origin))
        {
            Dark = true; left = work.Left + 2; bottom = work.Bottom - 15; return;
        }
        Dark = IsDark(owner, area);
        left = origin.X + Px(2);
        bottom = origin.Y + area.Bottom - Px(24 + 5 - 14);
        Point cursor;
        if (GetCursorPos(out cursor) && cursor.Y > origin.Y + area.Bottom - Px(32) && cursor.Y < origin.Y + area.Bottom &&
            cursor.X > origin.X + Px(155) && cursor.X < origin.X + area.Right/2)
            left = cursor.X - Px(63);
    }

    private int Px(double dip) { return (int)Math.Round(dip * scale); }

    internal void Attach(Window window)
    {
        var helper = new WindowInteropHelper(window);
        if (owner != IntPtr.Zero && helper.Owner != owner) helper.Owner = owner;
        window.ShowActivated = CanFocus;
        window.MaxHeight = work.Height / scale;
        Place(window);
    }

    internal void Place(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        Rect frame;
        if (handle == IntPtr.Zero || !GetWindowRect(handle, out frame)) return;
        int x = Math.Max(work.Left, Math.Min(left, work.Right - (frame.Right - frame.Left)));
        int y = Math.Max(work.Top, Math.Min(bottom, work.Bottom) - (frame.Bottom - frame.Top));
        if (x != frame.Left || y != frame.Top) SetWindowPos(handle, IntPtr.Zero, x, y, 0, 0, 0x0015); // no size, z-order or activation
    }
}
