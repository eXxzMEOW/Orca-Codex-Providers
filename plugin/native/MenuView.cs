using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using KeyCode = System.Windows.Input.Key;

public sealed class Frame
{
    public string op { get; set; }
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
        Window.PreviewKeyDown += OnKey;
    }

    private void Message(string text, bool error = false)
    {
        clearMessage.Stop();
        var subtitle = Get<TextBlock>("Subtitle");
        bool summary = !String.IsNullOrEmpty(text) && !error && !InForm && !InChat;
        subtitle.Text = summary ? text : "По умолчанию для новых чатов";
        subtitle.Foreground = Ink(summary ? "Accent" : "Muted");
        Notice.Text = summary ? "" : text ?? "";
        Show(Notice, !String.IsNullOrEmpty(Notice.Text));
        Notice.Foreground = Ink(error ? "Problem" : "Accent");
        Remeasure(Notice);
        if (!error && !ChatRunning && !String.IsNullOrEmpty(text)) clearMessage.Start();
    }

    private void Busy(bool on)
    {
        busy = on;
        Refresh.IsEnabled = Rows.IsEnabled = Editor.IsEnabled = Save.IsEnabled = Add.IsEnabled = Back.IsEnabled = !on;
        Get<Button>("OpenUpdates").IsEnabled = Get<Button>("OpenModels").IsEnabled = !on;
        Save.Content = on ? "Сохранение…" : "Добавить";
    }

    internal void Reset()
    {
        StopUpdates();
        ResetModels();
        ClearChat();
        Busy(false);
        Message(null);
        Key.Clear(); Name.Clear(); Endpoint.Clear(); SelectNew.IsChecked = false;
        cursor = -1;
        Get<ScrollViewer>("Viewport").ScrollToTop();
        Query.Clear(); Scroller.ScrollToTop();
    }

    internal void FocusInput()
    {
        if (InChat) { FocusChat(); return; }
        if (InModels) { FocusModels(); return; }
        if (InUpdates) { Back.Focus(); return; }
        var box = InForm ? Name : Query;
        FocusManager.SetFocusedElement(Window, box);
        if (Window.IsActive) Keyboard.Focus(box);
    }

    private void GoBack()
    {
        if (InChat) {
            var row = target;
            bool returnToActions = Confirming;
            LeaveChat();
            if (returnToActions && row != null) InspectChat(row); else Page("list");
        }
        else if (InAccess) Page("catalog");
        else if (InCatalog) Page("models");
        else Page("list");
    }

    private void Page(string page)
    {
        StopUpdates();
        bool show = page == "add", list = page == "list";
        Get<ScrollViewer>("Viewport").ScrollToTop();
        Message(null);
        if (!show) { Key.Clear(); Name.Clear(); Endpoint.Clear(); SelectNew.IsChecked = false; }
        Get<TextBlock>("PageTitle").Text = page == "actions" ? "Выберите действие" : page == "confirm" ? "Продолжить чат?" :
            show ? "Новый провайдер" : page == "updates" ? "Обновления" :
            page == "access" ? "Ключ для /models" : page == "catalog" ? "Каталог моделей" : "Модели";
        Show(Editor, show); Show(Save, show); Show(Get<StackPanel>("FormHeading"), !list);
        Show(Get<StackPanel>("ListHeading"), list); Show(Refresh, list || page == "updates");
        Show(Get<StackPanel>("Chooser"), list); Show(Get<StackPanel>("Footer"), list);
        Show(Get<StackPanel>("Updates"), page == "updates");
        ChatPage(page);
        ModelPage(page);
        Remeasure(list ? (FrameworkElement)Get<StackPanel>("ListHeading") : Get<TextBlock>("PageTitle"));
        FocusInput();
        if (InUpdates) LoadReleases();
    }

    internal void Receive(Frame frame)
    {
        if (frame.op == "open") {
            Reset();
            viewId = frame.viewId; actionId = 0;
            all = new ProviderRow[0]; ready = false; editable = false;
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
            bool stale = InChat && !busy && target != null && (editable != frame.editable ||
                !frame.rows.Any(p => p.id == target.id && p.revision == target.revision && !p.blocked));
            all = frame.rows; editable = frame.editable; ready = true;
            if (stale) ChatError("Провайдер изменился. Выберите его заново.");
        }
        if (redraw) RenderRows();
        if (frame.op == "list" || frame.op == "open" || InUpdates || InModels || InChat) return;
        Busy(false);
        switch (frame.op)
        {
            case "done": close(); break;
            case "refreshed": Message(frame.message); FocusInput(); break;
            case "added": Query.Clear(); Scroller.ScrollToTop(); Page("list"); Message(frame.message); break;
            case "error":
                if (!ready) { ready = true; RenderRows(); }
                Message(frame.message, true);
                if (!InForm) { Query.Focus(); break; }
                if (frame.code == "url" || frame.code == "path") Endpoint.Focus();
                else if (frame.code == "protection") Key.Focus();
                else Name.Focus();
                break;
        }
    }

    private void RefreshPage()
    {
        if (busy || InForm || InChat) return;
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
        if (e.Key == KeyCode.Escape) {
            if (busy) close();
            else if (InCatalog && !InAccess && modelQuery.Text.Length > 0) { modelQuery.Clear(); modelQuery.Focus(); }
            else if (InForm || InUpdates || InModels || InChat) GoBack();
            else if (Query.Text.Length > 0) { Query.Clear(); Query.Focus(); }
            else close();
        }
        else if (busy) return;
        else if (InChat) { if (!ChatKeyDown(e.Key, e.IsRepeat)) return; }
        else if (InForm) {
            if (e.Key != KeyCode.Enter || Keyboard.FocusedElement is Button) return;
            Submit();
        }
        else if (e.Key == KeyCode.F5 || (e.Key == KeyCode.R && Keyboard.Modifiers == ModifierKeys.Control)) RefreshPage();
        else if (InModels) { if (!ModelKeyDown(e.Key)) return; }
        else if (InUpdates) return;
        else if (e.Key == KeyCode.F && Keyboard.Modifiers == ModifierKeys.Control) { Query.Focus(); Query.SelectAll(); }
        else if (e.Key == KeyCode.Down || e.Key == KeyCode.Up) { Query.Focus(); MoveCursor(e.Key == KeyCode.Down ? 1 : -1); }
        else if (e.Key == KeyCode.Enter && FocusManager.GetFocusedElement(Window) == Query && filtered.Length > 0) {
            InspectChat(filtered[cursor >= 0 ? cursor : 0]);
        }
        else return;
        e.Handled = true;
    }
}
