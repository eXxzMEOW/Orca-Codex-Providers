using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using KeyCode = System.Windows.Input.Key;

public sealed class Frame
{
    public string op { get; set; }
    public string layout { get; set; }
    public long layoutId { get; set; }
    public string code { get; set; }
    public string message { get; set; }
    public bool editable { get; set; }
    public bool form { get; set; }
    public long viewId { get; set; }
    public long actionId { get; set; }
    public string challenge { get; set; }
    public ChatInfo info { get; set; }
    public ProviderRow[] rows { get; set; }
    public MonitorState monitor { get; set; }
}

internal sealed partial class MenuView
{
    internal readonly Window Window;
    private readonly TextBox Query, Name, Endpoint;
    private readonly PasswordBox Key;
    private readonly Button Refresh, Add, Clear, Save, Back, Dismiss;
    private readonly TextBlock Notice, Locked, Empty, QueryHint;
    private readonly StackPanel Rows, Editor;
    private readonly CheckBox SelectNew;
    private readonly ScrollViewer Scroller;
    private readonly DispatcherTimer clearMessage = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.4) };
    private readonly Action<object> send;
    private readonly Action close;
    private ProviderRow[] all = new ProviderRow[0], filtered = new ProviderRow[0];
    private int cursor = -1;
    private bool ready, editable, busy;
    private bool OnList { get { return Get<StackPanel>("Chooser").Visibility == Visibility.Visible; } }
    internal bool InForm { get { return Editor.Visibility == Visibility.Visible; } }
    private T Get<T>(string id) where T : FrameworkElement { return (T)Window.FindName(id); }
    private static void Show(UIElement control, bool show) { control.Visibility = show ? Visibility.Visible : Visibility.Collapsed; }

    // Nested ScrollViewers can retain the previous page's extent when WPF
    // switches several panels in one layout pass (including a cached result).
    private void Remeasure(FrameworkElement element)
    {
        while (element != null && element != Window)
        {
            element.InvalidateMeasure();
            element = VisualTreeHelper.GetParent(element) as FrameworkElement;
        }
    }

    internal MenuView(Action<object> writer, Action hide)
    {
        send = writer;
        close = hide;
        using (var xaml = Assembly.GetExecutingAssembly().GetManifestResourceStream("Menu.xaml"))
            Window = (Window)XamlReader.Load(xaml);
        Window.FontFamily = new FontFamily(new Uri("pack://application:,,,/"), "./fonts/#Geist, Segoe UI");
        Query = Get<TextBox>("Query"); Name = Get<TextBox>("ProviderName"); Endpoint = Get<TextBox>("Endpoint");
        Key = Get<PasswordBox>("ApiKey"); SelectNew = Get<CheckBox>("SelectNew");
        Refresh = Get<Button>("Refresh"); Add = Get<Button>("Add"); Clear = Get<Button>("Clear");
        Save = Get<Button>("Save"); Back = Get<Button>("Back"); Dismiss = Get<Button>("Dismiss");
        Rows = Get<StackPanel>("Rows"); Editor = Get<StackPanel>("Editor"); Scroller = Get<ScrollViewer>("Scroller");
        Empty = Get<TextBlock>("Empty"); Locked = Get<TextBlock>("Locked"); QueryHint = Get<TextBlock>("QueryHint");
        Notice = Get<TextBlock>("Notice");
        Theme(true);
        clearMessage.Tick += delegate { Message(null); };
        Query.TextChanged += delegate { cursor = -1; Scroller.ScrollToTop(); RenderRows(); };
        Name.TextChanged += delegate { Show(Get<TextBlock>("NameHint"), Name.Text.Length == 0); };
        Endpoint.TextChanged += delegate { Show(Get<TextBlock>("UrlHint"), Endpoint.Text.Length == 0); };
        Key.PasswordChanged += delegate {
            using (var password = Key.SecurePassword) Show(Get<TextBlock>("KeyHint"), password.Length == 0);
        };
        Clear.Click += delegate { Query.Clear(); Query.Focus(); };
        Add.Click += delegate { Page("add"); };
        Back.Click += delegate { GoBack(); };
        Dismiss.Click += delegate { close(); };
        Refresh.Click += delegate { RefreshPage(); };
        Save.Click += delegate { Submit(); };
        InitUpdates();
        InitModels();
        InitChats();
        InitLayout();
        Window.PreviewKeyDown += OnKey;
    }

    private void Message(string text, bool error = false)
    {
        clearMessage.Stop();
        var subtitle = Get<TextBlock>("Subtitle");
        bool summary = !String.IsNullOrEmpty(text) && !error && OnList && !compact;
        Show(Get<TextBlock>("DefaultName"),!summary);
        subtitle.Text = summary ? text : "Для новых чатов";
        subtitle.Foreground = Ink(summary ? "Accent" : "Muted");
        Remeasure(subtitle);
        Notice.Text = summary ? "" : text ?? "";
        Show(Notice, !String.IsNullOrEmpty(Notice.Text));
        Notice.Foreground = Ink(error ? "Problem" : "Accent");
        Remeasure(Notice);
        if (!error && !ChatRunning && !String.IsNullOrEmpty(text)) clearMessage.Start();
    }

    private void Busy(bool on)
    {
        busy = on;
        Query.IsReadOnly = on;
        Clear.IsEnabled = search.IsEnabled = settings.IsEnabled = preferences.IsEnabled = !on;
        Get<StackPanel>("CompactFooter").IsEnabled = !on;
        Get<StackPanel>("Quick").IsEnabled = !on;
        Refresh.IsEnabled = Rows.IsEnabled = Editor.IsEnabled = Save.IsEnabled = Add.IsEnabled = Back.IsEnabled = !on;
        Get<Button>("OpenUpdates").IsEnabled = Get<Button>("OpenModels").IsEnabled = !on;
        Save.Content = on ? "Сохранение…" : "Добавить";
    }

    internal void Reset()
    {
        StopUpdates();
        ResetModels();
        ShowSettings(false); Show(Get<TextBlock>("LayoutError"),false);
        searchOpen = false; ToggleGroup(null);
        AutomationProperties.SetItemStatus(search,"Поиск скрыт");
        ClearChat();
        Busy(false);
        Message(null);
        Key.Clear(); Name.Clear(); Endpoint.Clear(); SelectNew.IsChecked = false;
        all = filtered = new ProviderRow[0]; Rows.Children.Clear(); ready = editable = false;
        cursor = -1; selectedId = null; requireChoice = false;
        Get<ScrollViewer>("Viewport").ScrollToTop();
        Query.Clear(); Scroller.ScrollToTop();
    }

    private void FocusControl(Control control)
    {
        FocusManager.SetFocusedElement(Window, control);
        if (Window.IsActive) Keyboard.Focus(control);
    }

    internal void FocusInput()
    {
        if (Confirming || InActions) { FocusChat(); return; }
        if (InModels) { FocusModels(); return; }
        if (InUpdates) { FocusControl(Back); return; }
        if (OnList && compact && !searchOpen) {
            var row = Rows.Children.Cast<Button>().FirstOrDefault(b => b.IsEnabled && ((ProviderRow)b.DataContext).id == selectedId);
            FocusControl(row ?? search); return;
        }
        FocusControl(InForm ? Name : Query);
    }

    private void GoBack()
    {
        if (Confirming) {
            var previous = target;
            LeaveChat();
            if (compact && previous != null) InspectChat(previous); else Page("list");
        }
        else if (InActions) { LeaveChat(); Page("list"); }
        else if (InAccess) Page("catalog");
        else if (InCatalog) Page("models");
        else if (compact && group != null) {
            Page("list");
            FocusControl(group == "Model" ? modelGroup : manageGroup);
        }
        else Page("list");
    }

    private void Page(string page)
    {
        StopUpdates();
        bool show = page == "add", list = page == "list";
        if (target != null && page != "confirm" && page != "actions" && !list) LeaveChat();
        Get<ScrollViewer>("Viewport").ScrollToTop();
        Message(null);
        if (!show) { Key.Clear(); Name.Clear(); Endpoint.Clear(); SelectNew.IsChecked = false; }
        Get<TextBlock>("PageTitle").Text = page == "actions" ? "Действия" : page == "confirm" ? "Продолжить чат?" :
            show ? "Новый провайдер" : page == "updates" ? "Обновления" :
            page == "access" ? "Ключ для /models" : page == "catalog" ? "Каталог моделей" : "Модели";
        Show(Editor, show); Show(Save, show); Show(Get<DockPanel>("FormHeading"), !list);
        Show(Get<Grid>("ListHeading"), list);
        LayoutPage(list);
        Show(Refresh, list || page == "updates");
        Show(Get<StackPanel>("Chooser"), list);
        Show(Get<StackPanel>("Updates"), page == "updates");
        ChatPage(page);
        ModelPage(page);
        if (list) SyncSelection();
        Remeasure(Get<Grid>("Header"));
        FocusInput();
        if (InUpdates) LoadReleases();
    }

    internal void Receive(Frame frame)
    {
        if (frame.op == "layout-error") {
            if (frame.viewId == viewId && frame.layoutId == layoutId) Show(Get<TextBlock>("LayoutError"),true);
            return;
        }
        if (frame.op == "open") {
            Reset();
            viewId = frame.viewId; actionId = 0;
            ApplyLayout(frame.layout == "compact");
            Page(frame.form ? "add" : "list");
        }
        if (frame.op != null && frame.op.StartsWith("chat-", StringComparison.Ordinal)) { ReceiveChat(frame); return; }
        if (frame.monitor != null) UpdateMonitor(frame.monitor);
        if (frame.op == "monitor") return;
        // A fresh list follows the cached one on every open. Do not replace a
        // button between mouse down and mouse up when the data is identical.
        bool redraw = frame.op == "open";
        if (frame.rows != null) {
            redraw |= !ready || editable != frame.editable || all.Length != frame.rows.Length ||
                all.Where((p,i) => p.id != frame.rows[i].id || p.name != frame.rows[i].name ||
                    p.detail != frame.rows[i].detail || p.active != frame.rows[i].active || p.blocked != frame.rows[i].blocked ||
                    p.revision != frame.rows[i].revision).Any();
            bool stale = InChat && !ChatRunning && (editable != frame.editable ||
                !frame.rows.Any(p => p.id == target.id && p.revision == target.revision && p.active == target.active && !p.blocked));
            all = frame.rows; editable = frame.editable; ready = true;
            if (stale) ChatError("Провайдер изменился. Выберите его заново.");
        }
        if (redraw) RenderRows();
        if (frame.op == "list" || frame.op == "open" || InUpdates || InModels || Confirming || InActions || ChatRunning) return;
        Busy(false);
        switch (frame.op)
        {
            case "done": close(); break;
            case "refreshed": SyncSelection(); Message(frame.message); FocusInput(); break;
            case "added": Query.Clear(); Scroller.ScrollToTop(); Page("list"); Message(frame.message); break;
            case "error":
                if (!ready) { ready = true; RenderRows(); }
                Message(frame.message, true);
                if (!InForm) { FocusInput(); break; }
                if (frame.code == "url" || frame.code == "path") Endpoint.Focus();
                else if (frame.code == "protection") Key.Focus();
                else Name.Focus();
                break;
        }
    }

    private void RefreshPage()
    {
        if (busy || InForm || Confirming || InActions || asking) return;
        if (OnList && compact && group == "Model") { CheckAll(); return; }
        if (InModels) { CheckModels(); return; }
        if (InUpdates) { if (Refresh.IsEnabled) LoadReleases(); return; }
        Busy(true); Message("Обновление…"); send(new { op = "refresh" });
    }

    private void Submit()
    {
        if (busy || !InForm) return;
        string name = Name.Text.Trim(), url = Endpoint.Text.Trim();
        if (name.Length == 0) { Message("Введите название провайдера.", true); Name.Focus(); return; }
        if (all.Any(row => Fold(row.name) == Fold(name))) { Message("Такое название уже есть. Укажите другое.", true); Name.Focus(); return; }
        Uri address;
        if (!Uri.TryCreate(url, UriKind.Absolute, out address) || String.IsNullOrEmpty(address.Host) ||
            (address.Scheme != "https" && !(address.Scheme == "http" && address.IsLoopback)) ||
            !String.IsNullOrEmpty(address.UserInfo) || url.IndexOfAny(new[] {'?', '#', '@', '\\', ' '}) >= 0)
        { Message("Введите базовый HTTPS-адрес без логина, ключа и параметров.", true); Endpoint.Focus(); return; }
        string blob;
        try { using (var password = Key.SecurePassword) blob = Protect.Seal(password); }
        catch (ArgumentException) { Message("Проверьте ключ. Уберите пробелы и переносы строк.", true); Key.Focus(); return; }
        catch { Message("Windows не удалось защитить ключ. Повторите попытку.", true); return; }
        Busy(true); Message(null);
        send(new {op = "add", name = name, url = url, @sealed = blob, select = SelectNew.IsChecked == true});
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (OnList && !busy && SettingsKey(e.Key)) { e.Handled = true; return; }
        if (compact && OnList && !busy && CompactKey(e.Key)) { e.Handled = true; return; }
        if (e.Key == KeyCode.Escape) {
            if (busy) close();
            else if (InCatalog && !InAccess && modelQuery.Text.Length > 0) { modelQuery.Clear(); modelQuery.Focus(); }
            else if (!OnList) GoBack();
            else if (Get<StackPanel>("ChatActions").IsKeyboardFocusWithin) FocusControl(Query);
            else if (Query.Text.Length > 0) { Query.Clear(); Query.Focus(); }
            else close();
        }
        else if (busy) return;
        else if (Confirming || InActions) { if (!ChatKeyDown(e.Key, e.IsRepeat)) return; }
        else if (InForm) {
            if (e.Key != KeyCode.Enter || Keyboard.FocusedElement is Button) return;
            Submit();
        }
        else if (e.Key == KeyCode.F5 || (e.Key == KeyCode.R && Keyboard.Modifiers == ModifierKeys.Control)) RefreshPage();
        else if (InModels) { if (!ModelKeyDown(e.Key)) return; }
        else if (InUpdates) return;
        else if (e.Key == KeyCode.F && Keyboard.Modifiers == ModifierKeys.Control) { ShowSearch(true); }
        else if (e.IsRepeat && (e.Key == KeyCode.Enter || e.Key == KeyCode.Space) && FocusManager.GetFocusedElement(Window) is Button) { }
        else if (e.Key == KeyCode.Down || e.Key == KeyCode.Up) {
            var focused = FocusManager.GetFocusedElement(Window);
            var row = focused as Button;
            if (InChat && (focused == newTab || focused == newWindow || focused == continueChat || focused == useDefault ||
                (row != null && row.DataContext == target))) ChatKeyDown(e.Key, false);
            else { FocusControl(Query); MoveCursor(e.Key == KeyCode.Down ? 1 : -1); }
        }
        else if (e.Key == KeyCode.Enter && FocusManager.GetFocusedElement(Window) == Query && filtered.Length > 0) {
            var row = cursor >= 0 ? filtered[cursor] : filtered.FirstOrDefault(Allowed);
            if (row != null && !e.IsRepeat) {
                SelectRow(row);
                if (!compact) FocusControl(newTab.IsEnabled ? newTab : (Button)Rows.Children[Array.IndexOf(filtered,row)]);
            }
        }
        else return;
        e.Handled = true;
    }
}
