using System;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using Condition = System.Windows.Automation.Condition;

internal struct WorkTurnSample
{
    internal string Id;
    internal string Title;
    internal bool HasActivityTitle;
    internal bool IsWorking;
    internal bool HasResponseActions;
}

internal static class WorkTurnReader
{
    private static readonly Condition TurnControls = new OrCondition(
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.StatusBar),
        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group));
    private static readonly string[] UserHeading = { "你说：", "你說：", "您說：", "You said:" };
    private static readonly string[] AssistantHeading = { "ChatGPT 说：", "ChatGPT 說：", "ChatGPT said:" };
    private static readonly string[] Copy = { "复制", "複製", "Copy", "Copy response" };
    private static readonly string[] Feedback =
    {
        "反馈", "意見回饋", "回饋", "回复优秀", "回复不佳", "撤销反馈", "好評", "差評",
        "Feedback", "Good response", "Bad response", "Undo feedback"
    };
    private static readonly string[] GenericLabels =
    {
        "正在处理", "处理中", "正在思考", "正在工作", "运行了命令", "正在运行命令", "运行命令", "已运行命令",
        "處理中", "正在思考", "已執行指令", "思考中", "Working", "Thinking", "Ran command", "Running command"
    };
    private static readonly Regex WorkStatement = new Regex(
        @"^(?:(?:主人|好|好的|收到|可以)[，,!！。]\s*)*(?:我(?:会|先|将|来|准备|打算|现在|这就)|I(?:'ll| will| plan to)\s+)([^，,。.!！?？;；\r\n]+)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static WorkTurnSample Read(AutomationElement root, Rect editor, double gap)
    {
        var cache = new CacheRequest { AutomationElementMode = AutomationElementMode.None, TreeFilter = Automation.RawViewCondition };
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        cache.Add(AutomationElement.RuntimeIdProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        AutomationElementCollection controls;
        using (cache.Activate())
            controls = root.FindAll(TreeScope.Descendants, TurnControls);

        var turn = new WorkTurnSample();
        var opener = new StringBuilder();
        double openerTop = double.NaN;
        bool hasAssistant = false;
        Rect responseCopy = Rect.Empty;
        Rect activeLabel = Rect.Empty;
        foreach (AutomationElement control in controls)
        {
            var info = control.Cached;
            Rect bounds = info.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Top >= editor.Top || bounds.Right < editor.Left - gap / 2 ||
                bounds.Left < editor.Left - gap || bounds.Left > editor.Right + gap / 2)
                continue;

            string name = info.Name ?? string.Empty;
            string css = info.ClassName ?? string.Empty;
            bool isHeading = info.ControlType == ControlType.Text && css.Contains("sr-only");
            if (isHeading && Array.IndexOf(UserHeading, name) >= 0)
            {
                var id = control.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty) as int[];
                turn = new WorkTurnSample { Id = id == null || id.Length == 0 ? null : string.Join(".", id) };
                opener.Clear();
                openerTop = double.NaN;
                hasAssistant = false;
                responseCopy = Rect.Empty;
                activeLabel = Rect.Empty;
                continue;
            }
            if (turn.Id == null)
                continue;
            if (Array.IndexOf(AssistantHeading, name) >= 0)
            {
                if (isHeading)
                    hasAssistant = true;
                continue;
            }
            if (info.IsOffscreen)
                continue;

            // Expanded activity and the live status line can outlast the composer's Stop button.
            bool statusLine = css.Contains("line-S25zNm") || css.Contains("workingTextShimmer-") || css.Contains("activeCommentary-");
            bool activity = css.Contains("activity-header") || css.Contains("summary-fnAD_7") || css.Contains("execDescendants-");
            if (statusLine || (activity && css.Contains("loading-shimmer")))
            {
                turn.IsWorking = true;
                activeLabel = bounds;
            }
            bool labelInStatus = !activeLabel.IsEmpty && info.ControlType == ControlType.Text &&
                bounds.Top >= activeLabel.Top && bounds.Bottom <= activeLabel.Bottom + 2 && bounds.Left >= activeLabel.Left;
            if (statusLine || activity || labelInStatus)
            {
                string title = ShortLabel(name);
                if (title != null)
                {
                    turn.Title = title;
                    turn.HasActivityTitle = true;
                }
                continue;
            }
            if (!hasAssistant)
                continue;

            // The finished assistant reply has its own copy + feedback controls on the same row.
            if (info.ControlType == ControlType.Button && bounds.Left < editor.Left + gap * 1.6)
            {
                if (Array.IndexOf(Copy, name) >= 0)
                    responseCopy = bounds;
                else if (Array.IndexOf(Feedback, name) >= 0 && !responseCopy.IsEmpty &&
                    Math.Abs(responseCopy.Top - bounds.Top) <= gap / 12 && bounds.Left >= responseCopy.Left &&
                    bounds.Left - responseCopy.Right <= gap)
                    turn.HasResponseActions = true;
                continue;
            }
            if (info.ControlType != ControlType.Text || string.IsNullOrWhiteSpace(name) || opener.Length >= 160)
                continue;
            if (double.IsNaN(openerTop))
                openerTop = bounds.Top;
            if (bounds.Top - openerTop <= gap / 4)
                opener.Append(name);
        }
        if (!turn.HasActivityTitle)
        {
            Match action = WorkStatement.Match(opener.ToString().Trim());
            if (action.Success)
                turn.Title = ShortLabel(action.Groups[1].Value);
        }
        return turn;
    }

    private static string ShortLabel(string name)
    {
        string label = name.Trim().TrimEnd('…', '.').TrimEnd();
        if (label.Length < 4 || label.Length > 60 || label.IndexOfAny(new[] { '\r', '\n' }) >= 0 ||
            label.Contains(":\\") || label.Contains("://") || label.StartsWith("已工作", StringComparison.Ordinal) ||
            label.StartsWith("Worked for", StringComparison.OrdinalIgnoreCase) || Array.Exists(GenericLabels,
                item => string.Equals(item, label, StringComparison.OrdinalIgnoreCase)))
            return null;
        return label;
    }
}
