using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;

internal static partial class MenuTests
{
    private static void Press(Key key)
    {
        var source = HwndSource.FromHwnd(new WindowInteropHelper(menu.Window).EnsureHandle());
        var e = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        };
        menu.Window.RaiseEvent(e);
        Check(e.Handled, "Keyboard " + key);
    }

    private static void ShortPage(string name)
    {
        var card = (FrameworkElement)menu.Window.Content;
        card.Measure(new Size(menu.Window.Width,212));
        card.Arrange(new Rect(0,0,menu.Window.Width,212));
        card.UpdateLayout();
        var viewport = Control<ScrollViewer>("Viewport");
        Check(viewport.ScrollableHeight > 0 && viewport.ScrollableWidth == 0, "Short display " + name);
    }

    private static void CheckHeading()
    {
        var title = Control<TextBlock>("PageTitle");
        var full = new TextBlock {Text=title.Text, FontFamily=title.FontFamily, FontWeight=title.FontWeight, FontSize=title.FontSize};
        System.Windows.Media.TextOptions.SetTextFormattingMode(full,System.Windows.Media.TextFormattingMode.Display);
        full.Measure(new Size(Double.PositiveInfinity,Double.PositiveInfinity));
        Check(title.ActualWidth + 1 >= full.DesiredSize.Width && title.TranslatePoint(new Point(title.ActualWidth,0),menu.Window).X < 290,
            "Page heading fits before close button");
    }

    private static readonly ProviderRow[] sample = {
        new ProviderRow {id="atlas", name="Atlas", detail="atlas.example", active=true, revision="a"},
        new ProviderRow {id="boreal", name="Boreal", detail="api.boreal.example", revision="b"},
        new ProviderRow {id="lumen", name="Lumen", detail="lumen.example", revision="l"},
        new ProviderRow {id="north", name="Polaris · Северная лаборатория прикладных исследований", detail="north.example", revision="n"}
    };

    private static MonitorState SampleMonitor()
    {
        return new MonitorState {minutes=10,enabled=true,rows=Array.ConvertAll(sample,
            p => new CatalogRow {name=p.name,detail=p.detail,key=p.id,source="http",count=5}),unread=2,
            events=new[] {new CatalogChange {provider="Atlas", unread=true,at=77,added=new[] {"Orion"},removed=new[] {"Nova"}}}};
    }

    private static void ExpandedTests()
    {
        var rows = Control<StackPanel>("Rows");
        var info = new ChatInfo { project="Спектр", source="Lumen · lumen.example", conversation="7c41a5d2", canStart=true, canContinue=true };
        foreach (bool dark in new[] {true,false}) {
            string theme = dark ? "dark" : "light";
            menu.Theme(dark);
            menu.Receive(new Frame { op="open", viewId=30, editable=true, rows=sample,
                monitor=SampleMonitor() });
            ((Button)rows.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(last.Contains("chat-inspect") && last.Contains("boreal"),"Inspect recipient without switching");
            menu.Receive(new Frame {op="chat-info",viewId=30,actionId=1,info=info});
            Check(!Control<Button>("ChatTab").IsEnabled,"Ignore the previous recipient");
            menu.Receive(new Frame {op="chat-info",viewId=30,actionId=2,info=info});
            Capture("expanded-home-"+theme);
            Check(Control<Border>("Card").ActualWidth == 364 && Control<Border>("Card").ActualHeight == 404,
                "Expanded geometry " + Control<Border>("Card").ActualWidth + " x " + Control<Border>("Card").ActualHeight);
            var project = Control<TextBlock>("ChatProject");
            Check(project.ActualWidth > 30 && project.TranslatePoint(new Point(project.ActualWidth,0),Control<Border>("Card")).X == 347,
                "Project label remeasured inside right padding");
            Check(Control<Button>("ChatTab").ActualHeight == 34 && Control<Button>("ChatWindow").ActualWidth == 168 &&
                Control<TextBox>("Query").ActualWidth == 344, "Expanded click targets match the reference");
            Check(Control<TextBlock>("DefaultName").Text == "Atlas" && Control<TextBlock>("ChatCurrent").Text == "Из Lumen" &&
                Control<TextBlock>("ChatName").Text == "Boreal" && Control<TextBlock>("ChatProject").Text == "Спектр", "Three separate routes");
            Click("ChatContinue");
            menu.Receive(new Frame {op="chat-confirm",viewId=30,actionId=2,info=info,challenge="sample"});
            Capture("expanded-confirm-"+theme);
            Check(Control<Border>("Card").ActualHeight == 321, "Consent geometry");
            Click("ChatCancel");
            ((Button)rows.Children[3]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            menu.Receive(new Frame {op="chat-info",viewId=30,actionId=4,info=info});
            Capture("expanded-long-"+theme);
            Check(Control<Border>("Card").ActualHeight==439,"Long destination geometry");
            var full = Control<TextBlock>("ChatAddress");
            Check(full.Visibility==Visibility.Visible && full.Text.Contains(sample[3].name) && full.Text.Contains(sample[3].detail) && full.ActualHeight >= 32,
                "Full long destination and address before action");
            Click("Add"); Capture("expanded-add-"+theme); ShortPage("expanded form");
            Click("Back"); Click("OpenModels"); Click("Catalogs");
            Capture("expanded-models-"+theme);
            var catalogs = Control<StackPanel>("ModelRows");
            var card = Control<Border>("Card");
            Check(catalogs.Children.Count==4 && catalogs.ActualHeight==176 && card.ActualHeight==347 &&
                catalogs.TranslatePoint(new Point(),card)==new Point(10,154),"Expanded catalog size and origin " + card.RenderSize + " " + catalogs.TranslatePoint(new Point(),card));
            ShortPage("expanded models");
        }
    }

    private static void CompactTests()
    {
        var rows = Control<StackPanel>("Rows");
        var card = Control<Border>("Card");
        var query = Control<TextBox>("Query");
        var info = new ChatInfo { project="Спектр", source="Lumen · lumen.example", conversation="7c41a5d2", canStart=true, canContinue=true };
        var state = SampleMonitor();
        var open = new Frame {op="open", layout="compact", viewId=31,editable=true, rows=sample, monitor=state};
        foreach (bool dark in new[] {true,false}) {
            string theme = dark ? "dark" : "light";
            menu.Theme(dark); menu.Receive(open);
            Capture("compact-home-"+theme);
            Check(card.ActualWidth==268 && card.ActualHeight==239 && Control<ScrollViewer>("Scroller").ActualHeight==120,
                "Compact geometry " + card.ActualWidth + " x " + card.ActualHeight);
            Check(!menu.InChat && Control<Grid>("SearchBox").Visibility==Visibility.Collapsed, "Compact list starts collapsed");
            Press(Key.Up); Press(Key.Up);
            Check(FocusManager.GetFocusedElement(menu.Window)==Control<Button>("CompactModels"), "Reach models with arrow keys");
            Press(Key.Right);
            Check(FocusManager.GetFocusedElement(menu.Window)==Control<Button>("BrowseCatalogs"), "Focus first model command");
            Capture("compact-models-"+theme);
            Check(card.ActualHeight==368, "Expanded model group geometry");
            Press(Key.F5); Check(last.Contains("models-check"),"Group F5 checks models");
            Click("BrowseChanges"); Capture("compact-events-"+theme);
            Check(menu.InModels && Control<Button>("MarkRead").Visibility==Visibility.Visible,"Compact unread changes");
            Click("Back"); Click("BrowsePoll"); Capture("compact-poll-"+theme);
            Check(FocusManager.GetFocusedElement(menu.Window)==Control<TextBox>("Minutes"),"Monitoring opens at interval");
            Click("Back"); Click("BrowseCatalogs");
            Check(Control<StackPanel>("ModelRows").Children.Count == 4,"All compact catalogs");
            ((Button)Control<StackPanel>("ModelRows").Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Capture("compact-catalog-"+theme);
            Check(menu.InCatalog && last.Contains("models-detail") && last.Contains("boreal"),"Compact catalog detail");
            Click("Back"); Click("Back"); Press(Key.Left);
            Check(Control<Border>("ModelGroup").Visibility==Visibility.Collapsed, "Collapse with left arrow");
            Click("CompactManage"); Capture("compact-manage-"+theme);
            Click("CompactAdd"); Capture("compact-add-"+theme);
            Check(menu.InForm && !menu.InChat, "Compact add form");
            Check(Control<TextBlock>("FormHint").ActualHeight >= 32, "The API hint wraps in a narrow form");
            ShortPage("compact form");
            Click("Back"); Press(Key.Escape);
            Check(Control<Border>("ManageGroup").Visibility==Visibility.Collapsed, "Escape closes section");
            Click("ToggleSearch");
            Check(FocusManager.GetFocusedElement(menu.Window)==query && Control<Grid>("SearchBox").Visibility==Visibility.Visible, "Compact search focus");
            query.Text="boreal.example"; Capture("compact-search-"+theme);
            Check(rows.Children.Count==1 && !menu.InChat, "Search compact rows without running an action");
            Press(Key.Down); Press(Key.Enter);
            Check(menu.InChat && last.Contains("chat-inspect") && last.Contains("boreal") && Control<StackPanel>("Chooser").Visibility==Visibility.Collapsed,
                "Compact selection opens actions");
            menu.Receive(new Frame {op="chat-info",viewId=31,actionId=1,info=info});
            Capture("compact-actions-"+theme); ShortPage("compact actions");
            Press(Key.Down);
            Check(FocusManager.GetFocusedElement(menu.Window)==Control<Button>("ChatTab"),"Compact first action is a blank chat");
            Click("ChatContinue");
            menu.Receive(new Frame {op="chat-confirm",viewId=31,actionId=1,info=info,challenge="sample"});
            Capture("compact-confirm-"+theme);
            Check(FocusManager.GetFocusedElement(menu.Window)==Control<Button>("ChatCancel") && card.ActualHeight==319,"Compact consent geometry and safe focus");
            Press(Key.Escape);
            Check(menu.InChat && last.Contains("chat-inspect") && !Control<Button>("ChatContinue").IsEnabled, "Cancel rechecks compact target");
            Press(Key.Escape);
            Check(!menu.InChat && query.Text=="boreal.example" && rows.Children.Count==1, "Compact back preserves filter");
            Press(Key.Escape); Press(Key.Escape);
            Check(query.Text=="" && Control<Grid>("SearchBox").Visibility==Visibility.Collapsed,"Escape clears and hides search");
            ((Button)rows.Children[3]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            menu.Receive(new Frame {op="chat-info",viewId=31,actionId=3,info=info});
            Capture("compact-long-"+theme);
            Check(Control<TextBlock>("TargetName").ActualHeight >= 32 && Control<TextBlock>("TargetDetail").Text==sample[3].detail,
                "Whole compact recipient and domain before action");
            Press(Key.Escape);
        }
        foreach (var action in new[] {"tab","window","default","continue"}) {
            menu.Receive(open);
            ((Button)rows.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            menu.Receive(new Frame {op="chat-info",viewId=31,actionId=1,info=info});
            if (action=="continue") {
                Click("ChatContinue");
                Check(!last.Contains("chat-run"), "History remains opt-in");
                menu.Receive(new Frame {op="chat-confirm",viewId=31,actionId=1,info=info,challenge="compact-token"});
                Click("ChatAccept");
                Check(last.Contains("compact-token"),"Only approved continuation carries challenge");
            } else Click(action=="tab" ? "ChatTab" : action=="window" ? "ChatWindow" : "ChatDefault");
            Check(last.Contains("chat-run") && last.Contains(action) && menu.ChatRunning,"Compact command " + action);
            menu.Receive(new Frame {op="chat-error",viewId=31,actionId=1,message="Проверьте проект"});
            Check(!menu.InChat && !menu.ChatRunning && Control<TextBlock>("Notice").Text=="Проверьте проект", "Recover to compact list");
        }
        menu.Receive(new Frame {op="open",layout="compact",editable=false,rows=sample});
        Check(!rows.Children[1].IsEnabled && rows.Children[0].IsEnabled, "Compact read-only state");
        Press(Key.Down); Press(Key.Right);
        Check(menu.InChat && last.Contains("atlas"), "Open compact actions with Right");
        Press(Key.Escape);
        Check(FocusManager.GetFocusedElement(menu.Window)==rows.Children[0], "Back returns to chosen row");
        var many = new ProviderRow[30];
        for (int i=0;i<many.Length;i++) many[i]=new ProviderRow {id="p"+i,name="Провайдер "+i,detail="demo.example",revision="r"};
        menu.Receive(new Frame {op="open",layout="compact",editable=true,rows=many});
        Capture("compact-many");
        Check(Control<ScrollViewer>("Scroller").ScrollableHeight>0,"Compact scrollable list");
        Press(Key.Up); Press(Key.Up); Press(Key.Up);
        Capture("compact-last");
        Check(FocusManager.GetFocusedElement(menu.Window)==rows.Children[29] && Control<ScrollViewer>("Scroller").VerticalOffset>0,"Keyboard scrolls to last provider");
        Click("ToggleSearch"); query.Text="missing"; Capture("compact-empty");
        Check(rows.Children.Count==0 && Control<TextBlock>("Empty").Visibility==Visibility.Visible,"Empty compact search");
    }

    private static void LayoutTests()
    {
        var rows = Control<StackPanel>("Rows");
        var query = Control<TextBox>("Query");
        var card = Control<Border>("Card");
        var indicator = Control<Border>("LayoutIndicator");
        var error = Control<TextBlock>("LayoutError");
        var state = new MonitorState {minutes=23,enabled=false,rows=new CatalogRow[0],unread=2};
        foreach (bool dark in new[] {true,false}) {
            string theme = dark ? "dark" : "light";
            menu.Theme(dark);
            menu.Receive(new Frame {op="open",layout="old",editable=true,rows=sample,viewId=51,monitor=state});
            ((Button)rows.Children[1]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            query.Text="example";
            Click("Settings"); Capture("expanded-settings-"+theme);
            Check(Grid.GetColumn(indicator)==1 && card.ActualWidth==364 && FocusManager.GetFocusedElement(menu.Window)==Control<Button>("ExpandedMode"),"Settings start on expanded");
            Click("CompactMode");
            Check(last.Contains("compact") && !menu.InChat && query.Text=="example" && Control<Grid>("SearchBox").Visibility==Visibility.Visible,"Click changes immediately without hiding the filter");
            var save = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Frame>(last);
            Check(save.op=="layout" && save.viewId==51 && save.layoutId>0,"Save scoped to current view");
            menu.Receive(new Frame {op="layout-error",viewId=51,layoutId=save.layoutId});
            Check(error.Visibility==Visibility.Visible,"Failed save is visible");
            Click("CompactMode");
            menu.Receive(new Frame {op="layout-error",viewId=51,layoutId=save.layoutId});
            Check(error.Visibility==Visibility.Collapsed,"Retry ignores the previous error");
            menu.Receive(new Frame {op="list",editable=true,rows=sample});
            // Capture the selected segment, not an arbitrary intermediate animation frame.
            ((System.Windows.Media.TranslateTransform)indicator.RenderTransform).BeginAnimation(System.Windows.Media.TranslateTransform.XProperty,null);
            Capture("compact-settings-"+theme);
            Check(card.ActualWidth==268 && Grid.GetColumn(indicator)==0 && FocusManager.GetFocusedElement(menu.Window)==Control<Button>("CompactMode"),"Compact settings and focus");
            Press(Key.Right);
            Check(menu.InChat && Control<TextBlock>("ChatName").Text=="Boreal" && Control<TextBlock>("DefaultName").Text=="Atlas" && query.Text=="example", "Preserve separate target, filter and default");
            Check(Control<TextBox>("Minutes").Text=="23" && Control<CheckBox>("AutoPoll").IsChecked==false,"Preserve monitor settings");
            Press(Key.Left); Press(Key.Escape);
            Check(Control<StackPanel>("Preferences").Visibility==Visibility.Collapsed && FocusManager.GetFocusedElement(menu.Window)==Control<Button>("Settings"),"Escape returns to settings button");
            menu.Receive(new Frame {op="open",layout="compact",rows=sample,editable=true,viewId=52});
            Click("Settings"); Click("ExpandedMode");
            Check(menu.Window.Width==384 && last.Contains("expanded"),"Change mode from a freshly opened compact list");
        }
    }

    private static void ChatTests()
    {
        var info = new ChatInfo {project="Пробный проект", source="Xingchiapi · api.xingchiapi.com", conversation="1234abcd",
            canStart=true, canContinue=true};
        var rows = Control<StackPanel>("Rows");
        var query = Control<TextBox>("Query");
        var start = Control<Button>("ChatTab");
        var move = Control<Button>("ChatWindow");
        var transfer = Control<Button>("ChatContinue");
        var apply = Control<Button>("ChatDefault");
        var confirm = Control<Button>("ChatAccept");
        var cancel = Control<Button>("ChatCancel");
        foreach (bool dark in new[] {true,false}) {
            string theme = dark ? "dark" : "light";
            int before = dismissed;
            menu.Theme(dark);
            menu.Receive(new Frame {op="open", viewId=21, editable=true, rows=demo});
            query.Text = "router";
            Press(Key.Down); Press(Key.Enter);
            Check(menu.InChat && last.Contains("chat-inspect") && last.Contains("agentrouter") && last.Contains("r2"),"Return chooses filtered provider");
            Check(!start.IsEnabled && !move.IsEnabled && !transfer.IsEnabled && apply.IsEnabled,"Host actions wait for checks");
            menu.Receive(new Frame {op="chat-info",viewId=20,actionId=2,info=info});
            Check(!start.IsEnabled,"Ignore info from prior opening");
            menu.Receive(new Frame {op="chat-info",viewId=21,actionId=2,info=info});
            Check(start.IsEnabled && move.IsEnabled && transfer.IsEnabled,"Actions enabled after inspection");
            Check(Control<TextBlock>("ChatCurrent").Text.Contains("Xingchiapi") && Control<TextBlock>("ChatName").Text=="AgentRouter", "Source and destination differ");
            Capture("actions-" + theme); ShortPage("actions");
            Press(Key.Down);
            Check(FocusManager.GetFocusedElement(menu.Window)==start,"Arrow chooses new tab");
            menu.Receive(new Frame {op="list",rows=demo,editable=true});
            Check(FocusManager.GetFocusedElement(menu.Window)==start && menu.InChat && query.Text=="router", "Refresh keeps action focus and filter");
            Press(Key.Up); Press(Key.Up);
            Check(FocusManager.GetFocusedElement(menu.Window)==transfer,"Wrap around actions");
            Click("ChatContinue");
            Check(last.Contains("chat-confirm") && !last.Contains("chat-run"), "Request separate consent");
            menu.Receive(new Frame {op="chat-confirm",viewId=21,actionId=2,info=info,challenge="first"});
            Check(Control<StackPanel>("ChatConfirmation").Visibility==Visibility.Visible && FocusManager.GetFocusedElement(menu.Window)==cancel, "Safe default focus");
            Check(Control<TextBlock>("TransferFrom").Text==info.source && Control<TextBlock>("TransferTo").Text.Contains("agentrouter.org") &&
                Control<TextBlock>("TransferChat").Text.Contains(info.conversation), "Show both routes and source chat");
            Capture("confirm-" + theme); CheckHeading(); ShortPage("consent");
            Press(Key.Down);
            Check(FocusManager.GetFocusedElement(menu.Window)==confirm && !menu.ChatRunning,"Arrow focuses the consent action without starting it");
            Press(Key.Up);
            Check(FocusManager.GetFocusedElement(menu.Window)==cancel,"Return focus to cancel");
            if (dark) Press(Key.Escape); else Click("ChatCancel");
            Check(menu.InChat && last.Contains("chat-inspect") && !transfer.IsEnabled && !menu.ChatRunning,"Cancel and recheck");
            Check(Control<TextBlock>("TransferFrom").Text=="" && Control<TextBlock>("TransferTo").Text=="" &&
                Control<TextBlock>("ChatProject").ToolTip==null, "Clear the previous consent and project before the next check");
            menu.Receive(new Frame {op="chat-confirm",viewId=21,actionId=2,info=info,challenge="first"});
            Click("ChatAccept");
            Check(!last.Contains("chat-run") && !menu.ChatRunning, "Late consent cannot start a chat");
            Check(menu.InChat && query.Text=="router" && rows.Children.Count==1 && last.Contains("chat-inspect"), "Cancel keeps search and inline target");
            Press(Key.Enter);
            menu.Receive(new Frame {op="chat-info",viewId=21,actionId=3,info=info});
            Click("ChatContinue");
            menu.Receive(new Frame {op="chat-confirm",viewId=21,actionId=3,info=info,challenge="second"});
            Click("ChatAccept");
            Check(last.Contains("chat-run") && last.Contains("continue") && last.Contains("second") && !confirm.IsEnabled && menu.ChatRunning,"Fresh confirmation starts once");
            string request = last;
            Click("ChatAccept");
            menu.Receive(new Frame {op="list",rows=demo,editable=true});
            menu.Receive(new Frame {op="chat-done",viewId=21,actionId=2});
            Check(menu.ChatRunning && last==request && dismissed==before, "Ignore duplicate and late reply");
            menu.Receive(new Frame {op="chat-done",viewId=21,actionId=3});
            Check(dismissed==before+1,"Close on verified continuation");
        }
        foreach (var changedSource in new ChatInfo[] {
            null,
            new ChatInfo {canContinue=true, project="Другой проект", source=info.source, conversation=info.conversation},
            new ChatInfo {canContinue=true, project=info.project, source="Другой маршрут", conversation=info.conversation},
            new ChatInfo {canContinue=true, project=info.project, source=info.source, conversation="another"}
        }) {
            Open(true); query.Text="router"; Press(Key.Enter);
            menu.Receive(new Frame {op="chat-info",actionId=2,info=info});
            Click("ChatContinue");
            menu.Receive(new Frame {op="chat-confirm",actionId=2,info=changedSource,challenge="stale"});
            Click("ChatAccept");
            Check(!menu.InChat && !menu.ChatRunning && last.Contains("chat-cancel") && query.Text=="router" &&
                Control<TextBlock>("Notice").Text.Contains("исходную вкладку"),"Never confirm a different or missing source");
        }
        Open(true); query.Text="router"; Press(Key.Enter);
        menu.Receive(new Frame {op="chat-info",actionId=2,info=new ChatInfo {source=info.source,project=info.project,canContinue=true}});
        Check(!transfer.IsEnabled && apply.IsEnabled, "History requires an identifiable conversation");
        foreach (string action in new[] {"tab","window"}) {
            Open(true);
            ((Button)rows.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            menu.Receive(new Frame {op="chat-info",actionId=1,info=new ChatInfo {project="Проект",canStart=true,reason="Дождитесь завершения запроса в исходном чате."}});
            Check(!transfer.IsEnabled && start.IsEnabled && move.IsEnabled && !apply.IsEnabled, "Busy source blocks only continuation");
            Press(Key.Down);
            Check(FocusManager.GetFocusedElement(menu.Window)==query, "Arrow navigates the visible list");
            Click(action=="tab" ? "ChatTab" : "ChatWindow");
            Check(last.Contains("chat-run") && last.Contains(action) && !last.Contains("continue"),"Independent " + action);
            menu.Receive(new Frame {op="chat-error",actionId=1,message="Проверьте вкладки."});
            Check(!menu.InChat && !menu.ChatRunning && Control<TextBlock>("Notice").Text=="Проверьте вкладки.","Recover after refusal");
        }
        Open(true); query.Text="agent"; Press(Key.Enter);
        menu.Receive(new Frame {op="chat-info",actionId=2,info=new ChatInfo {reason="Откройте локальный проект.",startReason="Откройте локальный проект."}});
        Check(apply.IsEnabled && !start.IsEnabled && !move.IsEnabled && !transfer.IsEnabled &&
              Control<TextBlock>("ChatHint").Text=="Откройте локальный проект.", "One host notice and working default");
        Capture("actions-unavailable");
        var changed = new ProviderRow {id=demo[1].id,name=demo[1].name,detail=demo[1].detail,revision="changed"};
        menu.Receive(new Frame {op="list",editable=true,rows=new[] {demo[0],changed,demo[2]}});
        Check(!menu.InChat && last.Contains("chat-cancel") && query.Text=="agent", "Hidden change invalidates old actions");
        menu.Receive(new Frame {op="open",viewId=9,editable=true,form=true,rows=demo});
        Control<TextBox>("ProviderName").Text="Черновик";
        int prior=dismissed;
        menu.Receive(new Frame {op="chat-done",viewId=0,actionId=1});
        menu.Receive(new Frame {op="chat-error",viewId=0,actionId=1,message="Старый ответ"});
        Check(menu.InForm && dismissed==prior && Control<TextBox>("ProviderName").Text=="Черновик" &&
            Control<TextBlock>("Notice").Visibility!=Visibility.Visible,"Late reply preserves replacement form");
    }
}
