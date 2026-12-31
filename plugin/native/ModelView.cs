using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using KeyCode = System.Windows.Input.Key;

public sealed class MonitorState
{
    public bool enabled { get; set; }
    public int minutes { get; set; }
    public long @checked { get; set; }
    public bool checking { get; set; }
    public int unread { get; set; }
    public string message { get; set; }
    public CatalogRow[] rows { get; set; }
    public CatalogChange[] events { get; set; }
}

public sealed class CatalogRow
{
    public string key { get; set; }
    public string name { get; set; }
    public string detail { get; set; }
    public string source { get; set; }
    public bool windowsKey { get; set; }
    public long at { get; set; }
    public long attempted { get; set; }
    public string error { get; set; }
    public int count { get; set; }
    public string[] names { get; set; }
}

public sealed class CatalogChange
{
    public long at { get; set; }
    public string provider { get; set; }
    public string[] added { get; set; }
    public string[] removed { get; set; }
    public bool unread { get; set; }
}

internal sealed partial class MenuView
{
    private MonitorState monitor;
    private StackPanel modelRows;
    private ItemsControl historyRows;
    private ScrollViewer modelScroll;
    private TextBox minutes, modelQuery;
    private PasswordBox modelKey;
    private CheckBox autoPoll;
    private string catalogId, inputError;
    private bool history, confirmRemoval;
    private int pendingMinutes;
    private CatalogRow CurrentCatalog { get { return monitor == null ? null : monitor.rows.FirstOrDefault(row => row.key == catalogId); } }
    internal bool InCatalog { get { return Get<StackPanel>("CatalogDetail").Visibility == Visibility.Visible; } }
    internal bool InAccess { get { return InCatalog && Get<StackPanel>("ModelAccess").Visibility == Visibility.Visible; } }
    internal bool InModels { get { return InCatalog || Get<StackPanel>("Models").Visibility == Visibility.Visible; } }

    private void InitModels()
    {
        modelRows = Get<StackPanel>("ModelRows"); modelScroll = Get<ScrollViewer>("ModelScroll");
        historyRows = Get<ItemsControl>("HistoryRows");
        autoPoll = Get<CheckBox>("AutoPoll"); minutes = Get<TextBox>("Minutes");
        modelQuery = Get<TextBox>("ModelQuery"); modelKey = Get<PasswordBox>("ModelKey");
        Get<Button>("OpenModels").Click += delegate { OpenModels(monitor != null && monitor.unread > 0); };
        Get<Button>("Catalogs").Click += delegate { SwitchTab(false); };
        Get<Button>("Changes").Click += delegate { SwitchTab(true); };
        Get<Button>("MarkRead").Click += delegate {
            if (monitor != null && monitor.unread > 0)
                send(new { op = "models-read", through = monitor.events.Max(item => item.at) });
        };
        Get<Button>("ApplyPoll").Click += delegate { ApplySettings(); };
        minutes.TextChanged += delegate { SettingsEdited(); };
        autoPoll.Click += delegate { SettingsEdited(); };
        Get<Button>("CheckNow").Click += delegate { CheckModels(); };
        Get<Button>("CheckDetail").Click += delegate { CheckModels(); };
        modelQuery.TextChanged += delegate { Get<ScrollViewer>("NameScroll").ScrollToTop(); FilterModels(); };
        Get<Button>("EditModelKey").Click += delegate { if (CurrentCatalog != null && CurrentCatalog.source == "http") Page("access"); };
        Get<Button>("SaveModelKey").Click += delegate { ChangeAccess(false); };
        Get<Button>("RemoveModelKey").Click += delegate { ChangeAccess(true); };
        modelKey.PasswordChanged += delegate { ResetRemoval(); };
    }

    private void OpenModels(bool changes)
    {
        history = changes;
        ResetScroll(); Page("models");
    }

    private void ResetScroll()
    {
        if (!history) { modelScroll.ScrollToTop(); return; }
        var scroll = historyRows.Template.FindName("HistoryScroll", historyRows) as ScrollViewer;
        if (scroll != null) scroll.ScrollToTop();
    }

