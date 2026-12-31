using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal static partial class MenuTests
{
    private static MenuView menu;
    private static string images;
    private static string last;
    private static int dismissed;
    private static int checks;
    private static readonly ProviderRow[] demo = {
        new ProviderRow {id="xingchi",name="Xingchiapi",detail="api.xingchiapi.com",active=true,revision="r1"},
        new ProviderRow {id="agentrouter",name="AgentRouter",detail="agentrouter.org",revision="r2"},
        new ProviderRow {id="openai",name="OpenAI",detail="Встроенный провайдер",revision="r3"}
    };
    private static T Control<T>(string id) where T : FrameworkElement { return (T)menu.Window.FindName(id); }
    private static void Click(string id) { Control<Button>(id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }
    private static void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; }
    private static void HitButton(string id)
    {
        var button = Control<Button>(id);
        var root = (FrameworkElement)menu.Window.Content;
        var point = button.TranslatePoint(new Point(button.ActualWidth/2,button.ActualHeight/2),root);
        // InputHitTest needs a shown window. Ignore collapsed pages in the offscreen tree.
        DependencyObject hit = null;
        VisualTreeHelper.HitTest(root, visual => {
            var element = visual as UIElement;
            return element != null && (element.Visibility != Visibility.Visible || !element.IsHitTestVisible)
                ? HitTestFilterBehavior.ContinueSkipSelfAndChildren : HitTestFilterBehavior.Continue;
        }, result => {
            hit = result.VisualHit;
            return HitTestResultBehavior.Stop;
        }, new PointHitTestParameters(point));
        var node = hit;
        while (node != null && node != button) node = VisualTreeHelper.GetParent(node);
        Check(node==button && button.IsEnabled && button.ActualHeight>=28,"Pointer target " + id + " at " + point + " size " + button.RenderSize + " enabled " + button.IsEnabled + " hit " + hit);
    }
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
        if (menu.InCatalog) {
            var action = Control<Button>(menu.InAccess ? "SaveModelKey" : "CheckDetail");
            double bottom = action.TranslatePoint(new Point(0,action.ActualHeight),root).Y;
            Check(action.ActualHeight > 0 && bottom <= h-14, "Catalog actions in viewport " + id);
        }
        bool home = id.Contains("-home-");
        if (home) {
            HitButton("Settings"); HitButton("Dismiss"); HitButton("Refresh");
            if (id.StartsWith("compact-")) HitButton("ToggleSearch");
            else {
                HitButton("ChatTab"); HitButton("ChatWindow"); HitButton("ChatContinue");
                var label = Control<TextBlock>("DefaultName");
                Check(label.ActualWidth >= 24 && label.TranslatePoint(new Point(label.ActualWidth,0),Control<Button>("Refresh")).X <= 0,"Default name fits before tools");
            }
        }
        if (id.Contains("-settings-")) { HitButton("ExpandedMode"); HitButton("CompactMode"); }
        if (id.Contains("-confirm-")) { HitButton("ChatCancel"); HitButton("ChatAccept"); }
        if (id.Contains("-actions-")) { HitButton("ChatTab"); HitButton("ChatDefault"); }
        if (id.Contains("-add-")) HitButton("Save");
        if (String.IsNullOrEmpty(images)) return;
        foreach (int dpi in home ? new[] {96,120,144,192} : new[] {96}) {
            var picture = new RenderTargetBitmap((int)Math.Ceiling(w*dpi/96.0),(int)Math.Ceiling(h*dpi/96.0),dpi,dpi,PixelFormats.Pbgra32);
            picture.Render(root);
            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(picture));
            var file = id + (dpi==96 ? "" : "-"+dpi) + ".png";
            using (var output = File.Create(Path.Combine(images,file))) encoder.Save(output);
        }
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
        foreach (bool dark in new[] {true,false}) {
            menu.Theme(dark);
            menu.Receive(new Frame {op="open",layout="compact",editable=true,rows=sample});
            Click("CompactManage"); Click("CompactUpdates"); Capture("compact-updates-"+(dark ? "dark" : "light"));
            Check(menu.InUpdates && rows.Children.Count==6, "Compact updates list");
            CheckHeading(); ShortPage("compact updates"); Click("Back");
            Check(System.Windows.Input.FocusManager.GetFocusedElement(menu.Window)==Control<Button>("CompactManage"),"Return to management");
        }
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
            CatalogAccessTests(temp);
        }
        finally
        {
            Environment.SetEnvironmentVariable("LOCALAPPDATA",previous);
            if ((File.GetAttributes(temp) & FileAttributes.ReparsePoint)==0) Directory.Delete(temp,true);
        }
    }
    private static void ModelTests()
    {
        var json = new JavaScriptSerializer();
        long now = new DateTimeOffset(DateTime.Today.AddHours(12).AddMinutes(30)).ToUnixTimeMilliseconds();
        var gateway = new CatalogRow {key=new string('a',64), name="Тестовый шлюз", detail="api.example.invalid", source="http",
            count=4, names=new[] {"Sol", "main → Sol ★", "Быстрая", "Диалог"}, at=now};
        var custom = new CatalogRow {key=new string('b',64), name="Второй шлюз", detail="local.example.invalid", source="http",
            attempted=now, error="Нужен ключ для /models"};
        var builtin = new CatalogRow {key=new string('c',64), name="OpenAI", source="codex", count=12, at=now};
        var state = new MonitorState {enabled=true,minutes=10,@checked=now,rows=new[]{gateway,custom,builtin},unread=1,
            events=new[] {new CatalogChange {provider=gateway.name,at=now,added=new[]{"Sol","main → Sol ★"},
                removed=new[]{"Astro","main → Astro ★"},unread=true}}};
        Action update = () => menu.Receive(json.Deserialize<Frame>(json.Serialize(new {op="monitor",monitor=state})));
        var rows = Control<StackPanel>("ModelRows"); var query = Control<TextBox>("ModelQuery");
        var changes = Control<ItemsControl>("HistoryRows");
        var minutes = Control<TextBox>("Minutes"); var auto = Control<CheckBox>("AutoPoll");
        var password = Control<PasswordBox>("ModelKey");
        Action<int> open = i => ((Button)rows.Children[i]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Open(true); update();
        Check(Control<TextBlock>("MonitorBadge").Text.Contains("1"),"Badge on main menu"); Capture("menu-notice");
        Control<TextBox>("Query").Text="xing";
        Click("OpenModels"); Capture("changes-dark");
        Check(menu.InModels && changes.Items.Count==1 && Control<Button>("MarkRead").Visibility==Visibility.Visible,"Unread history first");
        var parts=((StackPanel)((Border)changes.Items[0]).Child).Children;
        Check(((TextBlock)parts[2]).Text.Contains("+  Sol") && ((TextBlock)parts[3]).Text.Contains("−  Astro"),"Full change lists");
        Click("MarkRead"); Check(last.Contains("models-read") && last.Contains(now.ToString()),"Only acknowledge the visible frame");
        state.unread=0; state.events[0].unread=false; update();
        Check(Control<Button>("MarkRead").Visibility==Visibility.Collapsed && changes.Items.Count==1 &&
            !((TextBlock)((StackPanel)((Border)changes.Items[0]).Child).Children[1]).Text.Contains("Новое"),"Keep history after acknowledgement");
        Click("Catalogs"); Capture("models-dark");
        Check(minutes.Text=="10" && auto.IsChecked==true && rows.Children.Count==3,"Model defaults, three sources");
        var first=rows.Children[0]; minutes.Text="1441"; auto.IsChecked=false;
        Click("ApplyPoll"); Check(Control<TextBlock>("PollNotice").Text.Contains("1440") && last.Contains("models-read"),"Bounded interval");
        state.checking=true; update();
        Check(ReferenceEquals(first, rows.Children[0]) && minutes.Text=="1441" && !auto.IsChecked.Value && !Control<Button>("CheckNow").IsEnabled,"Poll preserves controls and edits");
        minutes.Text="30"; Click("ApplyPoll");
        Check(last.Contains("models-settings") && last.Contains("false") && last.Contains("30"),"Pause and set interval");
        state.checking=false;state.enabled=false;state.minutes=30;update();
        Check((string)Control<Button>("ApplyPoll").Content=="Сохранено","Feedback on applied settings");
        minutes.Text="40";Click("ApplyPoll"); minutes.Text="50"; state.minutes=40; update();
        Check(minutes.Text=="50","Pending settings response preserves a newer edit");
        minutes.Text="30";Click("ApplyPoll");state.minutes=30;update();
        Click("CheckNow"); Check(last.Contains("models-check") && !last.Contains("key"),"Manual refresh during pause");
        open(0); Check(menu.InCatalog && last.Contains("models-detail") && last.Contains(gateway.key),"Open selected source");
        Capture("catalog-dark");
        double height=((FrameworkElement)menu.Window.Content).DesiredSize.Height;
        query.Text="БЫСТР"; update(); Capture("catalog-search");
        Check(Control<TextBlock>("ModelNames").Text=="Быстрая" && query.Text=="БЫСТР" && height==((FrameworkElement)menu.Window.Content).DesiredSize.Height,"Stable model search across frames");
        Click("CheckDetail"); Check(last.Contains("models-check") && last.Contains(gateway.key),"Only check selected catalog");
        Click("Back"); open(2); Capture("catalog-codex");
        Check(Control<TextBlock>("CatalogSource").Text.Contains("Codex") && Control<Button>("EditModelKey").Visibility==Visibility.Collapsed,"Built-in source cannot take a key");
        Click("Back"); open(1); Capture("catalog-error");
        Check(Control<TextBlock>("CatalogError").Text.Contains(custom.error),"Show safe catalog error");
        string previous=Environment.GetEnvironmentVariable("LOCALAPPDATA");
        string temp=Path.Combine(Path.GetTempPath(),"OrcaModelView-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        try {
            Environment.SetEnvironmentVariable("LOCALAPPDATA",temp);
            Click("EditModelKey"); Capture("catalog-key");
            Check(Control<TextBlock>("ModelAccessHint").Text.Contains("DPAPI"),"Standard separate credential help");
            custom.windowsKey=true; custom.name="Xingchiapi"; custom.detail="api.xingchiapi.com";
            custom.error="Ключ подключения не найден в Windows"; update(); Capture("catalog-windows-key");
            Check(Control<TextBlock>("ModelAccessHint").Text.Contains("По умолчанию") &&
                  Control<Button>("EditModelKey").Content.ToString()=="Отдельный ключ","Explain optional Windows override");
            password.Password="two parts"; Click("SaveModelKey");
            Check(menu.InAccess && Control<TextBlock>("AccessNotice").Text.Contains("пробелов") && !Catalog.HasKey(custom.key),"Reject invalid catalog key");
            string secret=Guid.NewGuid().ToString("N"); password.Password=secret; update();
            using (var value=password.SecurePassword) Check(menu.InAccess && value.Length==secret.Length,"Keep catalog key while polling");
            Click("SaveModelKey");
            using (var value=password.SecurePassword) Check(value.Length==0 && !menu.InAccess && Catalog.HasKey(custom.key),"Protect and clear separate key");
            Check(last.Contains("models-check") && last.Contains(custom.key) && !last.Contains(secret) && !last.Contains("sealed"),"No catalog credential in IPC");
            custom.error=""; update(); Capture("catalog-with-override");
            Click("EditModelKey"); Capture("catalog-windows-override");
            Check(Control<TextBlock>("ModelAccessHint").Text.Contains("задан отдельный"),"Explain return to Windows after removal");
            Click("RemoveModelKey");
            Check(menu.InAccess && Catalog.HasKey(custom.key),"Require deliberate key removal");
            Click("RemoveModelKey"); Check(!Catalog.HasKey(custom.key) && !menu.InAccess,"Remove only independent key");
            Click("EditModelKey"); password.Password=secret;
            state.rows=new[]{gateway,builtin}; update();
            using (var value=password.SecurePassword) Check(value.Length==0 && !menu.InCatalog && menu.InModels && !Directory.EnumerateFiles(temp,"*.dpapi",SearchOption.AllDirectories).Any(),"Stale catalog editor discarded safely");
            Click("Back"); Check(!menu.InModels && Control<TextBox>("Query").Text=="xing","Back to providers keeps original query");
            foreach (bool dark in new[] {true,false}) {
                menu.Theme(dark);
                menu.Receive(new Frame {op="open",layout="compact",editable=true,rows=demo,monitor=state});
                Click("CompactModels"); Click("BrowseCatalogs"); open(0); Click("EditModelKey");
                Capture("compact-access-"+(dark ? "dark" : "light"));
                Check(menu.InAccess, "Open model access in compact view"); CheckHeading(); ShortPage("compact access");
            }
        }
        finally {
            Environment.SetEnvironmentVariable("LOCALAPPDATA",previous);
            if ((File.GetAttributes(temp) & FileAttributes.ReparsePoint)==0) Directory.Delete(temp,true);
        }
        Open(true); update();
        Click("Add"); Control<TextBox>("ProviderName").Text="Черновик"; update();
        Check(menu.InForm && Control<TextBox>("ProviderName").Text=="Черновик","Background updates do not reset provider input");
        Control<TextBox>("Endpoint").Text="https://example.invalid/v1"; Click("Save"); update();
        Check(!Control<Button>("Save").IsEnabled && last.Contains("add"),"Monitor frame does not release pending provider edit");
        Open(false);state.rows=new[]{gateway,custom,builtin}; update(); Click("OpenModels"); Capture("models-light");
        Click("Changes"); Capture("changes-light");
        state.events=new CatalogChange[0]; update(); Capture("changes-empty");
        Check(changes.Items.Count==1 && changes.Items[0] is TextBlock,"First comparison explained");
        Click("Catalogs"); state.message="Не удалось сохранить настройки или историю.";
        state.rows=Enumerable.Range(0,20).Select(i => new CatalogRow {key="gateway"+i, name=new string('Я',80), source="http"}).ToArray();
        update(); Capture("models-many");
        Check(Control<ScrollViewer>("ModelScroll").ScrollableHeight>0 && Control<TextBlock>("PollNotice").Text==state.message,"Small-screen scrolling and safe error");
        Click("Back"); Click("OpenUpdates"); update();
        Check(menu.InUpdates && !menu.InModels,"Monitor does not replace updates"); Click("Back");
        foreach (var layout in new[] {"expanded","compact"}) {
            state.unread=1; state.message=""; state.rows=new[]{gateway};
            state.events=Enumerable.Range(0,30).Select(i=>new CatalogChange {provider="Provider "+i, at=now-i,
                added=Enumerable.Range(0,100).Select(j=>"model-"+j).ToArray(), removed=new[]{"old-"+i}, unread=i==0}).ToArray();
            menu.Receive(new Frame {op="open",layout=layout,editable=true,rows=demo,monitor=state});
            if (layout=="compact") { Click("CompactModels"); Click("BrowseChanges"); } else Click("OpenModels");
            Capture(layout+"-history-start");
            var scroll=(ScrollViewer)changes.Template.FindName("HistoryScroll",changes);
            var end=(Border)changes.Items[29];
            Check(changes.Items.Count==30 && scroll.ScrollableHeight>0 && end.ActualHeight==0,"Defer offscreen history layout");
            scroll.ScrollToEnd(); Capture(layout+"-history-end");
            Check(end.ActualHeight>0 && scroll.VerticalOffset>0 &&
                ((TextBlock)((StackPanel)end.Child).Children[3]).Text.Contains("old-29"),"Reach the last wrapped change");
            state.checking=true; update(); Capture(layout+"-history-poll");
            Check(((Border)changes.Items[29]).ActualHeight>0 && scroll.VerticalOffset>0,"Poll preserves history scroll");
            Click("MarkRead"); Check(last.Contains("models-read") && last.Contains(now.ToString()),"Read through displayed change only");
            state.checking=false; state.events[0].at=now+1; state.events[0].added=new[]{"new-model"}; update();
            Click("Catalogs"); Click("Changes"); Capture(layout+"-history-new");
            Check(scroll.VerticalOffset==0 && ((TextBlock)((StackPanel)((Border)changes.Items[0]).Child).Children[2]).Text.Contains("new-model"),
                "Switch back to the latest catalog diff");
            Click("MarkRead"); Check(last.Contains((now+1).ToString()),"Acknowledge new change separately");
        }
    }

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);

    private static void PopupOrderTests()
    {
        // Three real, hidden top-level windows. No activation or visible test UI.
        var options = new HwndSourceParameters("Popup order test", 1, 1) { WindowStyle = unchecked((int)0x80000000) };
        using (var other = new HwndSource(options))
        using (var client = new HwndSource(options))
        using (var popup = new HwndSource(options))
        {
            IntPtr ignored;
            Check(!Anchor.Behind(popup.Handle, IntPtr.Zero, out ignored), "No client to cover the menu");
            Check(SetWindowPos(client.Handle, other.Handle, 0, 0, 0, 0, 0x0213), "Position test client");
            for (int i = 0; i < 3; i++)
            {
                Check(SetWindowPos(popup.Handle, client.Handle, 0, 0, 0, 0, 0x0213) &&
                    Anchor.Behind(popup.Handle, client.Handle, out ignored), "Orca covers the existing popup");
                Anchor.RaiseOver(popup.Handle, client.Handle);
                Check(Anchor.Behind(client.Handle, popup.Handle, out ignored), "Reused popup above Orca");
                Check(Anchor.Behind(popup.Handle, other.Handle, out ignored), "Keep unrelated window ahead");
                Check((GetWindowLong(popup.Handle, -20) & 8) == 0, "Popup stays non-topmost");
            }
        }
    }

    private static void Run()
    {
        PopupOrderTests();
        Check(!Anchor.IsClient(50,50) && Anchor.IsClient(1920,1032),"Ignore Electron utility windows");
        foreach (int dpi in new[] {96,120,144,192})
        {
            int pad = (int)Math.Round(6.0*dpi/96);
            var work = new System.Drawing.Rectangle(-1600, -160, 1600, 860);
            foreach (int width in new[] {288,384}) {
                var bounds = Anchor.Fit(work,-2000,900,width*dpi/96,427*dpi/96,pad);
                Check(bounds.Width==width*dpi/96 && work.Contains(bounds),"DPI fit both layouts");
            }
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
        Check((string)((Button)rows.Children[0]).Tag == "selected" && Control<TextBlock>("DefaultName").Text == demo[0].name,
            "Initial target and default");
        ((Button)rows.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(dismissed == 0 && menu.InChat && last.Contains("chat-inspect") && !Control<Button>("ChatDefault").IsEnabled, "Actions for current default");
        Check(Control<StackPanel>("Chooser").Visibility == Visibility.Visible && Control<StackPanel>("ChatActions").Visibility == Visibility.Visible,
            "Expanded actions stay with search and providers");
        query.Text = "ROUTER .org";
        Check(rows.Children.Count == 1, "Search name and domain");
        Capture("menu-search");
        Check(((FrameworkElement)menu.Window.Content).DesiredSize.Height == initialHeight, "Stable search position");
        ((Button)rows.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Check(last.Contains("chat-inspect") && last.Contains("agentrouter") && last.Contains("r2"), "Selected id and revision");
        Click("ChatDefault");
        Check(menu.ChatRunning && last.Contains("chat-run") && last.Contains("default"), "Explicit default choice");
        menu.Receive(new Frame {op="chat-done", actionId=2});
        Check(dismissed == 1, "Close after verification");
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
        Check(rows.Children.Count == 3 && Control<ScrollViewer>("Scroller").ActualHeight == 3 * 31, "Full list after reopening");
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
        ModelTests();
        CompactTests();
        ExpandedTests();
        LayoutTests();
        ChatTests();
        menu.Window.Close();
    }
    [STAThread]
    public static int Main(string[] args)
    {
        images = args.Length > 0 ? args[0] : "";
        try { Run(); Console.WriteLine("Native checks passed: " + checks); return 0; }
        catch (Exception e) { Console.Error.WriteLine(e.GetType().Name + " after " + checks + " checks " + (e.GetType()==typeof(Exception) ? e.Message : "") + " at " + e.StackTrace); return 1; }
    }
}
