using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Ellipse = System.Windows.Shapes.Ellipse;
using ShapePath = System.Windows.Shapes.Path;

internal sealed class DragonThoughtBubble : Grid
{
    internal const double PreferredWidth = 252;
    internal const double MinimumWidth = 170;
    internal const double PreferredTipRatio = 0.49;
    private const double BodyRatio = 1.6;
    private const double BodyTop = 7;
    private const double TailSpace = 65;
    private const double NearDotBottom = 25;

    private readonly ScaleTransform scale = new ScaleTransform();
    private readonly ShapePath body;
    private readonly Ellipse nearDot;
    private readonly Ellipse farDot;
    private readonly TextBlock confirmationLabel;
    private readonly Brush completedInk = new SolidColorBrush(Color.FromRgb(59, 114, 94));
    private readonly TextBlock mainLine;
    private readonly TextBlock detail;
    private readonly ProgressBar progress;
    private readonly StackPanel copy;
    private int animation;
    private bool closing;
    private double lastTip;
    private double lastShapeWidth;

    internal DragonThoughtBubble()
    {
        Width = PreferredWidth;
        HorizontalAlignment = HorizontalAlignment.Right;
        Visibility = Visibility.Collapsed;
        RenderTransform = scale;
        IsHitTestVisible = false;

        var stroke = new SolidColorBrush(Color.FromRgb(62, 40, 96));
        var fill = new SolidColorBrush(Color.FromRgb(255, 253, 255));
        body = new ShapePath { Fill = fill, Stroke = stroke, StrokeThickness = 4, Stretch = Stretch.None };
        Children.Add(body);
        nearDot = Dot(fill, stroke, 18, 13, NearDotBottom);
        farDot = Dot(fill, stroke, 12, 9, 1);
        Children.Add(nearDot);
        Children.Add(farDot);

        mainLine = new TextBlock
        {
            Foreground = stroke, FontSize = 18, FontWeight = FontWeights.SemiBold,
            TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 44,
            LineHeight = 22, LineStackingStrategy = LineStackingStrategy.BlockLineHeight
        };
        detail = new TextBlock
        {
            Foreground = new SolidColorBrush(Color.FromRgb(105, 79, 145)), FontSize = 13,
            TextAlignment = TextAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 4, 0, 5), ToolTip = "从本轮开始计算的用时"
        };
        progress = new ProgressBar
        {
            Minimum = 0, Maximum = 1, Height = 4, BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Color.FromRgb(231, 222, 244)),
            Foreground = new SolidColorBrush(Color.FromRgb(134, 97, 194)),
            Margin = new Thickness(9, 0, 9, 0)
        };
        copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        confirmationLabel = new TextBlock
        {
            Text = "等你确认", Foreground = detail.Foreground,
            FontSize = 13, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 5), Visibility = Visibility.Collapsed
        };
        copy.Children.Add(confirmationLabel);
        copy.Children.Add(mainLine);
        copy.Children.Add(detail);
        copy.Children.Add(progress);
        Children.Add(copy);
        AimAt(PreferredWidth * PreferredTipRatio);
    }

    internal static double HeightForWidth(double width)
    {
        return Math.Ceiling((width - 10) / BodyRatio) + TailSpace;
    }

    internal static double TipForWidth(double width)
    {
        return HeightForWidth(width) - 5.5;
    }

    private static Ellipse Dot(Brush fill, Brush stroke, double width, double height, double bottom)
    {
        return new Ellipse
        {
            Width = width, Height = height, Fill = fill, Stroke = stroke, StrokeThickness = 3.2,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, bottom)
        };
    }

    internal void AimAt(double tip)
    {
        tip = Math.Max(57, Math.Min(Width - 14, tip));
        if (Math.Abs(tip - lastTip) < 0.1 && Math.Abs(Width - lastShapeWidth) < 0.1)
            return;
        lastTip = tip;
        lastShapeWidth = Width;

        Height = HeightForWidth(Width);
        double bodyHeight = Height - TailSpace;
        var oval = new EllipseGeometry(new Rect(5, BodyTop, Width - 10, bodyHeight));
        double bend = tip - 34;
        double x = (bend - oval.Center.X) / oval.RadiusX;
        double edge = oval.Center.Y + oval.RadiusY * Math.Sqrt(Math.Max(0, 1 - x * x));
        var lip = new EllipseGeometry(new Point(bend, edge - 1), 16, 10);
        body.Data = Geometry.Combine(oval, lip, GeometryCombineMode.Union, null);
        copy.Margin = new Thickness(24, BodyTop, 24, TailSpace - BodyTop);

        double farX = Math.Min(Width - 8, tip + 12);
        nearDot.Margin = new Thickness(bend + 1, 0, 0, NearDotBottom);
        farDot.Margin = new Thickness(farX - 6, 0, 0, 1);
        RenderTransformOrigin = new Point(farX / Width, TipForWidth(Width) / Height);
    }

    internal bool IsOpen { get { return Visibility == Visibility.Visible && !closing; } }

    internal void Greeting(string words)
    {
        IsHitTestVisible = false;
        SetCaption(null);
        mainLine.Text = words;
        detail.Visibility = Visibility.Collapsed;
        progress.Visibility = Visibility.Collapsed;
        progress.IsIndeterminate = false;
    }

    internal void TaskStatus(ActivitySnapshot snapshot, DateTimeOffset now)
    {
        IsHitTestVisible = true;
        Cursor = Cursors.Hand;
        SetCaption(snapshot.PendingInteraction == TaskInteraction.Approval ? "等你授权" :
            snapshot.WaitingForConfirmation ? "等你回答" : null);
        if (snapshot.WaitingForConfirmation)
        {
            mainLine.Text = snapshot.Confirmation ?? (snapshot.PendingInteraction == TaskInteraction.Approval ?
                "请在对话里查看授权请求" : "请在对话里回答问题");
            ToolTip = mainLine.Text;
            detail.Visibility = Visibility.Collapsed;
            progress.Visibility = Visibility.Collapsed;
            progress.IsIndeterminate = false;
            return;
        }

        mainLine.Text = snapshot.Title;
        if (snapshot.IsWork && string.IsNullOrEmpty(snapshot.Title))
            mainLine.Text = snapshot.Finished ? "Work" : "Work 任务";
        else
            ToolTip = snapshot.Title;
        detail.Visibility = Visibility.Visible;
        bool hasSteps = HasStepProgress(snapshot);
        bool showActivity = !snapshot.Finished && !snapshot.Interrupted && !snapshot.WaitingForResult && !hasSteps;
        progress.IsIndeterminate = showActivity;
        progress.Visibility = hasSteps || showActivity ? Visibility.Visible : Visibility.Collapsed;
        progress.Value = hasSteps ? (double)CompletedSteps(snapshot) / snapshot.Total : 0;
        AutomationProperties.SetName(progress, hasSteps ? "计划步骤进度" : "处理中提示");
        progress.ToolTip = hasSteps ? "计划步骤进度" : "处理中 · 计时见上方";
        UpdateElapsed(snapshot, now);
    }

    internal void UpdateElapsed(ActivitySnapshot snapshot, DateTimeOffset now)
    {
        if (snapshot.WaitingForConfirmation)
            return;
        string duration = FormatElapsed(snapshot, now);
        string stage = snapshot.Finished ? (snapshot.IsWork ? "已结束" : "已完成") :
            snapshot.Interrupted ? "已停止" : snapshot.WaitingForResult ? "等待结果" : snapshot.Stage;
        string text = stage + " · " + duration;
        if (HasStepProgress(snapshot))
        {
            string steps = string.Format(CultureInfo.InvariantCulture, "{0}/{1} 步", CompletedSteps(snapshot), snapshot.Total);
            text = Width < 214 ? steps + " · " + duration : stage + " · " + steps + " · " + duration;
        }
        if (detail.Text != text)
            detail.Text = text;
    }

    private static bool HasStepProgress(ActivitySnapshot snapshot)
    {
        return snapshot.Total > 0 && !snapshot.Finished && !snapshot.Interrupted;
    }

    private static int CompletedSteps(ActivitySnapshot snapshot)
    {
        return Math.Max(0, Math.Min(snapshot.Completed, snapshot.Total));
    }

    private static string FormatElapsed(ActivitySnapshot snapshot, DateTimeOffset now)
    {
        if (snapshot.Start == default(DateTimeOffset) ||
            ((snapshot.Finished || snapshot.Interrupted) && snapshot.End == default(DateTimeOffset)))
            return "—";
        TimeSpan elapsed = snapshot.ElapsedAt(now);
        return elapsed.TotalHours < 1 ? elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture) :
            string.Format(CultureInfo.InvariantCulture, "{0}:{1:00}:{2:00}", (long)elapsed.TotalHours, elapsed.Minutes, elapsed.Seconds);
    }

    internal void Completed(ActivitySnapshot snapshot)
    {
        IsHitTestVisible = true;
        Cursor = Cursors.Hand;
        bool showTitle = snapshot.IsWork && !string.IsNullOrEmpty(snapshot.Title);
        SetCaption(snapshot.IsWork ? (showTitle ? "Work · 已结束" : "Work") : "这轮已完成", true);
        string message = showTitle ? snapshot.Title : snapshot.Result;
        var text = new StringInfo(message);
        mainLine.Text = text.LengthInTextElements <= 36 ? message : text.SubstringByTextElements(0, 35) + "…";
        ToolTip = message;
        detail.Text = FormatElapsed(snapshot, snapshot.End) + " · 点击收起";
        detail.Visibility = Visibility.Visible;
        progress.IsIndeterminate = false;
        progress.Visibility = Visibility.Collapsed;
    }

    private void SetCaption(string caption, bool completed = false)
    {
        bool show = !string.IsNullOrEmpty(caption);
        confirmationLabel.Text = caption;
        confirmationLabel.Foreground = completed ? completedInk : detail.Foreground;
        confirmationLabel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        mainLine.FontSize = show ? 16 : 18;
        mainLine.LineHeight = show ? 20 : 22;
        mainLine.MaxHeight = show ? 60 : 44;
        ToolTip = null;
    }

    internal void Pop()
    {
        animation++;
        closing = false;
        Visibility = Visibility.Visible;
        var spring = new DoubleAnimationUsingKeyFrames
        {
            Duration = new Duration(TimeSpan.FromMilliseconds(350))
        };
        spring.KeyFrames.Add(new LinearDoubleKeyFrame(0.23, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        spring.KeyFrames.Add(new EasingDoubleKeyFrame(1.04, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(225)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        spring.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(350)),
            new QuadraticEase { EasingMode = EasingMode.EaseInOut }));
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, spring);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, spring);
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
    }

    internal void Pulse()
    {
        if (IsOpen && scale.ScaleX >= 0.94)
            DragonSpring.Bounce(scale, 0.021, 0.065);
    }

    internal void Dismiss(bool animated)
    {
        if (Visibility != Visibility.Visible || (closing && animated))
            return;
        int revision = ++animation;
        if (!animated)
        {
            Collapse();
            return;
        }

        closing = true;
        var duration = TimeSpan.FromMilliseconds(155);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(scale.ScaleX, 0.72, duration));
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(scale.ScaleY, 0.72, duration));
        var fade = new DoubleAnimation(Opacity, 0, TimeSpan.FromMilliseconds(155));
        fade.Completed += delegate { if (animation == revision) Collapse(); };
        BeginAnimation(OpacityProperty, fade);
    }

    private void Collapse()
    {
        Visibility = Visibility.Collapsed;
        closing = false;
        progress.IsIndeterminate = false;
        BeginAnimation(OpacityProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }
}

