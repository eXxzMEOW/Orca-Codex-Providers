using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

public sealed class ProviderRow
{
    public string id { get; set; }
    public string name { get; set; }
    public string detail { get; set; }
    public string revision { get; set; }
    public bool active { get; set; }
    public bool blocked { get; set; }
}

internal sealed partial class MenuView
{
    private static SolidColorBrush ColorBrush(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private Brush Ink(string key) { return (Brush)Window.Resources[key]; }
    private string selectedId;
    private bool requireChoice;

    internal void Theme(bool dark)
    {
        string[] keys = {"Paper","Edge","Line","Field","Ink","Muted","Quiet","Focus","Hover","Active","Accent","Action","OnAction","Problem"};
        string[] values = dark ? new[] {
            "#171717","#2C2C2C","#2F2F2F","#242424","#F0F0F0","#ACACAC","#ACACAC",
            "#92BDFF","#383838","#2B2B2B","#83E1BB","#E5E5E5","#171717","#FF9F95"
        } : new[] {
            "#FFFFFF","#EDEDED","#EDEDED","#F7F7F8","#0A0A0A","#696969","#696969",
            "#2868C5","#EBEBEB","#F5F5F5","#166A51","#171717","#FAFAFA","#A63232"
        };
        for (int i = 0; i < keys.Length; i++) Window.Resources[keys[i]] = ColorBrush(values[i]);
        foreach (var button in new[] { Save, Get<Button>("Install"), Get<Button>("SaveModelKey"), Get<Button>("ChatAccept") })
            button.Resources["Hover"] = ColorBrush(dark ? "#CACACA" : "#353535");
        foreach (Control input in new Control[] {Query, Name, Endpoint, Key, Get<TextBox>("Minutes"), Get<TextBox>("ModelQuery"), Get<PasswordBox>("ModelKey")})
        {
            if (input is TextBox) ((TextBox)input).CaretBrush = Ink("Ink");
            if (input is PasswordBox) ((PasswordBox)input).CaretBrush = Ink("Ink");
        }
    }

    private Path Glyph(string id, string ink = "Muted")
    {
        return new Path { Style = (Style)Window.Resources["Glyph"], Data = (Geometry)Window.Resources[id], Stroke = Ink(ink) };
    }

    // Use the stable provider ID, never the row index, so filtering does not change the icon.
    private Path ProviderIcon(ProviderRow row)
    {
        string[] shapes = {"provider", "box", "light", "north", "atlas", "plug", "boreal"};
        int index = 0;
        foreach (char c in row.id) index = (index * 33 + c) % shapes.Length;
        return Glyph(shapes[index], compact ? "Muted" : "Ink");
    }

    private bool Allowed(ProviderRow row) { return !row.blocked && (editable || row.active); }

    private Button MakeRow(ProviderRow row)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MaxWidth = compact ? 105 : 142 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        grid.Children.Add(compact && row.active && !row.blocked ? Glyph("tick","Ink") : ProviderIcon(row));
        var name = new TextBlock { Text = row.name, FontWeight = compact && !row.active ? FontWeights.Normal : FontWeights.Medium, VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8,0,compact ? 8 : 14,0) };
        string detail = compact && !row.blocked && Query.Text.Length == 0 ? (row.active ? "По умолчанию" : "") : row.detail;
        var address = new TextBlock { Text = detail, Foreground = Ink(row.blocked ? "Problem" : "Muted"), FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var marker = Glyph(row.blocked ? "warning" : compact ? "right" : row.active ? "tick" : "down",
            row.blocked ? "Problem" : row.active && !compact ? "Ink" : "Muted");
        marker.HorizontalAlignment = HorizontalAlignment.Right;
        if (row.active && !compact) marker.StrokeThickness = 1.9;
        if (compact) marker.Opacity = .76;
        Grid.SetColumn(name, 1); Grid.SetColumn(address, 2); Grid.SetColumn(marker, 3);
        grid.Children.Add(name); grid.Children.Add(address); grid.Children.Add(marker);
        var button = new Button {
            Style = (Style)Window.Resources["Row"], Content = grid, DataContext = row,
            Height = compact ? 30 : 31, Padding = new Thickness(compact ? 8 : 9,0,compact ? 8 : 9,0),
            IsEnabled = Allowed(row), ToolTip = row.name + "\n" + row.detail +
                (Allowed(row) ? compact ? "\nВыбрать действие" : "\nПоказать действия ниже" : "")
        };
        ToolTipService.SetShowOnDisabled(button,true);
        AutomationProperties.SetName(button, row.name + (row.active ? ", по умолчанию" : "") + ", " + row.detail);
        button.Click += delegate { if (button.IsEnabled) SelectRow(row); };
        return button;
    }