    private void ResetModels()
    {
        monitor = null; catalogId = inputError = null; history = false;
        modelKey.Clear(); modelQuery.Clear(); modelRows.Children.Clear();
        historyRows.Items.Clear();
        Get<TextBlock>("ModelNames").Text = Get<TextBlock>("MonitorBadge").Text = "";
        Get<TextBlock>("CompactBadge").Text = Get<TextBlock>("ChangeCount").Text = Get<TextBlock>("CompactInterval").Text = "";
        Show(Get<FrameworkElement>("CompactDot"),false);
        Get<Button>("CheckAll").IsEnabled = false;
        Show(Get<FrameworkElement>("UnreadDot"),false); Show(Get<FrameworkElement>("PauseIcon"),false);
    }

    private void ModelPage(string page)
    {
        bool details = page == "catalog" || page == "access";
        Show(Get<StackPanel>("Models"), page == "models");
        Show(Get<StackPanel>("CatalogDetail"), details);
        Show(Get<StackPanel>("ModelList"), page == "catalog");
        Show(Get<StackPanel>("ModelAccess"), page == "access");
        modelKey.Clear(); ResetRemoval();
        if (!details && catalogId != null) {
            catalogId = null; modelQuery.Clear(); send(new {op = "models-detail"});
        }
        if (!InModels) return;
        if (page == "access") {
            try { Show(Get<Button>("RemoveModelKey"), Catalog.HasKey(catalogId)); }
            catch { Show(Get<Button>("RemoveModelKey"), false); AccessError("Не удалось открыть хранилище ключей."); }
        }
        RenderMonitor();
    }

    private void FocusModels()
    {
        Control input = InAccess ? (Control)modelKey : InCatalog ? (Control)modelQuery : Get<Button>(history ? "Changes" : "Catalogs");
        FocusManager.SetFocusedElement(Window, input);
        if (Window.IsActive) Keyboard.Focus(input);
    }

    private bool ModelKeyDown(KeyCode key)
    {
        if (key == KeyCode.Enter && modelKey.IsKeyboardFocused) ChangeAccess(false);
        else if (key == KeyCode.Enter && minutes.IsKeyboardFocused) ApplySettings();
        else if (key == KeyCode.F && Keyboard.Modifiers == ModifierKeys.Control && InCatalog && !InAccess) {
            modelQuery.Focus(); modelQuery.SelectAll();
        }
        else if ((key == KeyCode.Left || key == KeyCode.Right) &&
            (Get<Button>("Catalogs").IsKeyboardFocused || Get<Button>("Changes").IsKeyboardFocused)) {
            SwitchTab(!history); FocusModels();
        }
        else return false;
        return true;
    }

    private void SwitchTab(bool changes)
    {
        if (history == changes) return;
        history = changes; ResetScroll(); RenderMonitor();
    }

    private void CheckModels()
    {
        if (!InModels || InAccess || monitor == null || monitor.checking) return;
        if (!InCatalog) send(new { op = "models-check" });
        else if (CurrentCatalog != null && CurrentCatalog.source != "blocked") send(new { op = "models-check", key = catalogId });
    }

    private void ApplySettings()
    {
        int value;
        if (!Int32.TryParse(minutes.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value) || value < 1 || value > 1440) {
            inputError = "Укажите интервал от 1 до 1440 минут.";
            RenderMonitor(); minutes.Focus(); minutes.SelectAll(); return;
        }
        inputError = null;
        pendingMinutes = value;
        Get<Button>("ApplyPoll").Content = "Сохраняем…";
        send(new {op = "models-settings", enabled = autoPoll.IsChecked == true, minutes = value});
    }

    private void SettingsEdited()
    {
        pendingMinutes = 0;
        Get<Button>("ApplyPoll").Content = "Применить";
        if (inputError != null) { inputError = null; Show(Get<TextBlock>("PollNotice"), false); }
    }

