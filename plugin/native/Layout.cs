using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using KeyCode = System.Windows.Input.Key;

internal sealed partial class MenuView
{
    private bool compact, searchOpen;
    private string group;
    private Button search, modelGroup, manageGroup, settings, compactMode, expandedMode;
    private StackPanel preferences;
    private long layoutId;
    private bool InActions { get { return compact && !OnList && InChat && !Confirming; } }

    private void InitLayout()
    {
        settings = Get<Button>("Settings"); preferences = Get<StackPanel>("Preferences");
        compactMode = Get<Button>("CompactMode"); expandedMode = Get<Button>("ExpandedMode");
        settings.Click += delegate { ShowSettings(preferences.Visibility != Visibility.Visible); };
        compactMode.Click += delegate { ChangeLayout(true); };
        expandedMode.Click += delegate { ChangeLayout(false); };
        search = Get<Button>("ToggleSearch");
        modelGroup = Get<Button>("CompactModels"); manageGroup = Get<Button>("CompactManage");
        search.Click += delegate { ShowSearch(!searchOpen); };
        modelGroup.Click += delegate { ToggleGroup("Model"); };
        manageGroup.Click += delegate { ToggleGroup("Manage"); };
        Get<Button>("BrowseCatalogs").Click += delegate { OpenModels(false); };
        Get<Button>("BrowseChanges").Click += delegate { OpenModels(true); };
        Get<Button>("BrowsePoll").Click += delegate { OpenModels(false); FocusControl(minutes); minutes.SelectAll(); };
        Get<Button>("CheckAll").Click += delegate { CheckAll(); };
        Get<Button>("CompactAdd").Click += delegate { Page("add"); };
        Get<Button>("CompactUpdates").Click += delegate { Page("updates"); };
        Get<TextBlock>("CompactVersion").Text = "v" + Releases.Current;
    }

    private void ShowSettings(bool open)
    {
        Show(preferences,open);
        AutomationProperties.SetItemStatus(settings,open ? "Развёрнуто" : "Свёрнуто");
        Remeasure(preferences);
        if (open) FocusControl(compact ? compactMode : expandedMode);
    }

