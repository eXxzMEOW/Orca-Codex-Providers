using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using KeyCode = System.Windows.Input.Key;

public sealed class ChatInfo
{
    public string project { get; set; }
    public string source { get; set; }
    public string conversation { get; set; }
    public bool canStart { get; set; }
    public bool canContinue { get; set; }
    public string reason { get; set; }
    public string startReason { get; set; }
}

internal sealed partial class MenuView
{
    private ProviderRow target;
    private ChatInfo inspected;
    private long viewId, actionId;
    private string challenge;
    private bool asking, running;
    private Button useDefault, newTab, newWindow, continueChat, cancel, accept;
    private bool Confirming { get { return Get<StackPanel>("ChatConfirmation").Visibility == Visibility.Visible; } }
    internal bool InChat { get { return target != null; } }
    internal bool ChatRunning { get { return running; } }

    private void InitChats()
    {
        useDefault = Get<Button>("ChatDefault"); newTab = Get<Button>("ChatTab"); newWindow = Get<Button>("ChatWindow");
        continueChat = Get<Button>("ChatContinue"); cancel = Get<Button>("ChatCancel"); accept = Get<Button>("ChatAccept");
        useDefault.Click += delegate { RunChat(useDefault, "default"); };
        newTab.Click += delegate { RunChat(newTab, "tab"); };
        newWindow.Click += delegate { RunChat(newWindow, "window"); };
        continueChat.Click += delegate {
            if (!InChat || Confirming || asking || busy || !continueChat.IsEnabled) return;
            asking = true;
            send(new {op="chat-confirm", viewId, actionId});
        };
        cancel.Click += delegate { if (Confirming && !busy) GoBack(); };
        accept.Click += delegate { RunChat(accept, "continue"); };
        // A double click on a provider must not trigger the button that replaces it.
        Window.PreviewMouseLeftButtonDown += (s,e) => { if (e.ClickCount > 1 && (Confirming || Get<StackPanel>("ChatActions").IsMouseOver)) e.Handled = true; };
    }

    private void ClearChat()
    {
        target = null; inspected = null; challenge = null; asking = false;
        running = false;
        continueChat.ToolTip = null;
        Get<ContentControl>("TargetIcon").Content = null;
        Show(Get<DockPanel>("CompactSource"),false);
        useDefault.IsEnabled = newTab.IsEnabled = newWindow.IsEnabled = continueChat.IsEnabled = false;
        Show(Get<StackPanel>("ChatActions"), false);
        foreach (var id in new[] {"ChatName","ChatAddress","ChatProject","ChatCurrent","ChatHint",
                                  "TargetName","TargetDetail","ProjectLine","SourceLine",
                                  "TransferProject","TransferChat","TransferFrom","TransferTo"}) {
            var label = Get<TextBlock>(id);
            label.Text = ""; label.ToolTip = null;
        }
    }

    private void LeaveChat()
    {
        if (target != null) send(new {op="chat-cancel", viewId, actionId});
        ClearChat();
    }

    private void ChatPage(string page)
    {
        bool actions = compact ? page == "actions" : page == "list";
        Show(Get<StackPanel>("Quick"), actions);
        Show(Get<StackPanel>("ChatActions"), actions && InChat);
        Show(Get<TextBlock>("ChoosePrompt"), !compact && !InChat);
        Show(Get<StackPanel>("ChatConfirmation"), page == "confirm");
        Back.ToolTip = Confirming ? "К действиям" : "К списку";
        AutomationProperties.SetName(Back, (string)Back.ToolTip);
    }

    private void InspectChat(ProviderRow row)
    {
        if (busy || row.blocked || (!editable && !row.active)) return;
        if (target != null) LeaveChat();
        target = row; actionId++;
        string full = row.name + " · " + row.detail;
        var name = Get<TextBlock>("ChatName"); name.ToolTip = full; name.Text = row.name;
        var address = Get<TextBlock>("ChatAddress"); address.Text = full;
        bool longName = row.name.Length > 21 || row.detail.Length > 23;
        Show(address,!compact && longName); Show(name,!longName);
        if (compact) {
            Get<ContentControl>("TargetIcon").Content = ProviderIcon(row);
            Get<TextBlock>("TargetName").Text = row.name;
            Get<TextBlock>("TargetDetail").Text = row.detail;
            Get<TextBlock>("ProjectLine").Text = "Проверяем проект и вкладку…";
        }
        var label = Get<TextBlock>("DefaultAction");
        label.Text = row.active ? "Уже выбран по умолчанию" : "Выбрать по умолчанию";
        AutomationProperties.SetName(useDefault, label.Text);
        Show(Get<TextBlock>("DefaultHint"), !compact && !row.active);
        useDefault.IsEnabled = editable && !row.active;
        newTab.IsEnabled = newWindow.IsEnabled = continueChat.IsEnabled = false;
        cancel.IsEnabled = accept.IsEnabled = true;
        Get<TextBlock>("ChatProject").Text = "Проверяем…";
        Show(Get<TextBlock>("ChatCurrent"), false); Show(Get<TextBlock>("ChatHint"), false);
        Show(Get<StackPanel>("ChatActions"), true);
        Show(Get<TextBlock>("ChoosePrompt"), false);
        if (compact) Page("actions");
        Remeasure(name); Remeasure(address); Remeasure(label);
        send(new {op="chat-inspect", viewId, actionId, id=row.id, revision=row.revision});
    }