    private void SelectRow(ProviderRow row)
    {
        if (busy || !Allowed(row)) return;
        requireChoice = false;
        selectedId = row.id;
        cursor = -1;
        Message(null);
        if (target == null || target.id != row.id || (inspected != null && !inspected.canContinue)) InspectChat(row);
        PaintSelection();
    }

    private void PaintSelection()
    {
        for (int i=0; i<Rows.Children.Count; i++) {
            var button = (Button)Rows.Children[i];
            var row = filtered[i];
            bool selected = !compact && target != null && row.id == target.id;
            button.Tag = i == cursor ? "cursor" : selected ? "selected" : "";
            Show(((Grid)button.Content).Children[3], compact ? Allowed(row) || row.blocked : row.active || row.blocked || selected);
            AutomationProperties.SetItemStatus(button, selected ? "Получатель действий" : "");
        }
    }

    private void SyncSelection()
    {
        if (!OnList || busy) return;
        if (compact) { PaintSelection(); return; }
        var row = filtered.FirstOrDefault(p => p.id == selectedId && Allowed(p)) ??
            filtered.FirstOrDefault(p => p.active && Allowed(p)) ?? filtered.FirstOrDefault(Allowed);
        if (row == null || requireChoice) {
            if (target != null) LeaveChat();
            Show(Get<StackPanel>("ChatActions"), false);
            var prompt = Get<TextBlock>("ChoosePrompt");
            prompt.Text = !ready ? "Действия будут доступны после загрузки" : "Выберите доступного провайдера";
            Show(prompt, true);
        } else if (target == null || target.id != row.id) {
            selectedId = row.id;
            InspectChat(row);
        }
        PaintSelection();
    }

    private static string Fold(string value)
    {
        return value.Normalize(System.Text.NormalizationForm.FormKC).Trim().ToLowerInvariant().Replace('ё','е');
    }

    private void RenderRows()
    {
        string previousId = cursor >= 0 && cursor < filtered.Length ? filtered[cursor].id : null;
        string[] terms = Fold(Query.Text).Split(new[] {' ', '\t'}, StringSplitOptions.RemoveEmptyEntries);
        filtered = all.Where(row => {
            string text = Fold(row.name + " " + row.detail + " " + row.id);
            return terms.All(term => text.Contains(term));
        }).ToArray();
        // The popup is bottom-aligned. Keep its search box under the pointer
        // even when a keystroke reduces the list to one match or none.
        Scroller.Height = Math.Max(1, Math.Min(6, all.Length)) * (compact ? 30 : 31);
        Get<TextBlock>("CatalogCount").Text = all.Length.ToString();
        var focused = FocusManager.GetFocusedElement(Window) as Button;
        var previous = focused == null ? null : focused.DataContext as ProviderRow;
        Rows.Children.Clear();
        foreach (ProviderRow row in filtered) Rows.Children.Add(MakeRow(row));
        cursor = Array.FindIndex(filtered, p => p.id == previousId);
        if (previous != null) {
            int index = Array.FindIndex(filtered, p => p.id == previous.id && Allowed(p));
            if (index < 0) FocusInput(); else FocusControl((Button)Rows.Children[index]);
        }
        var current = all.FirstOrDefault(p => p.active);
        var label = Get<TextBlock>("DefaultName");
        label.ToolTip = label.Text = current == null ? "—" : current.name;
        Remeasure(label);
        Empty.Text = !ready ? "Загрузка…" : all.Length == 0 ? "Список недоступен" : "Ничего не найдено";
        Show(Empty, filtered.Length == 0);
        Show(Locked, ready && all.Length > 0 && !editable);
        Show(SelectNew, !ready || editable);
        if (ready && !editable) SelectNew.IsChecked = false;
        Show(Clear, Query.Text.Length != 0);
        Show(QueryHint, Query.Text.Length == 0);
        Show(Get<TextBlock>("Shortcut"), !compact && Query.Text.Length == 0);
        QueryHint.Margin = new Thickness(32,0,compact ? 6 : 46,0);
        SyncSelection();
        if (cursor >= 0) ((Button)Rows.Children[cursor]).BringIntoView();
    }

    private void Highlight(int next)
    {
        cursor = next;
        PaintSelection();
        ((Button)Rows.Children[next]).BringIntoView();
    }

    private void MoveCursor(int direction)
    {
        if (filtered.Length == 0) return;
        int next = cursor < 0 ? (direction > 0 ? 0 : filtered.Length - 1) : (cursor + direction + filtered.Length) % filtered.Length;
        for (int i=0; i<filtered.Length; i++)
        {
            if (Rows.Children[next].IsEnabled) { Highlight(next); return; }
            next = (next + direction + filtered.Length) % filtered.Length;
        }
    }
}
