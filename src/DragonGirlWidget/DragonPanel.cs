using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal sealed class DragonPanel : Border
{
    private static readonly ResourceDictionary Theme = LoadTheme();
    private static readonly Brush Ink = (Brush)Theme["Ink"];
    private static readonly Brush Muted = (Brush)Theme["Muted"];
    private static readonly Brush Violet = (Brush)Theme["Accent"];
    private static readonly Brush Card = (Brush)Theme["Soft"];
    private static readonly Brush Line = (Brush)Theme["Outline"];
    private static readonly Brush Paper = (Brush)Theme["Field"];
    private static readonly Brush Selected = (Brush)Theme["Selected"];
    private static readonly Brush Track = (Brush)Theme["Track"];
    private readonly Button settingsTab;
    private readonly Button usageTab;
    private readonly Button refresh;
    private readonly Button dailyButton;
    private readonly TextBlock ledgerHeading;
    private readonly TextBlock refreshStatus;
    private readonly ScrollViewer scroll;
    private readonly UIElement preferences;
    private readonly StackPanel usage;
    private readonly StackPanel ledgerRows;
    private readonly Border footer;
    private readonly CodexUsage reader = new CodexUsage();
    private readonly List<Action<DateTimeOffset>> countdowns = new List<Action<DateTimeOffset>>();
    private readonly DispatcherTimer countdownTimer;
    private UsageLedger currentLedger;
    private DateTime selectedDate;
    private bool ledgerActive;
    private bool dailyActive;
    private bool loading;

    internal DragonPanel(UIElement preferences, BitmapSource avatar = null, UIElement actions = null)
    {
        this.preferences = preferences;
        Width = 396;
        StyleFrame(this);

        var elements = new Grid();
        elements.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        elements.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        elements.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        elements.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Add(elements, Header("小笨龙挂件", avatar), 0, 0);

        var tabs = new Grid();
        tabs.ColumnDefinitions.Add(new ColumnDefinition());
        tabs.ColumnDefinitions.Add(new ColumnDefinition());
        var rail = new Border
        {
            Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(3),
            Child = tabs, Margin = new Thickness(0, 0, 0, 11)
        };
        settingsTab = Button("挂件设置", delegate { Select(false); });
        usageTab = Button("Codex 账本", delegate { Select(true); });
        Add(tabs, settingsTab, 0, 0);
        Add(tabs, usageTab, 0, 1);
        Add(elements, rail, 1, 0);

        usage = new StackPanel();
        refresh = Button("刷新", delegate { Refresh(); });
        dailyButton = Button("每日小结", delegate { ShowDaily(dailyActive ? (DateTime?)null : selectedDate); });
        dailyButton.IsEnabled = false;
        refreshStatus = Feedback();
        var caption = new DockPanel { Margin = new Thickness(2, 0, 1, 9) };
        DockPanel.SetDock(refresh, Dock.Right);
        DockPanel.SetDock(dailyButton, Dock.Right);
        refresh.VerticalAlignment = VerticalAlignment.Center;
        dailyButton.VerticalAlignment = VerticalAlignment.Center;
        caption.Children.Add(refresh);
        caption.Children.Add(dailyButton);
        var heading = new StackPanel();
        ledgerHeading = Text("额度快照", 16, Ink, true);
        heading.Children.Add(ledgerHeading);
        heading.Children.Add(refreshStatus);
        caption.Children.Add(heading);
        usage.Children.Add(caption);
        ledgerRows = new StackPanel();
        usage.Children.Add(ledgerRows);
        scroll = VerticalScroll();
        Add(elements, scroll, 2, 0);
        footer = new Border
        {
            Child = actions, BorderBrush = Line, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0), Margin = new Thickness(0, 8, 0, 0)
        };
        Add(elements, footer, 3, 0);
        Child = elements;
        countdownTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        countdownTimer.Tick += delegate { UpdateCountdowns(); };
        IsVisibleChanged += delegate { UpdateCountdownTimer(); };
        Select(false);
    }

    private static ResourceDictionary LoadTheme()
    {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("DragonMenuTheme.xaml"))
        {
            if (stream == null)
                throw new InvalidOperationException("找不到挂件菜单样式。");
            return (ResourceDictionary)XamlReader.Load(stream);
        }
    }

    internal static void StyleFrame(Border frame)
    {
        frame.Padding = new Thickness(14);
        frame.UseLayoutRounding = true;
        frame.Background = (Brush)Theme["Panel"];
        frame.BorderBrush = Line;
        frame.BorderThickness = new Thickness(1);
        frame.CornerRadius = new CornerRadius(22);
        TextElement.SetFontFamily(frame, new FontFamily("Microsoft YaHei UI, Segoe UI"));
    }

    internal static ScrollViewer VerticalScroll()
    {
        return new ScrollViewer
        {
            Style = (Style)Theme["Scroll"], VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, CanContentScroll = false
        };
    }

    internal static Border Header(string label, BitmapSource avatar, Button close = null)
    {
        var row = new DockPanel();
        if (close != null)
        {
            DockPanel.SetDock(close, Dock.Right);
            row.Children.Add(close);
        }
        if (avatar != null)
        {
            const int size = 42;
            var picture = new Image
            {
                Source = avatar, Width = size, Height = size, Stretch = Stretch.UniformToFill,
                Clip = new RectangleGeometry(new Rect(0, 0, size, size), 10, 10)
            };
            RenderOptions.SetBitmapScalingMode(picture, BitmapScalingMode.HighQuality);
            var badge = new Border
            {
                Background = Selected, CornerRadius = new CornerRadius(10), Child = picture,
                Margin = new Thickness(0, 0, 10, 0)
            };
            DockPanel.SetDock(badge, Dock.Left);
            row.Children.Add(badge);
        }
        var title = Text(label, 21, Ink, true);
        title.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(title);
        return new Border
        {
            Background = (Brush)Theme["Header"], CornerRadius = new CornerRadius(14),
            Padding = new Thickness(11, 8, 11, 8), Margin = new Thickness(0, 0, 0, 10),
            MinHeight = 55, Child = row
        };
    }

    internal void Reopen()
    {
        if (ledgerActive)
            Refresh();
    }

    private void Select(bool showUsage)
    {
        ledgerActive = showUsage;
        SetChoice(settingsTab, !showUsage);
        SetChoice(usageTab, showUsage);
        scroll.Content = showUsage ? (UIElement)usage : preferences;
        footer.Visibility = !showUsage && footer.Child != null ? Visibility.Visible : Visibility.Collapsed;
        scroll.ScrollToTop();
        UpdateCountdownTimer();
        if (showUsage)
            Refresh();
    }

    private async void Refresh()
    {
        if (loading)
            return;
        loading = true;
        refresh.IsEnabled = false;
        refreshStatus.Text = "正在读取本机用量…";
        try
        {
            UsageLedger data = await Task.Run((Func<UsageLedger>)reader.Read);
            currentLedger = data;
            dailyButton.IsEnabled = true;
            RenderLedger();
            refreshStatus.Text = "已刷新 " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }
        catch (IOException) { refreshStatus.Text = "刷新失败，请重试"; }
        catch (UnauthorizedAccessException) { refreshStatus.Text = "无法读取本机用量"; }
        finally
        {
            loading = false;
            refresh.IsEnabled = true;
        }
    }

    private void ShowDaily(DateTime? date)
    {
        dailyActive = date.HasValue;
        if (date.HasValue)
            selectedDate = date.Value;
        RenderLedger();
        scroll.ScrollToTop();
    }

    private void RenderLedger()
    {
        if (currentLedger == null)
            return;
        UsageLedger data = currentLedger;
        ledgerHeading.Text = dailyActive ? "每日小结" : "额度快照";
        dailyButton.Content = dailyActive ? "返回账本" : "每日小结";
        countdowns.Clear();
        ledgerRows.Children.Clear();
        if (dailyActive)
            RenderDailySummary(data);
        else
            RenderOverview(data);
        UpdateCountdownTimer();
    }

    private void RenderOverview(UsageLedger data)
    {
        AddAllowances(data);
        var stats = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        stats.ColumnDefinitions.Add(new ColumnDefinition());
        stats.ColumnDefinitions.Add(new ColumnDefinition());
        var today = data.Days[0];
        var todayCard = Metric("今日 Token", today.Responses == 0 ? "—" : Compact(today.Tokens));
        todayCard.Margin = new Thickness(0, 0, 4, 8);
        var weekCard = Metric("近 7 天 Token", data.Days.Any(day => day.Responses > 0)
            ? Compact(data.Days.Sum(day => day.Tokens)) : "—");
        weekCard.Margin = new Thickness(4, 0, 0, 8);
        Add(stats, todayCard, 0, 0);
        Add(stats, weekCard, 0, 1);
        ledgerRows.Children.Add(stats);

        var table = new StackPanel();
        string window = data.Windows.Count == 0 ? "额度变化" : AllowanceWindow.Label(data.Windows[0].Minutes) + "变化";
        table.Children.Add(UsageRow("日期", "Token", window, true));
        foreach (UsageDay day in data.Days)
        {
            string localDate = day.Date.ToString("MM/dd", CultureInfo.InvariantCulture);
            string delta = day.AllowanceIncrease.HasValue ? "+" + Percent(day.AllowanceIncrease.Value) + " 个百分点" : "—";
            table.Children.Add(new Border
            {
                BorderThickness = new Thickness(0, 1, 0, 0), BorderBrush = Line,
                Child = UsageRow(day.Date == today.Date ? "今天" : localDate,
                    day.Responses == 0 ? "—" : Compact(day.Tokens), delta, false,
                    delegate { ShowDaily(day.Date); })
            });
        }
        ledgerRows.Children.Add(Tile(table));
        var note = Text("Token 来自本机 Codex 记录，含缓存输入。额度变化按当天同一周期内的快照计算。", 11, Muted);
        note.TextWrapping = TextWrapping.Wrap;
        note.Margin = new Thickness(3, 0, 3, 4);
        ledgerRows.Children.Add(note);
        if (data.Partial)
        {
            var partial = Text("部分本机记录暂时无法读取。", 11, Muted);
            partial.Margin = note.Margin;
            ledgerRows.Children.Add(partial);
        }
    }

    private void RenderDailySummary(UsageLedger data)
    {
        UsageDay selected = data.Days.FirstOrDefault(day => day.Date == selectedDate) ?? data.Days[0];
        var summary = new StackPanel();
        var picker = new ComboBox
        {
            Style = (Style)Theme["DatePicker"], MinWidth = 133, Margin = new Thickness(8, 0, 0, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(picker, "选择小结日期");
        foreach (UsageDay day in data.Days)
        {
            string date = day.Date.ToString("MM/dd", CultureInfo.InvariantCulture);
            picker.Items.Add(new ComboBoxItem { Content = day == data.Days[0] ? "今天 · " + date : date, Tag = day });
        }
        picker.SelectedIndex = data.Days.IndexOf(selected);
        selectedDate = selected.Date;
        picker.SelectionChanged += delegate
        {
            var item = picker.SelectedItem as ComboBoxItem;
            if (item == null)
                return;
            var day = (UsageDay)item.Tag;
            selectedDate = day.Date;
            RenderDay(summary, day);
        };
        var controls = new DockPanel { Margin = new Thickness(3, 3, 3, 9) };
        DockPanel.SetDock(picker, Dock.Right);
        controls.Children.Add(picker);
        var caption = Text("查看日期", 13, Muted);
        caption.VerticalAlignment = VerticalAlignment.Center;
        controls.Children.Add(caption);
        ledgerRows.Children.Add(controls);
        ledgerRows.Children.Add(summary);
        RenderDay(summary, selected);

        var resetHeading = Text("当前额度重置", 14, Ink, true);
        resetHeading.Margin = new Thickness(3, 5, 0, 6);
        ledgerRows.Children.Add(resetHeading);
        AddAllowances(data);
        var note = Text(data.Partial ? "按本机可读取的 Token 记录统计，含缓存输入。" :
            "按本机时间统计，Token 含缓存输入。", 11, Muted);
        note.Margin = new Thickness(3, 1, 3, 4);
        note.TextWrapping = TextWrapping.Wrap;
        ledgerRows.Children.Add(note);
    }

    private static void RenderDay(StackPanel summary, UsageDay day)
    {
        summary.Children.Clear();
        if (day.Responses == 0)
        {
            summary.Children.Add(Tile(Text("这天还没有本机用量记录。", 13, Muted)));
            return;
        }

        var usage = new StackPanel();
        usage.Children.Add(Text("当日用量", 11, Muted));
        var total = Text(day.Tokens.ToString("N0", CultureInfo.InvariantCulture) + " Token", 21, Ink, true);
        total.Margin = new Thickness(0, 2, 0, 8);
        usage.Children.Add(total);
        long peak = day.HourlyTokens.Max();
        int peakHour = Array.IndexOf(day.HourlyTokens, peak);
        var busiest = Text("最忙时段  " + HourRange(peakHour), 13, Violet, true);
        busiest.ToolTip = peak.ToString("N0", CultureInfo.InvariantCulture) + " Token";
        usage.Children.Add(busiest);
        usage.Children.Add(HourBars(day.HourlyTokens, peak, peakHour));
        summary.Children.Add(Tile(usage, true));

        var chats = new StackPanel();
        var title = Text("聊天用量排行（Token）", 13, Ink, true);
        title.Margin = new Thickness(0, 0, 0, 5);
        chats.Children.Add(title);
        foreach (UsageChat chat in day.Chats.Values.OrderByDescending(chat => chat.Tokens)
            .ThenBy(chat => chat.Title, StringComparer.CurrentCulture).Take(5))
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 2) };
            var amount = Text(Compact(chat.Tokens), 12, Violet, true);
            amount.ToolTip = chat.Tokens.ToString("N0", CultureInfo.InvariantCulture) + " Token";
            amount.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(amount, Dock.Right);
            row.Children.Add(amount);
            var name = Text(chat.Title, 12, Ink);
            name.ToolTip = chat.Title;
            row.Children.Add(name);
            chats.Children.Add(row);
        }
        summary.Children.Add(Tile(chats));
    }

    private static StackPanel HourBars(long[] hourly, long peak, int peakHour)
    {
        var panel = new StackPanel();
        var bars = new UniformGrid { Rows = 1, Columns = 24, Height = 34, Margin = new Thickness(0, 6, 0, 0) };
        for (int hour = 0; hour < hourly.Length; hour++)
        {
            double height = hourly[hour] == 0 ? 2 : Math.Max(3, 34 * ((double)hourly[hour] / peak));
            bars.Children.Add(new Border
            {
                Height = height, Margin = new Thickness(1, 0, 1, 0), CornerRadius = new CornerRadius(2),
                VerticalAlignment = VerticalAlignment.Bottom, Background = hour == peakHour ? Violet : Track,
                ToolTip = HourRange(hour) + " · " + hourly[hour].ToString("N0", CultureInfo.InvariantCulture) + " Token"
            });
        }
        panel.Children.Add(bars);
        var marks = new Grid { Margin = new Thickness(0, 3, 0, 0) };
        for (int section = 0; section < 4; section++)
        {
            marks.ColumnDefinitions.Add(new ColumnDefinition());
            var mark = Text((section * 6).ToString(CultureInfo.InvariantCulture) + "时", 10, Muted);
            mark.HorizontalAlignment = HorizontalAlignment.Left;
            Add(marks, mark, 0, section);
        }
        var end = Text("24时", 10, Muted);
        end.HorizontalAlignment = HorizontalAlignment.Right;
        Add(marks, end, 0, 3);
        panel.Children.Add(marks);
        return panel;
    }

    private static string HourRange(int hour)
    {
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:00–{1:00}:00", hour, hour + 1);
    }

    private void AddAllowances(UsageLedger data)
    {
        if (data.Windows.Count == 0)
        {
            ledgerRows.Children.Add(Tile(Text("目前还没有读到额度快照。", 13, Muted)));
            return;
        }
        IEnumerable<AllowanceWindow> windows = data.Windows;
        if (dailyActive)
            windows = windows.OrderBy(window => window.ResetTime ?? DateTimeOffset.MaxValue);
        foreach (AllowanceWindow allowance in windows)
            ledgerRows.Children.Add(AllowanceCard(allowance, data.SnapshotTime));
    }

    private Border AllowanceCard(AllowanceWindow window, DateTimeOffset at)
    {
        var resetTime = window.ResetTime;
        var stack = new StackPanel();
        var top = new DockPanel();
        string balance = "已用 " + Percent(window.Used) + "%  ·  剩余 " +
            Percent(Math.Max(0, 100 - window.Used)) + "%";
        var amount = Text(balance, 13, Violet, true);
        DockPanel.SetDock(amount, Dock.Right);
        top.Children.Add(amount);
        top.Children.Add(Text(AllowanceWindow.Label(window.Minutes), 14, Ink, true));
        stack.Children.Add(top);
        var bar = new ProgressBar
        {
            Style = (Style)Theme["QuotaBar"], Minimum = 0, Maximum = 100, Value = Math.Min(100, window.Used), Height = 7,
            Margin = new Thickness(0, 8, 0, 7), BorderThickness = new Thickness(0),
            Foreground = Violet, Background = Track
        };
        stack.Children.Add(bar);
        stack.Children.Add(Text("记录 " + at.ToLocalTime().ToString("MM/dd HH:mm", CultureInfo.InvariantCulture), 11, Muted));
        if (resetTime.HasValue)
        {
            var countdown = Text(string.Empty, 12, Violet, true);
            countdown.ToolTip = "记录的重置时间 " + resetTime.Value.ToString("MM/dd HH:mm", CultureInfo.InvariantCulture);
            countdown.Margin = new Thickness(0, 4, 0, 0);
            stack.Children.Add(countdown);
            Action<DateTimeOffset> update = now =>
            {
                TimeSpan remaining = resetTime.Value - now;
                bool expired = remaining <= TimeSpan.Zero;
                amount.Text = expired ? "等待新快照" : balance;
                bar.Visibility = expired ? Visibility.Collapsed : Visibility.Visible;
                countdown.Text = expired ? "记录的重置时间已到" : "距重置 " + FormatCountdown(remaining);
            };
            countdowns.Add(update);
            update(DateTimeOffset.Now);
        }
        return Tile(stack);
    }

    private void UpdateCountdownTimer()
    {
        if (!ledgerActive || !IsVisible || countdowns.Count == 0)
        {
            countdownTimer.Stop();
            return;
        }
        UpdateCountdowns();
        countdownTimer.Start();
    }

    private void UpdateCountdowns()
    {
        DateTimeOffset now = DateTimeOffset.Now;
        foreach (var update in countdowns)
            update(now);
    }

    private static string FormatCountdown(TimeSpan remaining)
    {
        long seconds = (long)Math.Ceiling(remaining.TotalSeconds);
        string time = string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}",
            seconds / 3600 % 24, seconds / 60 % 60, seconds % 60);
        return seconds >= 86400 ? (seconds / 86400).ToString(CultureInfo.InvariantCulture) + " 天 " + time : time;
    }

    private static Grid UsageRow(string date, string tokens, string allowance, bool header, RoutedEventHandler openDay = null)
    {
        var grid = new Grid { Margin = new Thickness(0, 5, 0, 5) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.8, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        double size = header ? 11 : 12;
        if (openDay == null)
            Add(grid, Text(date, size, header ? Muted : Ink, header), 0, 0);
        else
        {
            var button = Button(date, openDay);
            button.Foreground = Violet;
            button.FontSize = size;
            button.Margin = new Thickness(0);
            button.Padding = new Thickness(5, 2, 5, 2);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.ToolTip = "查看这一天的小结";
            Add(grid, button, 0, 0);
        }
        var usage = Text(tokens, size, header ? Muted : Ink, header);
        usage.VerticalAlignment = VerticalAlignment.Center;
        Add(grid, usage, 0, 1);
        var right = Text(allowance, size, header ? Muted : Violet, header);
        right.TextAlignment = TextAlignment.Right;
        right.VerticalAlignment = VerticalAlignment.Center;
        Add(grid, right, 0, 2);
        return grid;
    }

    private static Border Metric(string label, string value)
    {
        var inner = new StackPanel();
        inner.Children.Add(Text(label, 11, Muted));
        var number = Text(value, 23, Ink, true);
        number.Margin = new Thickness(0, 2, 0, 0);
        inner.Children.Add(number);
        return Tile(inner);
    }

    internal static Border Section(string title, UIElement contents)
    {
        var stack = new StackPanel();
        var heading = Text(title, 14, Ink, true);
        heading.Margin = new Thickness(0, 0, 0, 7);
        stack.Children.Add(heading);
        stack.Children.Add(contents);
        return Tile(stack);
    }

    internal static void StyleSlider(Slider slider)
    {
        slider.Style = (Style)Theme["Slider"];
    }

    internal static void StyleEditor(TextBox editor)
    {
        editor.Style = (Style)Theme["Editor"];
    }

    internal static CheckBox Switch(string label, bool enabled)
    {
        return new CheckBox { Content = label, IsChecked = enabled, Style = (Style)Theme["Switch"] };
    }

    internal static Border Tile(UIElement body, bool emphasis = false)
    {
        return new Border
        {
            Child = body, Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8),
            Background = emphasis ? Card : Paper, BorderBrush = Line,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(13)
        };
    }

    internal static Button Button(string label, RoutedEventHandler click, bool primary = false)
    {
        var button = new Button { Content = label, Style = (Style)Theme["Button"] };
        if (primary)
        {
            button.Background = Violet;
            button.BorderBrush = Violet;
            button.Foreground = Brushes.White;
            button.FontWeight = FontWeights.SemiBold;
        }
        button.Click += click;
        return button;
    }

    internal static Border ChoiceRail(UIElement body)
    {
        return new Border
        {
            Child = body, Padding = new Thickness(2), CornerRadius = new CornerRadius(11),
            Background = Card, BorderBrush = Line, BorderThickness = new Thickness(1)
        };
    }

    internal static TextBlock Feedback()
    {
        return Text(string.Empty, 11, Violet);
    }

    internal static void SetChoice(Button button, bool selected)
    {
        button.Background = selected ? Selected : Brushes.Transparent;
        button.BorderBrush = selected ? Track : Brushes.Transparent;
        button.Foreground = selected ? Violet : Ink;
        button.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    internal static TextBlock FieldLabel(string text)
    {
        return Text(text, 12, Ink, true);
    }

    internal static TextBlock Caption(string text)
    {
        return Text(text, 12, Muted);
    }

    internal static TextBlock Subtitle(string text)
    {
        return Text(text, 14, Ink, true);
    }

    internal static void StyleProgress(ProgressBar bar)
    {
        bar.Style = (Style)Theme["QuotaBar"];
        bar.Foreground = Violet;
        bar.Background = Track;
    }

    private static TextBlock Text(string text, double size, Brush color, bool emphasis = false)
    {
        return new TextBlock
        {
            Text = text, FontSize = size, Foreground = color, FontWeight = emphasis ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
    }

    private static void Add(Grid grid, UIElement item, int row, int column)
    {
        Grid.SetRow(item, row);
        Grid.SetColumn(item, column);
        grid.Children.Add(item);
    }

    private static string Percent(double number) { return number.ToString("0.#", CultureInfo.InvariantCulture); }

    private static string Compact(long tokens)
    {
        if (tokens >= 100000000)
            return (tokens / 100000000.0).ToString("0.##", CultureInfo.InvariantCulture) + " 亿";
        if (tokens >= 10000)
            return (tokens / 10000.0).ToString("0.#", CultureInfo.InvariantCulture) + " 万";
        return tokens.ToString("N0", CultureInfo.InvariantCulture);
    }
}
