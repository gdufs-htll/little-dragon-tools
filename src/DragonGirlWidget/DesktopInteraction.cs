using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using Condition = System.Windows.Automation.Condition;

internal enum TaskInteraction { None, Answer, Approval }

internal struct DesktopPrompt
{
    internal readonly TaskInteraction Kind;
    internal readonly Rect Controls;
    internal readonly bool Remembered;
    private readonly AutomationElement anchor;
    private readonly AutomationElement viewport;
    private readonly double visibleScrollPosition;

    internal DesktopPrompt(TaskInteraction kind, Rect controls)
        : this(kind, controls, null, null, 0, false) { }

    private DesktopPrompt(TaskInteraction kind, Rect controls, AutomationElement anchor, AutomationElement viewport,
        double visibleScrollPosition, bool remembered)
    {
        Kind = kind;
        Controls = controls;
        this.anchor = anchor;
        this.viewport = viewport;
        this.visibleScrollPosition = visibleScrollPosition;
        Remembered = remembered;
    }

    internal DesktopPrompt Observe(TaskInteraction kind, Rect controls, AutomationElement element, AutomationElement root)
    {
        bool sameCard = Matches(element);
        AutomationElement container = sameCard ? viewport : FindViewport(element, root);
        Rect rootBounds = root.Current.BoundingRectangle;
        controls.Intersect(rootBounds);
        if (container != null)
            controls.Intersect(container.Current.BoundingRectangle);
        if (!controls.IsEmpty && (controls.Width <= 0 || controls.Height <= 0))
            controls = Rect.Empty;

        // Keep the last visible scroll position while the same card is clipped or virtualized.
        double position = controls.IsEmpty && sameCard ? visibleScrollPosition : ReadScrollPosition(container);
        return new DesktopPrompt(kind, controls, element, container, position, false);
    }

    private static AutomationElement FindViewport(AutomationElement element, AutomationElement root)
    {
        for (var parent = element; parent != null && !parent.Equals(root); parent = TreeWalker.RawViewWalker.GetParent(parent))
        {
            if (ReadScrollPosition(parent) >= 0)
                return parent;
        }
        return null;
    }

    private static double ReadScrollPosition(AutomationElement element)
    {
        object pattern;
        return element != null && element.TryGetCurrentPattern(ScrollPattern.Pattern, out pattern) ?
            ((ScrollPattern)pattern).Current.VerticalScrollPercent : ScrollPattern.NoScroll;
    }

    internal bool Matches(AutomationElement element)
    {
        return anchor != null && anchor.Equals(element);
    }

    internal DesktopPrompt WhileAwayFromCard(bool foundOffscreen, bool foundDisabled)
    {
        if (foundDisabled || anchor == null)
            return default(DesktopPrompt);
        if (foundOffscreen)
            return new DesktopPrompt(Kind, Rect.Empty, anchor, viewport, visibleScrollPosition, false);
        try
        {
            double position = ReadScrollPosition(viewport);
            if (position >= 0 && position + 0.5 < visibleScrollPosition)
                return new DesktopPrompt(Kind, Rect.Empty, anchor, viewport, visibleScrollPosition, true);
        }
        catch (ElementNotAvailableException) { }
        return default(DesktopPrompt);
    }
}

internal static class DesktopInteraction
{
    private struct Marker
    {
        internal AutomationElement Element;
        internal Rect Bounds;
        internal bool Offscreen;
    }

