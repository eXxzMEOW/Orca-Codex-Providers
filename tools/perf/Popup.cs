// Replaces only the entry point in a disposable build. Keep WPF off the user's desktop.
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

internal static class Popup
{
    private static MenuView menu;
    private static StreamWriter output;
    private static JavaScriptSerializer json;
    private static bool compact;
    private static void Send(object frame) { output.WriteLine(json.Serialize(frame)); }
    private static T Get<T>(string name) { return (T)menu.Window.FindName(name); }
    private static void Click(Button b)
    {
        if (!b.IsEnabled || !b.IsVisible) throw new InvalidOperationException(b.Name);
        b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
    private static void Handle(Frame f)
    {
        switch (f.op) {
            case "open":
                compact = f.layout == "compact";
                if (menu == null) {
                    menu = new MenuView(Send, () => {});
                    menu.Window.ShowActivated = false;
                    menu.Window.Left = menu.Window.Top = -16000;
                }
                menu.Theme(true); menu.Receive(f); menu.Window.Show(); menu.FocusInput(); break;
            case "select": Click((Button)Get<StackPanel>("Rows").Children[0]); break;
            case "hide":
                menu.Window.Hide(); menu.Reset(); Send(new {op="dismissed",f.viewId}); break;
            case "models":
                if (compact) {
                    Click(Get<Button>("Back")); Click(Get<Button>("CompactModels")); Click(Get<Button>("BrowseCatalogs"));
                } else Click(Get<Button>("OpenModels"));
                break;
            case "changes": Click(Get<Button>("Changes")); break;
            case "catalogs": Click(Get<Button>("Catalogs")); break;
            case "detail": Click((Button)Get<StackPanel>("ModelRows").Children[0]); break;
            case "ping": break;
            default: menu.Receive(f); break;
        }
        menu.Window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() => {
            menu.Window.UpdateLayout();
            var p = Process.GetCurrentProcess();
            var changes = Get<ItemsControl>("HistoryRows");
            Send(new {op="ack", id=f.op, enabled=Get<Button>("ChatTab").IsEnabled,
                detail=Get<TextBlock>("ModelNames").Text.Contains("model-0"),
                count=changes != null && changes.IsVisible ? changes.Items.Count : Get<StackPanel>("ModelRows").Children.Count,
                cpu=p.TotalProcessorTime.TotalMilliseconds, peak=p.PeakWorkingSet64/1048576.0});
        }));
    }
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--models") return Catalog.Run();
        Anchor.EnableDpi();
        var app = new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        output = new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false)) { AutoFlush=true };
        json = new JavaScriptSerializer();
        app.DispatcherUnhandledException += (s,e) => {
            e.Handled=true; Send(new {op="failure", message=e.Exception.ToString()}); app.Shutdown(2);
        };
        new Thread(() => {
            var reader = new JavaScriptSerializer {MaxJsonLength=16*1024*1024};
            using (var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8)) {
                string line;
                while ((line=input.ReadLine()) != null)
                    app.Dispatcher.BeginInvoke(new Action<Frame>(Handle), reader.Deserialize<Frame>(line));
            }
            app.Dispatcher.BeginInvoke(new Action(() => app.Shutdown()));
        }) { IsBackground=true }.Start();
        return app.Run();
    }
}
