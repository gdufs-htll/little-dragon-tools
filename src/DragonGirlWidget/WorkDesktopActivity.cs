using System;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using Condition = System.Windows.Automation.Condition;

internal enum ActivitySource { Automatic, Codex, Work = 3 }

internal sealed class WorkDesktopActivity
{
    internal struct Sample
    {
        internal bool Available;
        internal bool Working;
        internal ActivitySource Source;
        internal string ComposerId;
        internal string Conversation;
        internal DesktopPrompt Prompt;
        internal WorkTurnSample Turn;
        internal TaskInteraction Interaction { get { return Prompt.Kind; } }
    }

    internal struct CodexView
    {
        internal bool Available;
        internal string Title;
        internal DesktopPrompt Prompt;
    }

    private static readonly string[] OrdinaryChatLabels =
    {
        "Ask ChatGPT", "Message ChatGPT", "问 ChatGPT", "问问 ChatGPT", "询问 ChatGPT", "向 ChatGPT 提问",
        "给 ChatGPT 发消息", "向 ChatGPT 发送消息", "詢問 ChatGPT", "問問 ChatGPT", "向 ChatGPT 傳送訊息"
    };
    private static readonly string[] WorkEditorLabels =
    {
        "Work with ChatGPT", "使用 ChatGPT Work", "與 ChatGPT 一起工作", "與 ChatGPT 協作"
    };
    private static readonly string[] CodexEditorLabels =
    {
        "Work with Codex", "Do anything", "随心输入", "想做什麼都可以", "与 Codex 协作", "与 Codex 一起工作",
        "和 Codex 一起工作", "與 Codex 協作", "與 Codex 一起工作", "提出后续变更要求",
        "要求提供后续变更或 @ 提及智能体", "可向 Codex 询问任何问题。输入 @ 使用插件或提及文件"
    };
    private static readonly string[] GenericEditorLabels =
    {
        "Ask anything…", "Ask anything", "输入消息", "有什么想问的？", "尽管问", "随便问",
        "Working…", "Working...", "处理中…", "处理中...", "處理中…",
        "可向 ChatGPT 询问任何问题。输入 @ 使用插件或提及文件"
    };
    private static readonly Condition ChatEditor = new OrCondition(
        Labels(OrdinaryChatLabels), new PropertyCondition(AutomationElement.AutomationIdProperty, "prompt-textarea"));
    private static readonly Condition WorkEditor = Labels(WorkEditorLabels);
    private static readonly Condition CodexEditor = Labels(CodexEditorLabels);
    private static readonly Condition GenericEditor = Labels(GenericEditorLabels);
    private static readonly Condition OnScreen = new PropertyCondition(AutomationElement.IsOffscreenProperty, false);
    private static readonly Condition WorkModeButton = Visible(ControlType.Button,
        Labels("Switch mode, current mode: ChatGPT Work", "切换模式，当前模式：ChatGPT 工作",
            "切換模式，目前模式：ChatGPT 工作", "切換模式，目前模式：ChatGPT Work"));
    private static readonly Condition CodexModeButton = Visible(ControlType.Button,
        Labels("Switch mode, current mode: Codex", "切换模式，当前模式：Codex", "切換模式，目前模式：Codex"));
    private static readonly Condition EditorControl = new OrCondition(
        OfType(ControlType.Edit), OfType(ControlType.Document));
    private static readonly Condition WorkStopButton = Visible(ControlType.Button,
        Labels("Stop", "Stop generation", "Stop generating", "Stop responding", "Stop streaming",
            "停止", "停止生成", "停止回复", "停止回答", "停止回覆", "停止回应", "停止回應", "Stop task", "停止任务", "停止任務"));
    private static readonly Condition Editors = new AndCondition(EditorControl, OnScreen,
        new OrCondition(ChatEditor, WorkEditor, CodexEditor, GenericEditor));
    private static readonly Condition WebDocument = Visible(ControlType.Document,
        new PropertyCondition(AutomationElement.AutomationIdProperty, "RootWebArea"));
    private static readonly string[] UntitledPages =
    {
        "ChatGPT", "ChatGPT Work", "ChatGPT 工作", "Chat", "Work", "Codex", "Home", "首页", "首頁",
        "New chat", "New task", "Untitled", "新聊天", "新对话", "新對話", "新任务", "新任務", "未命名",
        "Codex is your coding agent"
    };

