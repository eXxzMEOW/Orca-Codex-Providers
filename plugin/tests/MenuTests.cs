using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static class MenuTests
{
    private static MenuView menu;
    private static string images;
    private static string last;
    private static int dismissed;
    private static int checks;
    private static readonly ProviderRow[] demo = {
        new ProviderRow {id="xingchi",name="Xingchiapi",detail="api.xingchiapi.com",active=true},
        new ProviderRow {id="agentrouter",name="AgentRouter",detail="agentrouter.org"},
        new ProviderRow {id="openai",name="OpenAI",detail="Встроенный провайдер"}
    };
    private static T Control<T>(string id) where T : FrameworkElement { return (T)menu.Window.FindName(id); }
    private static void Click(string id) { Control<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
    private static void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; }
    private static void Capture(string id)
    {
        var root = (FrameworkElement)menu.Window.Content;
        for (int pass=0; pass<3; pass++)
        {
            root.InvalidateMeasure();
            root.Measure(new Size(menu.Window.Width, Double.PositiveInfinity));
            root.Arrange(new Rect(0,0,menu.Window.Width,root.DesiredSize.Height));
            root.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(new Action(() => {}), DispatcherPriority.ApplicationIdle);
        }
        int w = (int)menu.Window.Width, h = (int)Math.Ceiling(root.DesiredSize.Height);
        Check(w > 250 && h > 80 && h < 540, "Layout " + id);
        if (String.IsNullOrEmpty(images)) return;
        var picture = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        picture.Render(root);
        PngBitmapEncoder encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using (var output = File.Create(Path.Combine(images, id + ".png"))) encoder.Save(output);
    }
    private static void Open(bool dark)
    {
        menu.Theme(dark);
        menu.Receive(new Frame { op="open", editable=true, rows=demo });
    }
    private static void Run()
    {
        foreach (int dpi in new[] {96,120,144,192})
        {
            int pad = (int)Math.Round(6.0*dpi/96);
            var work = new System.Drawing.Rectangle(-1600, -160, 1600, 860);
            var area = Anchor.Fit(work, -2000, 900, 340*dpi/96, 450*dpi/96, pad);
            Check(area.Bottom == work.Bottom-pad && area.Left == work.Left+pad, "Taskbar and left edge");
            area = Anchor.Fit(work, -10, -200, 400, 100, pad);
            Check(area.Top == work.Top+pad && area.Right == work.Right-pad, "Taskbar top and right");
            area = Anchor.Fit(work, -100, 100, 2000, 1200, pad);
            Check(area.Height == work.Height-2*pad && area.Width == work.Width-2*pad && work.Contains(area), "Fit small work area");
        }
        menu = new MenuView(obj => last = new JavaScriptSerializer().Serialize(obj), () => dismissed++);
        var query = Control<TextBox>("Query");
        var rows = Control<StackPanel>("Rows");
        var name = Control<TextBox>("ProviderName");
        var endpoint = Control<TextBox>("Endpoint");
        var key = Control<PasswordBox>("ApiKey");
        Open(true);
        Capture("menu-dark");
        double initialHeight = ((FrameworkElement)menu.Window.Content).DesiredSize.Height;
        var oldButton = rows.Children[0];
        menu.Receive(new Frame {op="list", editable=true, rows=demo});
        Check(ReferenceEquals(oldButton, rows.Children[0]), "Keep focus on identical refresh");
        Check(rows.Children.Count == 3, "All providers");
        Check((string)((Button)rows.Children[0]).Tag == "active", "Active marker");
        ((Button)rows.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(dismissed == 1 && last == null, "Repeated click");
        query.Text = "ROUTER .org";
        Check(rows.Children.Count == 1, "Search name and domain");
        Capture("menu-search");
        Check(((FrameworkElement)menu.Window.Content).DesiredSize.Height == initialHeight, "Stable search position");
        ((Button)rows.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(last.Contains("choose") && last.Contains("agentrouter"), "Selected id");
        menu.Receive(new Frame {op="done"});
        Check(dismissed == 2, "Close after verification");
        Open(true);
        query.Text = "missing";
        Check(rows.Children.Count == 0 && Control<TextBlock>("Empty").Visibility == Visibility.Visible, "Empty result");
        Capture("menu-empty");
        Check(((FrameworkElement)menu.Window.Content).DesiredSize.Height == initialHeight, "Stable no results");
        Click("Clear");
        Check(rows.Children.Count == 3, "Clear search");
        query.Text = "xing";
        Click("Refresh");
        Check(last.Contains("refresh"), "Refresh event");
        menu.Receive(new Frame {op="refreshed", editable=true, rows=demo, message="Список обновлён"});
        Check(rows.Children.Count == 1 && query.Text == "xing", "Keep filter on reload");
        Capture("menu-reloaded");
        Check(((FrameworkElement)menu.Window.Content).DesiredSize.Height == initialHeight, "Stable refresh");
        Click("Add");
        Check(menu.InForm, "Open form");
        Capture("form-dark");
        var card = (FrameworkElement)menu.Window.Content;
        card.Measure(new Size(menu.Window.Width,230));
        card.Arrange(new Rect(0,0,menu.Window.Width,230));
        card.UpdateLayout();
        Check(Control<ScrollViewer>("Viewport").ScrollableHeight > 0, "Scroll form above taskbar on short displays");
        Click("Save");
        Check(Control<TextBlock>("Notice").Visibility == Visibility.Visible, "Missing name");
        name.Text = "Xingchiapi";
        Click("Save");
        Check(Control<TextBlock>("Notice").Text.Contains("уже"), "Duplicate");
        name.Text = "Пробный";
        endpoint.Text = "http://example.invalid";
        Click("Save");
        Check(Control<TextBlock>("Notice").Text.Contains("HTTPS"), "Disallow remote http");
        Capture("form-error");
        endpoint.Text = "https://example.invalid/v1";
        key.Password = "bad input";
        Click("Save");
        Check(Control<TextBlock>("Notice").Text.Contains("пробелы"), "Invalid key");
        string sentinel = Guid.NewGuid().ToString("N");
        key.Password = sentinel;
        menu.Receive(new Frame {op="list", editable=true, rows=demo});
        Check(menu.InForm && name.Text == "Пробный" && endpoint.Text.EndsWith("/v1"), "Keep form on reload");
        Click("Save");
        Check(!last.Contains(sentinel) && last.Contains("sealed") && !last.Contains("password"), "No plaintext in messages");
        var msg = new JavaScriptSerializer().Deserialize<System.Collections.Generic.Dictionary<string,object>>(last);
        Check(!(bool)msg["select"], "Do not select by default");
        byte[] blob = Convert.FromBase64String((string)msg["sealed"]);
        byte[] clear = ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser);
        try { Check(clear.SequenceEqual(System.Text.Encoding.ASCII.GetBytes(sentinel)), "DPAPI roundtrip"); }
        finally { Array.Clear(clear,0,clear.Length); }
        menu.Receive(new Frame {op="added", editable=true, rows=demo, message="Провайдер добавлен"});
        using (var value = key.SecurePassword) Check(value.Length == 0 && !menu.InForm && query.Text == "", "Clear on save");
        Open(false);
        Capture("menu-light");
        Check(rows.Children.Count == 3 && Control<ScrollViewer>("Scroller").ActualHeight >= 143, "Full list after reopening");
        Click("Add");
        Capture("form-light");
        key.Password = sentinel;
        Click("Back");
        using (var value = key.SecurePassword) Check(value.Length == 0, "Clear on back");
        var many = Enumerable.Range(0,30).Select(i => new ProviderRow {id="example"+i, name="Провайдер " + i,detail="api.example.invalid"}).ToArray();
        many[0].name = new string('Я',90);
        menu.Receive(new Frame {op="list",editable=true,rows=many});
        Capture("menu-many");
        Check(rows.Children.Count == 30 && Control<ScrollViewer>("Scroller").ScrollableHeight > 0, "Scrollable");
        query.Text = "ПРОВАЙДЕР 29";
        Check(rows.Children.Count == 1, "Cyrillic search");
        menu.Receive(new Frame {op="open", editable=false, rows=demo});
        Check(!rows.Children[1].IsEnabled, "Read-only");
        Capture("menu-locked");
        menu.Receive(new Frame {op="open"});
        menu.Receive(new Frame {op="error", message="Не удалось получить список Codex. Повторите обновление."});
        Capture("menu-unavailable");
        Check(Control<Button>("Refresh").IsEnabled, "Allow retry");
        menu.Window.Close();
    }
    [STAThread]
    public static int Main(string[] args)
    {
        images = args.Length > 0 ? args[0] : "";
        try { Run(); Console.WriteLine("Native checks passed: " + checks); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + " at " + e.StackTrace); return 1; }
    }
}
