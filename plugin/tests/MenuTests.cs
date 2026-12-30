using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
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

    private static readonly byte[] demoFile = Encoding.ASCII.GetBytes("example, not an installer");
    private static readonly byte[] demoSums = Encoding.ASCII.GetBytes(Releases.Hash(demoFile) + "  " + Releases.FileName + "\n");
    private static ReleaseAsset Asset(string tag, string name, byte[] data)
    {
        return new ReleaseAsset { name=name, size=data.Length, state="uploaded", digest="sha256:" + Releases.Hash(data),
            browser_download_url=Releases.Repository + "/releases/download/" + tag + "/" + name };
    }
    private static ReleaseInfo Release(string tag)
    {
        return new ReleaseInfo { tag_name=tag, html_url=Releases.Repository + "/releases/tag/" + tag,
            assets=new[] { Asset(tag,Releases.FileName,demoFile), Asset(tag,"SHA256SUMS",demoSums) } };
    }
    private static Task<byte[]> Json(object value)
    {
        return Task.FromResult(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(value)));
    }
    private static void Reject(Func<Task<byte[]>> body, string label)
    {
        try { body().GetAwaiter().GetResult(); }
        catch (ReleaseFailure) { Check(true,label); return; }
        throw new Exception(label);
    }
    private static void UpdateTests()
    {
        var next=Release("v3.10.1"); var other=Release("v3.9.0"); var old=Release("v2.0.1");
        var current=Release("v" + Releases.Current); var preview=Release("v4.0.0-beta.1"); preview.prerelease=true;
        var draft=Release("v4.1.0"); draft.draft=true;
        var invalid=Release("v3.0.0"); invalid.assets[0].browser_download_url="https://example.invalid/other.exe";
        var spoofed=Release("v3.1.0"); spoofed.html_url="https://example.invalid/fake";
        var all=new[] {preview,current,other,old,draft,next,invalid,spoofed,other};
        int downloads = 0;
        Releases.Request source = (url,limit,token) => {
            if (url.StartsWith("https://api.github.com/repositories/1518121922/releases?")) return Json(all);
            downloads++;
            return Task.FromResult(url.EndsWith("SHA256SUMS") ? demoSums : demoFile);
        };
        var cancel=CancellationToken.None;
        var list=Releases.List(cancel,source).Result;
        Check(list.Length==6 && downloads==0, "Public release list, unique tags, no download");
        Check(list[0].tag_name=="v3.10.1" && list[1].tag_name=="v3.9.0" && list.Count(r=>r.CanInstall)==2,"Numeric sort and compatible assets");
        Check(Releases.Fetch(list[0],cancel,source).Result.SequenceEqual(demoFile) && downloads==2,"Check both assets");
        Reject(()=>Releases.Fetch(list[2],cancel,source),"Reject unexpected download URL");
        Reject(()=>Releases.Fetch(list[3],cancel,source),"Reject current");
        Reject(()=>Releases.Fetch(list[4],cancel,source),"Reject downgrade");
        Reject(()=>Releases.Fetch(list[5],cancel,source),"Reject prerelease");
        Reject(()=>Releases.Fetch(list[0],cancel,(url,n,c)=>Json(new[] {other})),"Reject vanished release");
        Reject(()=>Releases.Fetch(list[0],cancel,(url,n,c)=>url.EndsWith(".exe") ? Task.FromResult(new byte[demoFile.Length]) : source(url,n,c)),"Reject corrupt file");
        Reject(()=>Releases.Fetch(list[0],cancel,(url,n,c)=>url.EndsWith("SHA256SUMS") ? Task.FromResult(new byte[demoSums.Length]) : source(url,n,c)),"Reject corrupt checksum");
        Check(Releases.AllowedRedirect(new Uri("https://release-assets.githubusercontent.com/file")),"Allow GitHub CDN");
        foreach (string url in new[] {"http://release-assets.githubusercontent.com/file","https://github.com.fake.invalid/file","https://objects.githubusercontent.com:8888/file","https://login@objects.githubusercontent.com/file"})
            Check(!Releases.AllowedRedirect(new Uri(url)),"Reject foreign redirect");
        int pages = 0;
        var many=Releases.List(cancel,(url,n,c)=>{pages++; return url.EndsWith("page=1") ? Json(Enumerable.Range(0,100).Select(i=>Release("v1.0." + i)).ToArray()) : Json(new[]{next});}).Result;
        Check(many.Length==101 && pages==2,"All GitHub pages");
        string hash, tmp=Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar);
        Check(Releases.Profile(Path.Combine(tmp,"plugins","local.codex-providers",new string('a',64),"native"),out hash)==tmp && hash==new string('a',64),"Bind to installed user data");
        bool refused=false;
        try { Releases.Profile(Path.Combine(tmp,"dev","native"),out hash); } catch (ReleaseFailure) { refused=true; }
        Check(refused,"Do not guess a profile");
        Open(true); menu.Download=source;
        var query=Control<TextBox>("Query"); query.Text="xing";
        Click("OpenUpdates"); Capture("updates-dark");
        Check(Control<ScrollViewer>("Viewport").ExtentHeight >= ((FrameworkElement)Control<ScrollViewer>("Viewport").Content).DesiredSize.Height,"Install button in viewport");
        var rows=Control<StackPanel>("ReleaseRows");
        Check(menu.InUpdates && rows.Children.Count==6 && Control<Button>("Install").Content.ToString().Contains("3.10.1"),"Show newest");
        ((Button)rows.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(Control<Button>("Install").Content.ToString().Contains("3.9.0"),"Choose another compatible build");
        Click("Back"); Check(query.Text=="xing" && !menu.InUpdates,"Back keeps search");
        var pending = new TaskCompletionSource<byte[]>();
        menu.Download=(url,n,c)=>pending.Task; Click("OpenUpdates"); Click("Back");
        menu.Download=(url,n,c)=>Json(new[]{old,current}); Click("OpenUpdates"); pending.SetResult(Json(new[]{next}).Result);
        Capture("updates-current");
        Check(rows.Children.Count==2 && Control<Button>("Install").Visibility==Visibility.Collapsed,"Ignore delayed response after navigation");
        menu.Download=(url,n,c)=>{throw new Exception("internal-details");}; Click("Refresh");
        Check(!Control<TextBlock>("UpdateNotice").Text.Contains("internal-details") && rows.Children.Count==0 && Control<Button>("Refresh").IsEnabled,"Safe error and retry");
        Click("Back");
        Open(false); menu.Download=source; Click("OpenUpdates"); Capture("updates-light"); Click("Back");
    }
    private static void CatalogTests()
    {
        var json = new JavaScriptSerializer();
        var models = Catalog.Parse(json.Serialize(new { default_model="a",data=new[] {new {id="a",resolved_model="Sol"}} }), null);
        Check(models.Single()=="a → Sol ★","Visible route and default");
        Check(Catalog.Parse(json.Serialize(new {models=new[]{new {slug="x",display_name="Astro"}}}), null).Single()=="x (Astro)","Alternate catalog schema");
        Check(Catalog.Parse("[]",null).Length==0,"Valid empty catalog");
        var value = Guid.NewGuid().ToString("N");
        foreach (var raw in new object[] {new {error="details",data=new object[0]}, new {has_more=true,data=new[]{"one"}},
                 new {data=new[]{value}}, new {data=new[]{"sk-"+"example"}},new {data=new[]{"bad\nname"}},new {data=new[]{new {description="not id"}}}})
        {
            bool rejected=false;
            try { Catalog.Parse(json.Serialize(raw),value); } catch (FormatException) { rejected=true; }
            Check(rejected,"Reject unsafe, partial or error catalogs");
        }
        var entry = new CatalogRequest {id="custom",endpoint="https://example.invalid/v1"};
        entry.key=Releases.Hash(Encoding.UTF8.GetBytes(entry.id + "\n" + entry.endpoint));
        Check(Catalog.Endpoint(entry).AbsolutePath=="/v1/models","Append models");
        entry.endpoint="https://other.invalid/v1"; Check(Catalog.Endpoint(entry)==null,"Check original binding");
        foreach (var endpoint in new[] {"http://outside.invalid","https://user@example.invalid","https://example.invalid/v1?key=hidden","https://example.invalid#frag"})
        {
            entry.endpoint=endpoint; entry.key=Releases.Hash(Encoding.UTF8.GetBytes(entry.id + "\n" + endpoint));
            Check(Catalog.Endpoint(entry)==null,"Unsafe URL");
        }
        foreach (var id in new[] {"agentrouter","xingchi"})
        {
            entry.id=id; entry.endpoint="https://wrong.invalid/v1";
            entry.key=Releases.Hash(Encoding.UTF8.GetBytes(id + "\n" + entry.endpoint));
            Check(Catalog.Endpoint(entry)==null,"Pinned legacy address");
        }
        string previous=Environment.GetEnvironmentVariable("LOCALAPPDATA");
        string temp=Path.Combine(Path.GetTempPath(),"OrcaCatalogTest-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try
        {
            Environment.SetEnvironmentVariable("LOCALAPPDATA",temp);
            using (var password = new System.Security.SecureString())
            {
                foreach (char c in value) password.AppendChar(c);
                Catalog.SaveKey(entry.key,password);
                Check(Catalog.HasKey(entry.key),"Per-endpoint catalog key");
                var file=Directory.GetFiles(temp,"*.dpapi",SearchOption.AllDirectories).Single();
                var encrypted=File.ReadAllBytes(file);
                Check(!Encoding.ASCII.GetString(encrypted).Contains(value),"Protected monitor key");
                var clear=ProtectedData.Unprotect(encrypted,Encoding.ASCII.GetBytes(entry.key),DataProtectionScope.CurrentUser);
                try { Check(Encoding.ASCII.GetString(clear)==value,"Monitor key bound to endpoint"); }
                finally { Array.Clear(clear,0,clear.Length); }
                Catalog.SaveKey(entry.key,password); Catalog.RemoveKey(entry.key);
                Check(!Catalog.HasKey(entry.key),"Replace and remove independent key");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("LOCALAPPDATA",previous);
            if ((File.GetAttributes(temp) & FileAttributes.ReparsePoint)==0) Directory.Delete(temp,true);
        }
    }
    private static void Run()
    {
        Check(!Anchor.IsClient(50,50) && Anchor.IsClient(1920,1032),"Ignore Electron utility windows");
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
        Check(((FrameworkElement)menu.Window.Content).DesiredSize.Height == initialHeight,"Form height cleared");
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
        UpdateTests();
        CatalogTests();
        menu.Window.Close();
    }
    [STAThread]
    public static int Main(string[] args)
    {
        images = args.Length > 0 ? args[0] : "";
        try { Run(); Console.WriteLine("Native checks passed: " + checks); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + " after " + checks + " checks at " + e.StackTrace); return 1; }
    }
}