    // Work's turn markers, tool labels and assistant opening line are scoped to the current composer.
    internal Sample Read(IntPtr window, ActivitySource preference, Sample previous, double maximumGap)
    {
        try
        {
            var root = AutomationElement.FromHandle(window);
            if (root == null)
                return default(Sample);

            var editor = root.FindFirst(TreeScope.Descendants, Editors);
            if (editor == null)
                return ReadWithComposerReplaced(root, preference, previous, maximumGap);
            var info = editor.Current;
            if (HasLabel(info, CodexEditorLabels))
                return new Sample { Available = true, Source = ActivitySource.Codex };
            if (HasLabel(info, OrdinaryChatLabels))
                return new Sample { Available = true };

            Rect editorBounds = info.BoundingRectangle;
            if (editorBounds.IsEmpty || editorBounds.Width <= 0 || editorBounds.Height <= 0)
                return default(Sample);

            int[] runtimeId = editor.GetRuntimeId();
            if (runtimeId == null || runtimeId.Length == 0)
                return default(Sample);
            string composerId = string.Join(".", Array.ConvertAll(runtimeId, value => value.ToString(CultureInfo.InvariantCulture)));
            bool isWork = HasLabel(info, WorkEditorLabels) ||
                (previous.Source == ActivitySource.Work && previous.ComposerId == composerId) ||
                root.FindFirst(TreeScope.Descendants, WorkModeButton) != null;
            if (!isWork)
            {
                if (info.AutomationId == "prompt-textarea")
                    return new Sample { Available = true };
                if (preference != ActivitySource.Work)
                    return default(Sample);
            }
            if (preference == ActivitySource.Codex)
                return new Sample { Available = true, Source = ActivitySource.Work, ComposerId = composerId };
            string conversation = ReadConversationTitle(root);
            var priorPrompt = previous.Source == ActivitySource.Work && SameConversation(conversation, previous.Conversation) ?
                previous.Prompt : default(DesktopPrompt);

            bool replying = false;
            foreach (AutomationElement button in root.FindAll(TreeScope.Descendants, WorkStopButton))
            {
                Rect bounds = button.Current.BoundingRectangle;
                if (!bounds.IsEmpty && bounds.Right > editorBounds.Left + editorBounds.Width / 2 &&
                    bounds.Right <= editorBounds.Right + maximumGap && bounds.Top >= editorBounds.Top - maximumGap / 2 &&
                    bounds.Bottom <= editorBounds.Bottom + maximumGap)
                {
                    replying = true;
                    break;
                }
            }
            var turn = WorkTurnReader.Read(root, editorBounds, maximumGap);
            return new Sample
            {
                Available = true,
                Working = replying || turn.IsWorking,
                Source = ActivitySource.Work,
                ComposerId = composerId,
                Conversation = conversation ?? previous.Conversation,
                Prompt = DesktopInteraction.Read(root, editorBounds, maximumGap, priorPrompt),
                Turn = turn
            };
        }
        catch (ElementNotAvailableException) { return default(Sample); }
        catch (InvalidOperationException) { return default(Sample); }
        catch (ArgumentException) { return default(Sample); }
        catch (COMException) { return default(Sample); }
        catch (UnauthorizedAccessException) { return default(Sample); }
    }

    private static Sample ReadWithComposerReplaced(AutomationElement root, ActivitySource preference, Sample previous, double gap)
    {
        ActivitySource source = previous.Source;
        if (root.FindFirst(TreeScope.Descendants, WorkModeButton) != null)
            source = ActivitySource.Work;
        else if (root.FindFirst(TreeScope.Descendants, CodexModeButton) != null)
            source = ActivitySource.Codex;
        else if (source == ActivitySource.Automatic)
            source = preference;
        if (source == ActivitySource.Automatic)
            return default(Sample);
        string conversation = ReadConversationTitle(root);
        bool sameConversation = source == previous.Source && SameConversation(conversation, previous.Conversation);
        DesktopPrompt pending = DesktopInteraction.Read(root, Rect.Empty, gap,
            sameConversation ? previous.Prompt : default(DesktopPrompt));
        if (pending.Kind == TaskInteraction.None && (sameConversation || conversation == null))
            return default(Sample);
        return new Sample
        {
            Available = true,
            Source = source,
            ComposerId = sameConversation ? previous.ComposerId : null,
            Conversation = conversation ?? (sameConversation ? previous.Conversation : null),
            Prompt = pending,
            Turn = !sameConversation || previous.Turn.HasResponseActions ? default(WorkTurnSample) : previous.Turn
        };
    }

    private static bool SameConversation(string current, string previous)
    {
        return current == null || previous == null || current == previous;
    }

    private static string ReadConversationTitle(AutomationElement root)
    {
        var document = root == null ? null : root.FindFirst(TreeScope.Descendants, WebDocument);
        string name = document == null ? null : document.Current.Name;
        if (string.IsNullOrWhiteSpace(name))
            return null;
        string title = name.Trim();
        if (Array.Exists(UntitledPages,
            label => string.Equals(label, title, StringComparison.OrdinalIgnoreCase)))
            return null;
        return title;
    }

