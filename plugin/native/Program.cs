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
    private bool visible;

    private void Send(object message)
    {
        try { output.WriteLine(writer.Serialize(message)); }
        catch { app.Shutdown(); }
    }

    private void Hide()
    {
        if (!visible) return;
        visible = false;
        view.Window.Hide();
        view.Reset();
        Send(new {op = "dismissed"});
        idle.Start();
    }

    private void Dispatch(Frame frame)
    {
        if (frame.op == "hide") { Hide(); return; }
        if (frame.op != "open") { if (visible) view.Receive(frame); return; }
        idle.Stop();
        anchor = new Anchor();
        if (view == null)
        {
            view = new MenuView(Send, Hide);
            view.Window.Deactivated += delegate { if (!view.InForm) Hide(); };
            view.Window.SizeChanged += delegate { if (visible) anchor.Place(view.Window); };
            view.Window.Closed += delegate { app.Shutdown(); };
        }
        view.Theme(anchor.Dark);
        view.Receive(frame);
        visible = true;
        anchor.Attach(view.Window);
        view.Window.Show();
        anchor.Place(view.Window);
        if (anchor.CanFocus) view.Window.Activate();
        view.FocusInput();
    }

    private void Read()
    {
        try
        {
            var reader = new JavaScriptSerializer();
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
        app.DispatcherUnhandledException += (sender, e) => { e.Handled = true; app.Shutdown(2); };
        Thread thread = new Thread(Read) { IsBackground = true };
        thread.Start();
        return app.Run();
    }

    [STAThread]
    private static int Main()
    {
        try { Anchor.EnableDpi(); return new Program().Run(); }
        catch { return 1; }
    }
}
