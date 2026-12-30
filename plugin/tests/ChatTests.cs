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
            menu.Receive(new Frame {op="chat-info",viewId=20,actionId=1,info=info});
            Check(!start.IsEnabled,"Ignore info from prior opening");
            menu.Receive(new Frame {op="chat-info",viewId=21,actionId=1,info=info});
            Check(start.IsEnabled && move.IsEnabled && transfer.IsEnabled,"Actions enabled after inspection");
            Check(Control<TextBlock>("ChatCurrent").Text.Contains("Xingchiapi") && Control<TextBlock>("ChatName").Text=="AgentRouter", "Source and destination differ");
            Capture("actions-" + theme); CheckHeading(); ShortPage("actions");
            Press(Key.Down); Press(Key.Down);
            Check(FocusManager.GetFocusedElement(menu.Window)==start,"Arrow chooses new tab");
            menu.Receive(new Frame {op="list",rows=demo,editable=true});
            Check(FocusManager.GetFocusedElement(menu.Window)==start && menu.InChat && query.Text=="router", "Refresh keeps action focus and filter");
            Press(Key.Up); Press(Key.Up);
            Check(FocusManager.GetFocusedElement(menu.Window)==transfer,"Wrap around actions");
            Click("ChatContinue");
            Check(last.Contains("chat-confirm") && !last.Contains("chat-run"), "Request separate consent");
            menu.Receive(new Frame {op="chat-confirm",viewId=21,actionId=1,info=info,challenge="first"});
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
            menu.Receive(new Frame {op="chat-confirm",viewId=21,actionId=1,info=info,challenge="first"});
            Click("ChatAccept");
            Check(!last.Contains("chat-run") && !menu.ChatRunning, "Late consent cannot start a chat");
            Press(Key.Escape);
            Check(!menu.InChat && query.Text=="router" && rows.Children.Count==1 && last.Contains("chat-cancel"), "Escape keeps search");
            Press(Key.Enter);
            menu.Receive(new Frame {op="chat-info",viewId=21,actionId=3,info=info});
            Click("ChatContinue");
            menu.Receive(new Frame {op="chat-confirm",viewId=21,actionId=3,info=info,challenge="second"});
            Click("ChatAccept");
            Check(last.Contains("chat-run") && last.Contains("continue") && last.Contains("second") && !confirm.IsEnabled && menu.ChatRunning,"Fresh confirmation starts once");
            string request = last;
            Click("ChatAccept");
            menu.Receive(new Frame {op="list",rows=demo,editable=true});
            menu.Receive(new Frame {op="chat-done",viewId=21,actionId=1});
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
            menu.Receive(new Frame {op="chat-info",actionId=1,info=info});
            Click("ChatContinue");
            menu.Receive(new Frame {op="chat-confirm",actionId=1,info=changedSource,challenge="stale"});
            Click("ChatAccept");
            Check(!menu.InChat && !menu.ChatRunning && last.Contains("chat-cancel") && query.Text=="router" &&
                Control<TextBlock>("Notice").Text.Contains("исходную вкладку"),"Never confirm a different or missing source");
        }
        Open(true); query.Text="router"; Press(Key.Enter);
        menu.Receive(new Frame {op="chat-info",actionId=1,info=new ChatInfo {source=info.source,project=info.project,canContinue=true}});
        Check(!transfer.IsEnabled && apply.IsEnabled, "History requires an identifiable conversation");
        foreach (string action in new[] {"tab","window"}) {
            Open(true);
            ((Button)rows.Children[0]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            menu.Receive(new Frame {op="chat-info",actionId=1,info=new ChatInfo {project="Проект",canStart=true,reason="Дождитесь завершения запроса в исходном чате."}});
            Check(!transfer.IsEnabled && start.IsEnabled && move.IsEnabled && !apply.IsEnabled, "Busy source blocks only continuation");
            Press(Key.Down);
            Check(FocusManager.GetFocusedElement(menu.Window)==start, "Skip disabled default");
            Click(action=="tab" ? "ChatTab" : "ChatWindow");
            Check(last.Contains("chat-run") && last.Contains(action) && !last.Contains("continue"),"Independent " + action);
            menu.Receive(new Frame {op="chat-error",actionId=1,message="Проверьте вкладки."});
            Check(!menu.InChat && !menu.ChatRunning && Control<TextBlock>("Notice").Text=="Проверьте вкладки.","Recover after refusal");
        }
        Open(true); query.Text="agent"; Press(Key.Enter);
        menu.Receive(new Frame {op="chat-info",actionId=1,info=new ChatInfo {reason="Откройте локальный проект.",startReason="Откройте локальный проект."}});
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
