using System;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Threading;

internal sealed class Program
{
    private readonly Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
    private readonly DispatcherTimer idle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(45) };
    private readonly JavaScriptSerializer writer = new JavaScriptSerializer();
    private readonly StreamWriter output = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
    private MenuView view;
    private Anchor anchor;
    private long viewId;
    private bool statusClickPending;
    private bool visible, placementQueued;

    private void QueuePlacement()
    {
        // SizeChanged runs before the native HWND has its new bounds. During
        // a page change GetWindowRect still reports the previous page's size.
        if (!visible || placementQueued) return;
        placementQueued = true;
        app.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => {
            placementQueued = false;
            if (visible) anchor.Place(view.Window);
        }));
    }

    private void Send(object message)
    {
        try { output.WriteLine(writer.Serialize(message)); }
        catch { app.Shutdown(); }
    }

    private void Hide(bool statusClick = false)
    {
        if (!visible) return;
        visible = false;
        view.Window.Hide();
        view.Reset();
        Send(new {op = "dismissed", viewId, statusClick});
        idle.Start();
    }

    private void Dispatch(Frame frame)
    {
        if (frame.op == "toggle") {
            if (!visible || frame.viewId != viewId) return;
            var current = new Anchor();
            if (statusClickPending || !current.Covers(view.Window)) { Hide(); return; }
            // The worker still sees an open menu. Restore the existing page,
            // including any edits, without replaying an open/reset frame.
            anchor = current;
            anchor.Present(view.Window);
            QueuePlacement();
            return;
        }
        if (frame.op != "open") { if (visible) view.Receive(frame); return; }
        idle.Stop();
        viewId = frame.viewId;
        statusClickPending = false;
        anchor = new Anchor();
        if (view == null)
        {
            view = new MenuView(Send, () => Hide());
            view.Window.Deactivated += delegate {
                // Creating or moving the new tab can itself focus the Orca window.
                if (!visible || view.InForm || view.InAccess || view.ChatRunning) return;
                // Finish Windows' activation change before hiding the popup.
                // A delayed event from a previous opening must not hide a new one.
                var opened = anchor;
                statusClickPending = opened.OverStatusBar();
                app.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => {
                    if (opened != anchor) return;
                    if (visible && !view.Window.IsActive && !view.InForm && !view.InAccess && !view.ChatRunning) Hide(statusClickPending);
                    statusClickPending = false;
                }));
            };
            view.Window.SizeChanged += delegate { QueuePlacement(); };
            view.Window.DpiChanged += delegate { QueuePlacement(); };
            view.Window.SourceInitialized += delegate {
                var source = (System.Windows.Interop.HwndSource)PresentationSource.FromVisual(view.Window);
                if (source != null) source.AddHook(OnWindowMessage);
            };
            view.Window.Closed += delegate { app.Shutdown(); };
        }
        view.Theme(anchor.Dark);
        view.Receive(frame);
        visible = true;
        anchor.Present(view.Window);
        QueuePlacement();
        view.FocusInput();
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr w, IntPtr l, ref bool handled)
    {
        // WM_SETTINGCHANGE, WM_DISPLAYCHANGE and WM_SIZE.
        if (message == 0x001A || message == 0x007E || message == 5) QueuePlacement();
        return IntPtr.Zero;
    }

    private void Read()
    {
        try
        {
            var reader = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
            using (var stream = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false)))
            {
                string line;
                while ((line = stream.ReadLine()) != null)
                {
                    Frame frame = reader.Deserialize<Frame>(line);
                    app.Dispatcher.BeginInvoke(new Action<Frame>(Dispatch), frame);
                }
            }
        }
        catch { /* a closed worker ends the native popup */ }
        app.Dispatcher.BeginInvoke(new Action(() => app.Shutdown()));
    }

    private int Run()
    {
        idle.Tick += delegate { app.Shutdown(); };
        idle.Start();
        app.DispatcherUnhandledException += (sender, e) => { e.Handled = true; app.Shutdown(2); };
        Thread thread = new Thread(Read) { IsBackground = true };
        thread.Start();
        return app.Run();
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--models") return Catalog.Run();
        if (args.Length != 0) return 1;
        try { Anchor.EnableDpi(); return new Program().Run(); }
        catch { return 1; }
    }
}