    private static readonly string[] AnswerStatus =
    {
        "正在等待你的回答", "等待你的回答", "等待你的回复", "等待你的回覆", "Waiting for your answer"
    };
    private static readonly string[] AnswerActions = { "提交", "下一步", "继续", "繼續", "Submit", "Next", "Continue" };
    private static readonly string[] AnswerControls =
    {
        "跳过", "跳過", "Skip", "上一个问题", "下一个问题", "上一題", "下一題", "Previous question", "Next question",
        "在此输入", "在此處輸入", "Type here", "或输入自己的回复", "或自行輸入回覆", "Or type your own response"
    };
    private static readonly string[] ApproveActions =
    {
        "允许一次", "允許一次", "允许此对话", "允許此對話", "允许本次对话使用", "允许所有修改", "允許所有編輯",
        "允许类似命令", "允許類似指令", "允许所选网站", "允许访问所有相关网站", "始终允许", "一律允許", "始终允许此应用",
        "批准请求", "核准請求", "Allow once", "Allow this conversation", "Always allow", "Always allow this app",
        "Allow selected sites", "Allow all relevant sites", "Allow similar commands", "Allow all edits", "Approve request"
    };
    private static readonly string[] GenericApprove = { "允许", "允許", "批准", "核准", "接受", "Allow", "Approve", "Accept" };
    private static readonly string[] DenyActions =
    {
        "拒绝", "拒絕", "全部拒绝", "拒绝请求", "拒絕請求", "Deny", "Deny all", "Decline", "Decline request", "Deny request"
    };
    private static readonly string[] ApprovalStatus = { "待批准", "等待批准", "等待核准", "Awaiting approval", "Waiting for approval" };
    private static readonly string[] ApprovalMenu = { "审批选项", "核准選項", "Approval options" };