    private static string When(long time)
    {
        if (time <= 0 || time > 253402300799999L) return "Ещё не проверяли";
        var local = DateTimeOffset.FromUnixTimeMilliseconds(time).LocalDateTime;
        return local.ToString(local.Date == DateTime.Today ? "HH:mm:ss" : "dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }

    private void UpdateMonitor(MonitorState next)
    {
        // A poll or a fresh provider list must never overwrite an interval
        // being edited, move the caret or dismiss an unrelated form.
        if (monitor == null) {
            minutes.Text = next.minutes.ToString(CultureInfo.InvariantCulture); autoPoll.IsChecked = next.enabled;
            SettingsEdited();
        } else if (pendingMinutes == next.minutes && autoPoll.IsChecked == next.enabled) {
            pendingMinutes = 0;
            Get<Button>("ApplyPoll").Content = String.IsNullOrEmpty(next.message) ? "Сохранено" : "Применить";
        }
        monitor = next;
        var badge = Get<TextBlock>("MonitorBadge");
        int errors = next.rows.Count(row => !String.IsNullOrEmpty(row.error));
        string status = next.unread > 0 ? "Изменения · " + next.unread : next.checking ? "Проверка…" :
            !next.enabled ? "Пауза" : !String.IsNullOrEmpty(next.message) ? "Ошибка" : errors > 0 ? "Ошибок · " + errors : "";
        badge.Text = next.unread > 0 ? (next.unread > 99 ? "99+" : next.unread.ToString()) : "";
        Show(Get<FrameworkElement>("UnreadDot"), next.unread > 0);
        Show(Get<FrameworkElement>("PauseIcon"), !next.enabled && next.unread == 0);
        var models = Get<Button>("OpenModels");
        models.ToolTip = "Модели и уведомления" + (status.Length > 0 ? "\n" + status : "");
        AutomationProperties.SetItemStatus(models,status);
        var summary = Get<TextBlock>("CompactBadge");
        summary.Text = status; summary.Foreground = Ink(next.unread > 0 ? "Accent" : "Muted");
        modelGroup.ToolTip = models.ToolTip;
        Show(Get<FrameworkElement>("CompactDot"),next.unread > 0);
        Get<TextBlock>("ChangeCount").Text = badge.Text;
        Get<TextBlock>("CompactInterval").Text = next.enabled ? next.minutes + " мин" : "Пауза";
        Get<Button>("CheckAll").IsEnabled = !next.checking;
        Remeasure(summary); Remeasure(badge);
        if (!InModels) return;
        if (InCatalog && (CurrentCatalog == null || (InAccess && CurrentCatalog.source != "http"))) {
            inputError = "Провайдер изменился. Откройте каталог заново.";
            Page("models"); return;
        }
        RenderMonitor();
    }

    private void RenderMonitor()
    {
        if (InCatalog) { RenderCatalog(); return; }
        var notice = Get<TextBlock>("PollNotice");
        notice.Text = inputError ?? (monitor == null ? "Загружаем настройки…" : monitor.message);
        Show(notice, !String.IsNullOrEmpty(notice.Text));
        Get<WrapPanel>("MonitorSettings").IsEnabled = monitor != null;
        Get<Button>("CheckNow").IsEnabled = monitor != null && !monitor.checking;
        if (monitor == null) return;
        Get<TextBlock>("PollTime").Text = monitor.checking ? "Проверяем модели…" :
            !monitor.enabled ? "Пауза · " + When(monitor.@checked) : monitor.@checked > 0 ? "Проверено в " + When(monitor.@checked) : When(0);
        var changes = Get<Button>("Changes");
        changes.Content = monitor.unread > 0 ? "Изменения · " + monitor.unread : "Изменения";
        changes.Background = history ? Ink("Active") : Brushes.Transparent;
        changes.Foreground = Ink(history ? "Accent" : "Muted");
        Get<Button>("Catalogs").Background = history ? Brushes.Transparent : Ink("Active");
        Get<Button>("Catalogs").Foreground = Ink(history ? "Muted" : "Accent");
        Show(Get<Button>("MarkRead"), history && monitor.unread > 0);
        Show(modelScroll,!history); Show(historyRows,history);
        if (history) {
            // Measure wrapped diffs only in the viewport. A single event may span many screens.
            historyRows.Items.Clear();
            foreach (var item in monitor.events) historyRows.Items.Add(ChangeRow(item));
            if (historyRows.Items.Count == 0) historyRows.Items.Add(new TextBlock {
                Text = "Изменений пока нет. Первый успешный ответ станет основой для сравнения.",
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(7,10,7,10), Foreground = Ink("Muted")
            });
            Remeasure(historyRows);
            return;
        }
        RenderCatalogRows();
        if (modelRows.Children.Count == 0) modelRows.Children.Add(new TextBlock {
            Text = "Список провайдеров недоступен. Нажмите «Проверить все».",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(7,10,7,10), Foreground = Ink("Muted")
        });
        Remeasure(modelRows);
    }

    private void RenderCatalogRows()
    {
        // Reuse the buttons when only counts, time or errors have changed.
        bool reuse = modelRows.Children.Count == monitor.rows.Length && modelRows.Children.Cast<FrameworkElement>()
            .Select(b => b.Tag as string).SequenceEqual(monitor.rows.Select(row => row.key));
        if (!reuse) modelRows.Children.Clear();
        for (int i = 0; i < monitor.rows.Length; i++) {
            var row = monitor.rows[i];
            Button button;
            if (reuse) button = (Button)modelRows.Children[i];
            else {
                var content = new StackPanel();
                content.Children.Add(new TextBlock { FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
                content.Children.Add(new TextBlock { FontSize = 11.25, TextTrimming = TextTrimming.CharacterEllipsis });
                var panel = new DockPanel();
                var provider = all.FirstOrDefault(p => p.name == row.name && p.detail == row.detail);
                var icon = provider == null ? Glyph("provider") : ProviderIcon(provider);
                icon.Margin = new Thickness(0,0,8,0);
                var arrow = Glyph("right");
                arrow.Margin = new Thickness(6,0,0,0);
                DockPanel.SetDock(arrow, Dock.Right);
                panel.Children.Add(icon); panel.Children.Add(arrow); panel.Children.Add(content);
                button = new Button {Content = panel, Tag = row.key, Height = 44, Padding = new Thickness(6,0,6,0)};
                button.Click += delegate {
                    catalogId = (string)button.Tag;
                    inputError = null; Get<ScrollViewer>("NameScroll").ScrollToTop(); Page("catalog");
                    send(new { op = "models-detail", key = catalogId });
                };
                modelRows.Children.Add(button);
            }
            var fields = (StackPanel)((DockPanel)button.Content).Children[2];
            var label = (TextBlock)fields.Children[0]; var detail = (TextBlock)fields.Children[1];
            bool failure = !String.IsNullOrEmpty(row.error);
            label.Text = row.name;
            detail.Text = failure ? row.error : (row.source == "codex" ? "Каталог Codex" : "/models") + " · " +
                (row.at == 0 ? When(0) : row.count + " шт. · " + When(row.at));
            detail.Foreground = Ink(failure ? "Problem" : "Muted");
            button.ToolTip = row.name + "\n" + row.detail + "\n" + detail.Text;
            AutomationProperties.SetName(button, row.name + ", " + detail.Text);
        }
    }

    private Border ChangeRow(CatalogChange change)
    {
        var body = new StackPanel();
        body.Children.Add(new TextBlock { Text = change.provider, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = (change.unread ? "Новое · " : "") + When(change.at), FontSize = 12, Foreground = Ink("Muted") });
        foreach (bool added in new[] {true, false}) {
            string[] names = added ? change.added : change.removed;
            if (names.Length == 0) continue;
            body.Children.Add(new TextBlock { Text = (added ? "+  " : "−  ") + String.Join(", ",names), TextWrapping = TextWrapping.Wrap,
                Foreground = Ink(added ? "Accent" : "Problem"), Margin = new Thickness(0,4,0,0) });
        }
        return new Border { Child = body, Padding = new Thickness(7,7,7,9), BorderBrush = Ink("Line"), BorderThickness = new Thickness(0,0,0,1) };
    }

    private void RenderCatalog()
    {
        var row = CurrentCatalog;
        if (row == null) return;
        var name = Get<TextBlock>("CatalogName"); name.Text = row.name; name.ToolTip = row.name;
        Get<TextBlock>("CatalogSource").Text = row.source == "codex" ? "Встроенный каталог Codex · model/list" :
            row.source == "http" ? row.detail + " · GET /models" : row.detail;
        Get<TextBlock>("CatalogTime").Text = row.at == 0 ? "Нет успешных проверок" : "Моделей · " + row.count + "   ·   " + When(row.at);
        var error = Get<TextBlock>("CatalogError");
        error.Text = !String.IsNullOrEmpty(monitor.message) ? monitor.message : String.IsNullOrEmpty(row.error) ? "" :
            (row.attempted > 0 ? When(row.attempted) + " · " : "") + row.error;
        Show(error, error.Text.Length > 0);
        var edit = Get<Button>("EditModelKey");
        Show(edit, row.source == "http");
        edit.Content = row.windowsKey ? "Отдельный ключ" : "Ключ для /models";
        if (InAccess) {
            var hint = Get<TextBlock>("ModelAccessHint");
            hint.Text = !row.windowsKey ? "Только для GET /models по этому адресу. Ключ защищён Windows DPAPI. Настройки и ключи чатов Codex сохранятся." :
                Get<Button>("RemoveModelKey").Visibility == Visibility.Visible ?
                "Сейчас для /models задан отдельный ключ. Удалите его, чтобы снова использовать ключ подключения из Windows. Ключ чатов сохранится." :
                "По умолчанию используется ключ подключения из Windows. Вводить его повторно не нужно. Здесь можно указать другой ключ только для /models.";
        }
        var check = Get<Button>("CheckDetail");
        check.Content = monitor.checking ? "Проверка…" : "Проверить";
        check.IsEnabled = !monitor.checking && row.source != "blocked";
        Get<Button>("SaveModelKey").IsEnabled = Get<Button>("RemoveModelKey").IsEnabled = !monitor.checking;
        if (!InAccess) FilterModels();
        Remeasure(Get<ScrollViewer>("NameScroll"));
    }

    private void FilterModels()
    {
        var row = CurrentCatalog;
        Show(Get<TextBlock>("ModelQueryHint"), modelQuery.Text.Length == 0);
        if (row == null) return;
        string term = Fold(modelQuery.Text);
        var names = row.names ?? new string[0];
        string results = String.Join("\n", names.Where(value => term.Length == 0 || Fold(value).Contains(term)));
        Get<TextBlock>("ModelNames").Text = results.Length > 0 ? results : row.at == 0 ? "Нет данных" :
            row.count == 0 ? "Каталог пуст" : row.names == null ? "Загрузка…" : "Ничего не найдено";
        Get<ScrollViewer>("NameScroll").Height = Math.Min(204, Math.Max(1,row.count) * 23 + 8);
    }

    private void AccessError(string text) { Get<TextBlock>("AccessNotice").Text = text; }
    private void ResetRemoval()
    {
        AccessError(""); confirmRemoval = false;
        Get<Button>("RemoveModelKey").Content = "Удалить отдельный ключ";
    }

    private void ChangeAccess(bool remove)
    {
        if (!InAccess || CurrentCatalog == null || CurrentCatalog.source != "http" || monitor.checking) return;
        try {
            if (remove) {
                if (!confirmRemoval) {
                    confirmRemoval = true;
                    Get<Button>("RemoveModelKey").Content = "Подтвердить удаление"; return;
                }
                Catalog.RemoveKey(catalogId);
            } else {
                using (var password = modelKey.SecurePassword) Catalog.SaveKey(catalogId,password);
            }
        }
        catch (ArgumentException) { AccessError("Введите ключ без пробелов и переносов строк."); modelKey.Focus(); return; }
        catch { AccessError("Windows не удалось изменить ключ. Повторите попытку."); return; }
        Page("catalog"); CheckModels();
    }
}