    private void ChangeLayout(bool small)
    {
        if (!OnList || busy || preferences.Visibility != Visibility.Visible) return;
        var error = Get<TextBlock>("LayoutError");
        var choice = small ? compactMode : expandedMode;
        FocusControl(choice);
        bool changed = compact != small;
        if (!changed && error.Visibility != Visibility.Visible) return;
        Show(error,false);
        if (changed) {
            if (target != null) LeaveChat();
            if (Query.Text.Length > 0) searchOpen = true;
            ApplyLayout(small);
            LayoutPage(true); ChatPage("list"); RenderRows();
            Remeasure(preferences);
            preferences.UpdateLayout();
            preferences.BringIntoView();
            if (SystemParameters.ClientAreaAnimation) {
                var offset = (TranslateTransform)Get<Border>("LayoutIndicator").RenderTransform;
                offset.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(
                    (small ? 1 : -1) * choice.ActualWidth,0,TimeSpan.FromMilliseconds(150)) {
                    EasingFunction = new QuadraticEase {EasingMode=EasingMode.EaseOut}, FillBehavior=FillBehavior.Stop });
            }
        }
        layoutId++;
        send(new {op="layout",viewId,layoutId,layout=small ? "compact" : "expanded"});
    }

    private bool SettingsKey(KeyCode key)
    {
        if (preferences.Visibility != Visibility.Visible) return false;
        if (key == KeyCode.Escape) { ShowSettings(false); FocusControl(settings); return true; }
        var focus = FocusManager.GetFocusedElement(Window);
        if (focus != compactMode && focus != expandedMode) return false;
        if (key == KeyCode.Left || key == KeyCode.Home) ChangeLayout(true);
        else if (key == KeyCode.Right || key == KeyCode.End) ChangeLayout(false);
        else return false;
        return true;
    }

    private void ApplyLayout(bool small)
    {
        compact = small;
        var indicator = Get<Border>("LayoutIndicator");
        ((TranslateTransform)indicator.RenderTransform).BeginAnimation(TranslateTransform.XProperty,null);
        Grid.SetColumn(indicator,small ? 0 : 1);
        foreach (var mode in new[] {compactMode,expandedMode}) {
            bool chosen = (mode == compactMode) == small;
            mode.Foreground = Ink(chosen ? "Ink" : "Muted");
            mode.FontWeight = chosen ? FontWeights.SemiBold : FontWeights.Normal;
            AutomationProperties.SetItemStatus(mode,chosen ? "Выбран" : "");
        }
        AutomationProperties.SetItemStatus(search,searchOpen ? "Поиск открыт" : "Поиск скрыт");
        Window.Width = small ? 288 : 384;
        Get<TextBlock>("ListTitle").FontSize = small ? 12.5 : 13;
        Show(Get<DockPanel>("DefaultSummary"), !small);
        Show(Get<Grid>("SearchBox"), !small || searchOpen);
        Show(Get<Border>("QuickDivider"), !small);
        Show(Get<DockPanel>("ExpandedRoute"), !small);
        Show(Get<DockPanel>("CompactRoute"), small);
        Show(Get<DockPanel>("CompactProject"), small);
        Get<StackPanel>("ChatActions").Margin = new Thickness(6,0,6,small ? 6 : 0);
        Get<StackPanel>("ChatConfirmation").Margin = small ? new Thickness(11,2,11,12) : new Thickness(15,2,15,14);
        Get<Border>("DefaultDivider").Margin = small ? new Thickness(-6,6,-6,6) : new Thickness(6,5,6,5);
        var tiles = Get<UniformGrid>("ChatButtons");
        tiles.Columns = small ? 1 : 2;
        tiles.Margin = small ? new Thickness(0) : new Thickness(1,3,1,3);
        foreach (var button in new[] {newTab,newWindow}) {
            string key = button == newTab ? "Tab" : "Window";
            button.Style = (Style)Window.Resources[small ? "ChatAction" : "TileButton"];
            button.Margin = small ? new Thickness(0) : new Thickness(3,0,3,0);
            button.MinHeight = small ? 30 : 34;
            Get<Path>(key + "Icon").Stroke = Ink(small ? "Muted" : "Ink");
            var label = Get<TextBlock>(key + "Label");
            label.Margin = new Thickness(small ? 8 : 6,0,0,0);
            label.Text = small ? AutomationProperties.GetName(button) : button == newTab ? "Новая вкладка" : "Отдельное окно";
        }
        continueChat.MinHeight = useDefault.MinHeight = small ? 30 : 31;
        Get<WrapPanel>("MonitorSettings").Margin = small ? new Thickness(-3,0,-3,0) : new Thickness(0);
        minutes.Margin = small ? new Thickness(6,0,4,0) : new Thickness(13,0,6,0);
        minutes.Width = small ? 44 : 53;
        Get<Button>("ApplyPoll").Padding = small ? new Thickness(5,2,5,2) : new Thickness(11,2,11,2);
    }

    private void LayoutPage(bool list)
    {
        bool slim = list && compact;
        var header = Get<Grid>("Header");
        header.Height = slim ? 30 : 31;
        header.Margin = new Thickness(6,6,6,slim ? 2 : list ? 6 : 5);
        foreach (var button in new[] {Refresh,settings,Dismiss}) {
            button.Width = button.Height = slim ? 28 : 29;
            button.Margin = new Thickness(slim ? 1 : 3,0,0,0);
        }
        Show(search,slim);
        Show(settings,list);
        if (!list) ShowSettings(false);
        Show(Get<StackPanel>("Footer"), list && !compact);
        Show(Get<StackPanel>("CompactFooter"), slim);
    }

    private void ShowSearch(bool show)
    {
        searchOpen = show;
        Show(Get<Grid>("SearchBox"), show || !compact);
        if (!show) Query.Clear();
        AutomationProperties.SetItemStatus(search,show ? "Поиск открыт" : "Поиск скрыт");
        Remeasure(Get<Grid>("SearchBox"));
        FocusControl(show ? (Control)Query : search);
        if (show) Query.SelectAll();
    }

    private void ToggleGroup(string name)
    {
        group = group == name ? null : name;
        foreach (var key in new[] {"Model","Manage"}) {
            bool expanded = group == key;
            Button button = key == "Model" ? modelGroup : manageGroup;
            button.Tag = expanded ? "open" : "";
            Show(Get<Border>(key + "Group"), expanded);
            Get<Path>(button.Name + "Arrow").Data = (Geometry)Window.Resources[expanded ? "up" : "down"];
            AutomationProperties.SetItemStatus(button,expanded ? "Развёрнуто" : "Свёрнуто");
        }
        Remeasure(Get<StackPanel>("CompactFooter"));
    }

    private void CheckAll()
    {
        if (!busy && monitor != null && !monitor.checking) send(new {op="models-check"});
    }

    private IEnumerable<Button> CompactChoices()
    {
        foreach (Button row in Rows.Children) yield return row;
        yield return modelGroup;
        if (group == "Model") {
            yield return Get<Button>("BrowseCatalogs"); yield return Get<Button>("BrowseChanges");
            yield return Get<Button>("BrowsePoll"); yield return Get<Button>("CheckAll");
        }
        yield return manageGroup;
        if (group == "Manage") { yield return Get<Button>("CompactAdd"); yield return Get<Button>("CompactUpdates"); }
    }

    private bool CompactKey(KeyCode key)
    {
        var focused = FocusManager.GetFocusedElement(Window);
        if (key == KeyCode.Escape) {
            if (group != null) {
                var button = group == "Model" ? modelGroup : manageGroup;
                ToggleGroup(null); FocusControl(button);
            } else if (searchOpen && Query.Text.Length == 0) ShowSearch(false);
            else return false;
        } else if (key == KeyCode.Right && focused is Button && ((Button)focused).DataContext is ProviderRow) {
            SelectRow((ProviderRow)((Button)focused).DataContext);
        } else if (key == KeyCode.Right && (focused == modelGroup || focused == manageGroup)) {
            string name = focused == modelGroup ? "Model" : "Manage";
            if (group != name) ToggleGroup(name);
            FocusControl(Get<Button>(name == "Model" ? "BrowseCatalogs" : "CompactAdd"));
        } else if (key == KeyCode.Left && group != null && focused != Query) {
            var button = group == "Model" ? modelGroup : manageGroup;
            ToggleGroup(null); FocusControl(button);
        } else if ((key == KeyCode.Up || key == KeyCode.Down) && focused != Query) {
            var buttons = CompactChoices().Where(b => b.IsEnabled).ToArray();
            int index = Array.FindIndex(buttons,b => b == focused);
            if (index == -1 && key == KeyCode.Up) index = 0;
            var next = buttons[(index + buttons.Length + (key == KeyCode.Down ? 1 : -1)) % buttons.Length];
            FocusControl(next); next.BringIntoView();
        } else return false;
        return true;
    }
}