    private static readonly Condition PromptMarkers = new OrCondition(Labels(AnswerStatus), Labels(AnswerActions),
        Labels(AnswerControls), Labels(ApproveActions), Labels(GenericApprove), Labels(DenyActions), Labels(ApprovalStatus),
        Labels(ApprovalMenu), new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.RadioButton));

    internal static DesktopPrompt Read(AutomationElement root, Rect composer, double gap, DesktopPrompt previous = default(DesktopPrompt))
    {
        var cache = new CacheRequest { TreeFilter = Automation.RawViewCondition };
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.IsEnabledProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.HelpTextProperty);
        AutomationElementCollection controls;
        using (cache.Activate())
            controls = root.FindAll(TreeScope.Descendants, PromptMarkers);

        var approvals = new List<Marker>();
        var generalApprovals = new List<Marker>();
        var denials = new List<Marker>();
        var approvalStatus = new List<Marker>();
        var submits = new List<Marker>();
        var answers = new List<Marker>();
        Rect approvalBounds = Rect.Empty;
        Rect approvalRow = Rect.Empty;
        AutomationElement approvalAnchor = null;
        AutomationElement answerAnchor = null;
        Marker answerStatus = default(Marker);
        bool foundOffscreen = false;
        bool foundDisabled = false;
        foreach (AutomationElement element in controls)
        {
            var info = element.Cached;
            Rect bounds = info.BoundingRectangle;
            bool hasBounds = !bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0;
            if (previous.Matches(element))
            {
                foundOffscreen = info.IsEnabled && info.IsOffscreen && hasBounds;
                foundDisabled = !info.IsEnabled;
            }
            if (!hasBounds ||
                (!composer.IsEmpty && (bounds.Left < composer.Left - gap || bounds.Right > composer.Right + gap)))
                continue;
            bool button = info.ControlType == ControlType.Button;
            string css = info.ClassName ?? string.Empty;
            var marker = new Marker { Element = element, Bounds = bounds, Offscreen = info.IsOffscreen };
            if (HasLabel(info, AnswerStatus) &&
                (info.ControlType == ControlType.StatusBar || css.Contains("text-tertiary") || css.Contains("sr-only") ||
                    HasStatusParent(element)))
                answerStatus = marker;
            if (HasLabel(info, ApprovalStatus))
                approvalStatus.Add(marker);
            if (button && HasLabel(info, AnswerActions))
                submits.Add(marker);
            if (!info.IsEnabled)
                continue;

            if (info.ControlType == ControlType.RadioButton || HasLabel(info, AnswerControls))
                answers.Add(marker);
            if (!button)
                continue;
            bool approve = HasLabel(info, ApproveActions);
            bool generalApprove = HasLabel(info, GenericApprove);
            if (css.Contains("/approval-card") && (approve || generalApprove || HasLabel(info, ApprovalMenu)))
                RecordApproval(marker, ref approvalRow, ref approvalBounds, ref approvalAnchor);
            if (approve)
                approvals.Add(marker);
            else if (generalApprove)
                generalApprovals.Add(marker);
            else if (HasLabel(info, DenyActions))
                denials.Add(marker);
        }
        foreach (Marker deny in denials)
        {
            foreach (Marker allow in approvals)
            {
                if (Nearby(allow.Bounds, deny.Bounds, gap * 3, gap))
                {
                    RecordApproval(allow, ref approvalRow, ref approvalBounds, ref approvalAnchor);
                    RecordApproval(deny, ref approvalRow, ref approvalBounds, ref approvalAnchor);
                }
            }
            foreach (Marker allow in generalApprovals)
            {
                if (Nearby(allow.Bounds, deny.Bounds, gap * 3, gap) &&
                    approvalStatus.Exists(status => Nearby(allow.Bounds, status.Bounds, gap * 4, gap * 2)))
                {
                    RecordApproval(allow, ref approvalRow, ref approvalBounds, ref approvalAnchor);
                    RecordApproval(deny, ref approvalRow, ref approvalBounds, ref approvalAnchor);
                }
            }
        }
        if (approvalAnchor != null)
        {
            // A card can put the default and alternative choices at opposite ends of the same row.
            foreach (List<Marker> group in new[] { approvals, generalApprovals, denials })
            {
                foreach (Marker button in group)
                {
                    if (!button.Offscreen && Nearby(approvalRow, button.Bounds, gap * 6, gap / 3))
                        approvalBounds.Union(button.Bounds);
                }
            }
            return previous.Observe(TaskInteraction.Approval, approvalBounds, approvalAnchor, root);
        }

        Rect answerBounds = Rect.Empty;
        foreach (Marker submit in submits)
        {
            foreach (Marker answer in answers)
            {
                if (!Nearby(submit.Bounds, answer.Bounds, gap * 5, gap * 2.5))
                    continue;
                if (answerAnchor == null)
                    answerAnchor = answer.Element;
                if (!submit.Offscreen)
                    answerBounds.Union(submit.Bounds);
                if (!answer.Offscreen)
                    answerBounds.Union(answer.Bounds);
            }
        }
        answerAnchor = answerAnchor ?? answerStatus.Element;
        if (answerAnchor != null)
            return previous.Observe(TaskInteraction.Answer, answerBounds, answerAnchor, root);
        return previous.WhileAwayFromCard(foundOffscreen, foundDisabled);
    }

    private static void RecordApproval(Marker button, ref Rect row, ref Rect visible, ref AutomationElement anchor)
    {
        row.Union(button.Bounds);
        if (anchor == null)
            anchor = button.Element;
        if (!button.Offscreen)
            visible.Union(button.Bounds);
    }

    private static bool HasStatusParent(AutomationElement element)
    {
        for (int depth = 0; depth < 3 && element != null; depth++)
        {
            element = TreeWalker.RawViewWalker.GetParent(element);
            if (element != null && element.Current.ControlType == ControlType.StatusBar)
                return true;
        }
        return false;
    }

    private static bool Nearby(Rect first, Rect second, double horizontal, double vertical)
    {
        return first.Left < second.Right + horizontal && second.Left < first.Right + horizontal &&
            first.Top < second.Bottom + vertical && second.Top < first.Bottom + vertical;
    }

    private static bool HasLabel(AutomationElement.AutomationElementInformation info, string[] labels)
    {
        return Array.IndexOf(labels, info.Name) >= 0 || Array.IndexOf(labels, info.HelpText) >= 0;
    }

    private static Condition Labels(string[] labels)
    {
        var conditions = new Condition[labels.Length * 2];
        for (int i = 0; i < labels.Length; i++)
        {
            conditions[i * 2] = new PropertyCondition(AutomationElement.NameProperty, labels[i]);
            conditions[i * 2 + 1] = new PropertyCondition(AutomationElement.HelpTextProperty, labels[i]);
        }
        return new OrCondition(conditions);
    }
}