    private void RunChat(Button button, string action)
    {
        if (busy || !InChat || !button.IsEnabled || asking ||
            Confirming != (action == "continue") || (Confirming && String.IsNullOrEmpty(challenge))) return;
        running = true; Busy(true);
        useDefault.IsEnabled = newTab.IsEnabled = newWindow.IsEnabled = continueChat.IsEnabled = false;
        cancel.IsEnabled = accept.IsEnabled = false;
        Message(action == "default" ? "Меняем общий выбор…" : "Открываем чат…");
        send(new {op="chat-run", viewId, actionId, action, challenge});
        challenge = null;
    }

    private void ChatError(string message)
    {
        Busy(false); LeaveChat(); requireChoice = true;
        Page("list"); Message(message, true);
    }

    private static bool HasSource(ChatInfo info)
    {
        return info != null && info.canContinue && !String.IsNullOrWhiteSpace(info.project) &&
            !String.IsNullOrWhiteSpace(info.conversation) && !String.IsNullOrWhiteSpace(info.source);
    }

    private void ReceiveChat(Frame frame)
    {
        if (!InChat || frame.viewId != viewId || frame.actionId != actionId) return;
        if (frame.op == "chat-error") { ChatError(frame.message); return; }
        if (frame.op == "chat-done") { if (ChatRunning) { ClearChat(); close(); } return; }
        if (ChatRunning || Confirming) return;
        var info = frame.info;
        if (frame.op == "chat-confirm" && asking) {
            if (String.IsNullOrWhiteSpace(frame.challenge) || !HasSource(info) || !HasSource(inspected) ||
                info.project != inspected.project || info.conversation != inspected.conversation || info.source != inspected.source) {
                ChatError("Проверьте исходную вкладку и выберите провайдера снова."); return;
            }
            challenge = frame.challenge; asking = false;
            Get<TextBlock>("TransferProject").Text = "Проект · " + info.project;
            Get<TextBlock>("TransferChat").Text = "Исходный чат · " + info.conversation;
            Get<TextBlock>("TransferFrom").Text = info.source;
            Get<TextBlock>("TransferTo").Text = target.name + " · " + target.detail;
            Page("confirm");
        }
        if (frame.op != "chat-info" || asking || info == null) return;
        inspected = info;
        var project = Get<TextBlock>("ChatProject");
        project.Text = String.IsNullOrEmpty(info.project) ? "Чаты в Orca" : info.project;
        project.ToolTip = "Проект · " + project.Text;
        newTab.IsEnabled = newWindow.IsEnabled = info.canStart;
        continueChat.IsEnabled = HasSource(info);
        var current = Get<TextBlock>("ChatCurrent");
        string source = info.source ?? "";
        int separator = source.LastIndexOf(" · ",StringComparison.Ordinal);
        current.Text = "Из " + (separator > 0 ? source.Substring(0,separator) : source);
        continueChat.ToolTip = String.IsNullOrEmpty(source) ? info.reason : "В этой вкладке · " + source;
        ToolTipService.SetShowOnDisabled(continueChat,true);
        Show(current, !compact && !String.IsNullOrEmpty(info.source));
        var origin = Get<TextBlock>("SourceLine");
        var location = Get<TextBlock>("ProjectLine");
        location.Text = String.IsNullOrEmpty(info.project) ? "Чаты в Orca" : "Проект · " + info.project;
        origin.Text = "В этой вкладке · " + source;
        Show(Get<DockPanel>("CompactSource"), compact && source.Length > 0);
        Remeasure(location); Remeasure(origin);
        var hint = Get<TextBlock>("ChatHint");
        hint.Text = String.Join(" ",new[] {info.startReason,info.reason}.Where(x=>!String.IsNullOrEmpty(x)).Distinct());
        Show(hint, hint.Text.Length > 0);
        Remeasure(project); Remeasure(current); Remeasure(hint);
    }

    private void FocusChat()
    {
        // Never put focus on the action that confirms a transfer of history.
        FocusControl(Confirming ? cancel : Back);
    }

    private bool ChatKeyDown(KeyCode key, bool repeat)
    {
        if (repeat && (key == KeyCode.Enter || key == KeyCode.Space)) return true;
        if (key != KeyCode.Down && key != KeyCode.Up) return false;
        var actions = Confirming ? new[] {cancel,accept} : new[] {newTab,newWindow,continueChat,useDefault};
        var choices = actions.Where(b=>b.IsEnabled).ToArray();
        if (choices.Length == 0) return true;
        int i = Array.FindIndex(choices, b=>b == FocusManager.GetFocusedElement(Window));
        if (i < 0) i = key == KeyCode.Down ? -1 : 0;
        var next = choices[(i + choices.Length + (key == KeyCode.Down ? 1 : -1)) % choices.Length];
        FocusControl(next);
        next.BringIntoView(); return true;
    }
}