internal static class DragonSpring
{
    internal static void Bounce(ScaleTransform target, double width, double depth)
    {
        target.BeginAnimation(ScaleTransform.ScaleXProperty,
            Motion(target.ScaleX, 1 + width, 1 - width * 0.62, 1 + width * 0.24));
        target.BeginAnimation(ScaleTransform.ScaleYProperty,
            Motion(target.ScaleY, 1 - depth, 1, 1 - depth * 0.19));
    }

    private static DoubleAnimationUsingKeyFrames Motion(double start, double press, double release, double settle)
    {
        var motion = new DoubleAnimationUsingKeyFrames
        {
            FillBehavior = FillBehavior.Stop, Duration = new Duration(TimeSpan.FromMilliseconds(390))
        };
        motion.KeyFrames.Add(new LinearDoubleKeyFrame(start, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        motion.KeyFrames.Add(Step(press, 74));
        motion.KeyFrames.Add(Step(release, 181));
        motion.KeyFrames.Add(Step(settle, 268));
        motion.KeyFrames.Add(Step(1, 390));
        return motion;
    }

    private static EasingDoubleKeyFrame Step(double value, int milliseconds)
    {
        return new EasingDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(milliseconds)),
            new QuadraticEase { EasingMode = EasingMode.EaseInOut });
    }
}