    internal static CodexView ReadCodexWindow(IntPtr window, double gap, string previousTitle, DesktopPrompt previousPrompt)
    {
        try
        {
            var root = AutomationElement.FromHandle(window);
            if (root == null)
                return default(CodexView);
            var editor = root.FindFirst(TreeScope.Descendants, new AndCondition(EditorControl, OnScreen, CodexEditor));
            string title = ReadConversationTitle(root);
            return new CodexView
            {
                Available = true,
                Title = title,
                Prompt = DesktopInteraction.Read(root, editor == null ? Rect.Empty : editor.Current.BoundingRectangle, gap,
                    SameConversation(title, previousTitle) ? previousPrompt : default(DesktopPrompt))
            };
        }
        catch (ElementNotAvailableException) { return default(CodexView); }
        catch (InvalidOperationException) { return default(CodexView); }
        catch (ArgumentException) { return default(CodexView); }
        catch (COMException) { return default(CodexView); }
        catch (UnauthorizedAccessException) { return default(CodexView); }
    }

    private static bool HasLabel(AutomationElement.AutomationElementInformation info, string[] labels)
    {
        return Array.IndexOf(labels, info.Name) >= 0 || Array.IndexOf(labels, info.HelpText) >= 0;
    }

    private static Condition OfType(ControlType type)
    {
        return new PropertyCondition(AutomationElement.ControlTypeProperty, type);
    }

    private static Condition Visible(ControlType type, Condition filter)
    {
        return new AndCondition(filter, OfType(type), OnScreen);
    }

    private static Condition Labels(params string[] labels)
    {
        var conditions = new Condition[labels.Length * 2];
        for (int i = 0; i < labels.Length; i++)
        {
            conditions[2 * i] = new PropertyCondition(AutomationElement.NameProperty, labels[i]);
            conditions[2 * i + 1] = new PropertyCondition(AutomationElement.HelpTextProperty, labels[i]);
        }
        return new OrCondition(conditions);
    }
}

internal sealed class WorkTaskTracker
{
    private string composerId;
    private string conversation;
    private int readyReads;
    private int unavailableReads;
    private string workTurnId;
    private string priorWorkTurnId;
    private bool hasWorkActivityTitle;
    internal ActivitySnapshot Current { get; private set; }

    private void Reset()
    {
        composerId = null;
        unavailableReads = 0;
        ClearCurrent();
    }

    internal void Observe(WorkDesktopActivity.Sample sample, DateTimeOffset now)
    {
        if (!sample.Available)
        {
            readyReads = 0;
            if (Current != null && Current.WaitingForConfirmation)
            {
                Current.InteractionControls = Rect.Empty;
                return;
            }
            if (++unavailableReads == 3)
                Reset();
            return;
        }
        if (sample.Conversation != null && conversation != null && sample.Conversation != conversation)
            Reset();
        conversation = sample.Conversation ?? conversation;
        bool sameWorkTurn = workTurnId != null && workTurnId == sample.Turn.Id;
        bool hiddenPrompt = sample.Interaction != TaskInteraction.None && sample.Prompt.Controls.IsEmpty &&
            Current != null && Current.WaitingForConfirmation;
        if (composerId != sample.ComposerId && !sameWorkTurn && !hiddenPrompt)
            Reset();
        composerId = sample.ComposerId;
        unavailableReads = 0;

        WorkTurnSample turn = sample.Turn;
        bool waiting = sample.Interaction != TaskInteraction.None &&
            !(sample.Prompt.Remembered && sameWorkTurn && turn.HasResponseActions && !sample.Working);
        if (workTurnId != null && turn.Id != null && turn.Id != workTurnId && !hiddenPrompt)
            ClearCurrent();

        if (Current == null || Current.Finished)
        {
            // A still-visible footer belongs to the preceding reply until a new turn is observed.
            if (!waiting && (!sample.Working || (Current != null && turn.HasResponseActions)))
                return;
            ClearCurrent();
            priorWorkTurnId = turn.HasResponseActions ? turn.Id : null;
            Current = new ActivitySnapshot { TurnId = Guid.NewGuid().ToString("N"), Title = null, Start = now, Source = ActivitySource.Work };
        }

        if (workTurnId == null && turn.Id != null && (!turn.HasResponseActions || turn.Id != priorWorkTurnId))
            workTurnId = turn.Id;
        bool sameTurn = workTurnId != null && turn.Id == workTurnId;
        if (sameTurn && !string.IsNullOrEmpty(turn.Title) && (turn.HasActivityTitle || !hasWorkActivityTitle))
        {
            Current.Title = turn.Title;
            hasWorkActivityTitle = turn.HasActivityTitle;
        }
        Current.Interaction = waiting ? sample.Interaction : TaskInteraction.None;
        Current.InteractionControls = waiting ? sample.Prompt.Controls : Rect.Empty;
        Current.WaitingForResult = !sample.Working && !waiting;
        if (waiting || sample.Working || !sameTurn || !turn.HasResponseActions)
            readyReads = 0;
        else if (++readyReads >= 2)
        {
            Current.End = now;
            Current.Result = "这轮任务已结束。";
            Current.WaitingForResult = false;
            Current.Finished = true;
        }
    }

    private void ClearCurrent()
    {
        readyReads = 0;
        workTurnId = null;
        priorWorkTurnId = null;
        hasWorkActivityTitle = false;
        Current = null;
    }
}
