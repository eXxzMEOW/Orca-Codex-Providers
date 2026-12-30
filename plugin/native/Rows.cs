using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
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
    private bool dark;
    internal void Theme(bool isDark)
    {
        dark = isDark;
        string[] keys = {"Paper","Edge","Line","Field","Ink","Muted","Quiet","Focus","Hover","Active","Accent","Action","OnAction","Problem"};
        string[] values = dark ? new[] {
            "#15181D","#373C44","#2C323A","#0F1216","#F0F2F5","#A0ABB9","#8E99A9",
            "#528FCB","#252B33","#182D29","#68DBAF","#78DBB8","#0A2B23","#FFAD92"
        } : new[] {
            "#FFFFFF","#D3D9E1","#DFE4EA","#F8FAFC","#19222E","#58667A","#657184",
            "#3274B7","#F0F4F8","#E8F7F1","#087553","#107455","#FFFFFF","#B03626"
        };
        for (int i = 0; i < keys.Length; i++) Window.Resources[keys[i]] = ColorBrush(values[i]);
        foreach (var button in new[] { Save, Get<Button>("Install"), Get<Button>("SaveModelKey"), Get<Button>("ChatAccept") })
            button.Resources["Hover"] = ColorBrush(dark ? "#99EACF" : "#0B644B");
        foreach (Control input in new Control[] {Query, Name, Endpoint, Key, Get<TextBox>("Minutes"), Get<TextBox>("ModelQuery"), Get<PasswordBox>("ModelKey")})
        {
            if (input is TextBox) ((TextBox)input).CaretBrush = Ink("Ink");
            if (input is PasswordBox) ((PasswordBox)input).CaretBrush = Ink("Ink");
        }
    }

    private Border Tile(ProviderRow row)
    {
        int index = 0;
        foreach (char c in row.id) index = (index * 31 + c) % 5;
        string initial = StringInfo.GetNextTextElement(row.name).ToUpperInvariant();
        if (row.id == "xingchi") { initial = "X"; index = 0; }
        if (row.id == "agentrouter") { initial = "AR"; index = 1; }
        if (row.id == "openai") { initial = "O"; index = 2; }
        string[] background = dark ? new[] {"#22443C","#342E51","#2D333C","#213950","#493427"}
                                   : new[] {"#CEEFE2","#EDE7FC","#E9EDF2","#E1F0FF","#FDE9D7"};
        string[] foreground = dark ? new[] {"#83E7C0","#C3ABFF","#DCE2E9","#95C8FF","#FFBE8A"}
                                   : new[] {"#076B4D","#6940AE","#384655","#1F609C","#964D19"};
        return new Border {
            Background = ColorBrush(background[index]), Width = 26, Height = 26,
            CornerRadius = new CornerRadius(7), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock {Text = initial, FontSize = initial.Length == 1 ? 14 : 11,
                FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Foreground = ColorBrush(foreground[index])}
        };
    }

    private Button MakeRow(ProviderRow row)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition {Width = GridLength.Auto});
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition {Width = new GridLength(22)});
        grid.Children.Add(Tile(row));
        var text = new StackPanel {Margin = new Thickness(11,0,7,0), VerticalAlignment = VerticalAlignment.Center};
        text.Children.Add(new TextBlock {Text = row.name, Foreground = Ink("Ink"), FontSize = 13,
            FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis});
        text.Children.Add(new TextBlock {Text = row.detail, Foreground = Ink(row.blocked ? "Problem" : "Muted"), FontSize = 11.5,
            TextTrimming = TextTrimming.CharacterEllipsis});
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (row.active || row.blocked || editable)
        {
            var icon = new Path {
                Data = Geometry.Parse(row.blocked ? "M8,2 L8,10 M8,14 L8,14.1" : row.active ? "M2,8 L6.3,12.2 L14,3.8" : "M6,3.5 L10.5,8 L6,12.5"),
                Stroke = Ink(row.blocked ? "Problem" : row.active ? "Accent" : "Muted"), StrokeThickness = row.active || row.blocked ? 2 : 1.5,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
            };
            Grid.SetColumn(icon, 2);
            grid.Children.Add(icon);
        }
        var button = new Button {
            Style = (Style)Window.Resources["Row"], Content = grid, DataContext = row,
            IsEnabled = !row.blocked && (editable || row.active), Tag = row.active ? "active" : "",
            ToolTip = row.name + "\n" + row.detail + (row.blocked ? "" : "\nВыбрать действие")
        };
        AutomationProperties.SetName(button, row.name + (row.active ? ", по умолчанию" : "") + ", " + row.detail);
        button.Click += delegate { if (button.IsEnabled) InspectChat(row); };
        return button;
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
        Scroller.Height = Math.Max(1, Math.Min(6, all.Length)) * 48;
        Rows.Children.Clear();
        foreach (ProviderRow row in filtered) Rows.Children.Add(MakeRow(row));
        cursor = Array.FindIndex(filtered, p => p.id == previousId);
        if (cursor >= 0) Highlight(cursor);
        Empty.Text = !ready ? "Загрузка…" : all.Length == 0 ? "Список недоступен" : "Ничего не найдено";
        Show(Empty, filtered.Length == 0);
        Show(Locked, ready && all.Length > 0 && !editable);
        Show(SelectNew, !ready || editable);
        if (ready && !editable) SelectNew.IsChecked = false;
        Show(Clear, Query.Text.Length != 0);
        Show(QueryHint, Query.Text.Length == 0);
    }

    private void Highlight(int next)
    {
        if (cursor >= 0 && cursor < filtered.Length)
            ((Button)Rows.Children[cursor]).Tag = filtered[cursor].active ? "active" : "";
        cursor = next;
        if (next < 0) return;
        var button = (Button)Rows.Children[next];
        button.Tag = "cursor";
        button.BringIntoView();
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