internal sealed class DragonGreetings
{
    internal const int QuietMinutes = 30;
    private static readonly string[] Defaults =
    {
        "主人，我在这儿。", "要不要歇半分钟？", "小云今天又在摸鱼。",
        "我给你守着窗口呢。", "被发现了，我刚在发呆。", "主人，今天也见面了。"
    };

    private readonly Random random = new Random();
    private readonly Queue<string> cycle = new Queue<string>();
    private readonly string file;
    private string[] lines = Defaults;
    private string last;
    internal bool Automatic { get; private set; }
    internal bool SoundEnabled { get; private set; }
    internal DateTimeOffset QuietUntil { get; private set; }
    internal ActivitySource Source { get; private set; }
    internal string EditorText { get { return string.Join(Environment.NewLine, lines); } }

    internal sealed class Preferences
    {
        public string[] Lines { get; set; }
        public bool Automatic { get; set; }
        public bool? Sound { get; set; }
        public long? QuietUntilUtcTicks { get; set; }
        public string ActivitySource { get; set; }
    }

    internal DragonGreetings(string file)
    {
        this.file = file;
        Automatic = true;
        SoundEnabled = true;
        try
        {
            var preferences = new JavaScriptSerializer().Deserialize<Preferences>(File.ReadAllText(file));
            if (preferences != null)
            {
                Automatic = preferences.Automatic;
                SoundEnabled = preferences.Sound ?? true;
                ActivitySource source;
                if (Enum.TryParse(preferences.ActivitySource, out source) && Enum.IsDefined(typeof(ActivitySource), source))
                    Source = source;
                long ticks = preferences.QuietUntilUtcTicks.GetValueOrDefault();
                DateTimeOffset now = DateTimeOffset.UtcNow;
                if (ticks > now.UtcDateTime.Ticks && ticks <= now.AddMinutes(QuietMinutes).UtcDateTime.Ticks)
                    QuietUntil = new DateTimeOffset(ticks, TimeSpan.Zero);
                lines = Normalize(preferences.Lines);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (ArgumentException) { }
        catch (InvalidOperationException) { }
    }

    internal void Save(string editorText, bool automatic, bool sound)
    {
        string[] requested = Normalize(editorText.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
        bool sameLines = lines.SequenceEqual(requested);
        if (Automatic == automatic && SoundEnabled == sound && sameLines)
            return;
        if (!sameLines)
            cycle.Clear();
        lines = requested;
        Automatic = automatic;
        SoundEnabled = sound;
        SavePreferences();
    }

    internal void SetQuietUntil(DateTimeOffset until)
    {
        if (QuietUntil == until)
            return;
        QuietUntil = until;
        SavePreferences();
    }

    internal void SetSource(ActivitySource source)
    {
        if (Source == source)
            return;
        Source = source;
        SavePreferences();
    }

    private void SavePreferences()
    {
        string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            var preferences = new Preferences
            {
                Lines = lines, Automatic = Automatic, Sound = SoundEnabled, ActivitySource = Source.ToString(),
                QuietUntilUtcTicks = QuietUntil == default(DateTimeOffset) ? (long?)null : QuietUntil.UtcDateTime.Ticks
            };
            File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(preferences));
            if (File.Exists(file))
                File.Replace(temporary, file, null);
            else
                File.Move(temporary, file);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal string Next()
    {
        if (cycle.Count == 0)
        {
            string[] shuffled = (string[])lines.Clone();
            for (int i = shuffled.Length - 1; i > 0; i--)
            {
                int other = random.Next(i + 1);
                string item = shuffled[i];
                shuffled[i] = shuffled[other];
                shuffled[other] = item;
            }
            if (shuffled.Length > 1 && shuffled[0] == last)
            {
                string item = shuffled[0];
                shuffled[0] = shuffled[1];
                shuffled[1] = item;
            }
            foreach (string item in shuffled)
                cycle.Enqueue(item);
        }

        last = cycle.Dequeue();
        return last;
    }

    internal TimeSpan GreetingDelay(bool first)
    {
        return TimeSpan.FromSeconds(first ? random.Next(27, 46) : random.Next(65, 111));
    }

    private static string[] Normalize(IEnumerable<string> input)
    {
        if (input == null)
            return Defaults;
        var result = input.Where(line => !string.IsNullOrWhiteSpace(line))
            .Select(line => line.Trim()).Distinct(StringComparer.Ordinal).Take(24).ToArray();
        return result.Length == 0 ? Defaults : result;
    }
}
