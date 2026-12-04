using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

[assembly: AssemblyVersion("2.4.0.0")]
[assembly: AssemblyFileVersion("2.4.0.0")]
[assembly: AssemblyInformationalVersion("2.4.0")]
[assembly: AssemblyProduct("Little Dragon Tools")]

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            Native.TryEnablePerMonitorDpi();
            var poses = LoadPortraits();
            if (Array.IndexOf(args, "--verify") >= 0)
                return VerifyPortraits(poses) ? 0 : 2;

            bool ownsMutex;
            using (var mutex = new Mutex(true, @"Local\LittleDragonToolsWidget", out ownsMutex))
            {
                if (!ownsMutex)
                    return 0;

                NotebookLibrary.CreateDefaultFolders();
                var application = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
                var widget = new DragonWidget(poses, Array.IndexOf(args, "--desktop") >= 0);
                return application.Run(widget);
            }
        }
        catch (Exception exception)
        {
            if (Array.IndexOf(args, "--verify") < 0)
                MessageBox.Show(exception.Message, "小笨龙挂件", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }

    internal static IReadOnlyDictionary<DragonMood, BitmapSource> LoadPortraits()
    {
        return new Dictionary<DragonMood, BitmapSource>
        {
            { DragonMood.Idle, LoadArt("DragonGirl.png") },
            { DragonMood.Working, LoadArt("DragonGirlBusy.png") },
            { DragonMood.Waiting, LoadArt("DragonGirlWaiting.png") },
            { DragonMood.Done, LoadArt("DragonGirlDone.png") }
        };
    }

    private static bool VerifyPortraits(IReadOnlyDictionary<DragonMood, BitmapSource> poses)
    {
        BitmapSource idle = poses[DragonMood.Idle];
        if (idle.PixelWidth <= 100 || idle.PixelHeight <= 100)
            return false;
        foreach (BitmapSource pose in poses.Values)
        {
            if (pose.PixelWidth != idle.PixelWidth || pose.PixelHeight != idle.PixelHeight)
                return false;
            var rgba = new FormatConvertedBitmap(pose, PixelFormats.Bgra32, null, 0);
            byte[] pixel = new byte[4];
            rgba.CopyPixels(new Int32Rect(0, 0, 1, 1), pixel, 4, 0);
            if (pixel[3] != 0)
                return false;
        }
        return true;
    }

    private static BitmapSource LoadArt(string name)
    {
        using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name))
        {
            if (stream == null)
                throw new InvalidOperationException("找不到龙娘图像。");

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
    }
}

internal sealed class DragonWidget : Window
{
    private const int DefaultSize = 224;
    private const int MinimumScale = 50;
    private const int MaximumScale = 200;
    private const int PortraitMargin = 4;
    private const int OverlayButtonSize = 26;
    private const int OverlayButtonInset = 2;
    private const int NotesButtonSpace = OverlayButtonSize + 4;
    private const double HeadSideX = 0.065;
    private const double HeadSideY = 0.34;
    private static readonly string SettingsFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LittleDragonTools", "Widget");
    private static readonly string ScalePath = Path.Combine(SettingsFolder, "scale.txt");

    private readonly DispatcherTimer placementTimer;
    private readonly DispatcherTimer activityTimer;
    private readonly DispatcherTimer desktopTimer;
    private readonly DispatcherTimer speechTimer;
    private readonly Window settingsWindow;
    private readonly DragonPanel settingsPanel;
    private readonly TextBlock scaleLabel;
    private readonly Button followButton;
    private readonly Button desktopButton;
    private readonly Button automaticSourceButton;
    private readonly Button codexSourceButton;
    private readonly Button workSourceButton;
    private readonly TextBlock sourceStatus;
    private readonly Button menuButton;
    private readonly Button notesButton;
    private readonly StudyNotesPopup studyNotes;
    private readonly TextBox greetingEditor;
    private readonly CheckBox automaticOption;
    private readonly CheckBox soundOption;
    private readonly Button quietButton;
    private readonly TextBlock quietStatus;
    private readonly Grid portraitPanel;
    private readonly Image portrait;
    private readonly ScaleTransform portraitSpring = new ScaleTransform();
    private readonly DragonExpression expression;
    private readonly DragonThoughtBubble bubble = new DragonThoughtBubble();
    private readonly DragonGreetings greetings = new DragonGreetings(Path.Combine(SettingsFolder, "greetings.json"));
    private readonly DragonClick clickSound = new DragonClick();
    private readonly CodexActivity activity = new CodexActivity();
    private readonly WorkDesktopActivity desktopActivity = new WorkDesktopActivity();
    private readonly Dictionary<IntPtr, WindowActivity> windowActivities = new Dictionary<IntPtr, WindowActivity>();
    private WindowActivity windowActivity = new WindowActivity(0);
    private readonly double aspectRatio;
    private ActivitySource activeSource;
    private ActivityFeed ActiveFeed { get { return windowActivity.FeedFor(activeSource); } }
    private ActivitySnapshot LatestActivity
    {
        get
        {
            if (activeSource == ActivitySource.Codex && windowActivity.CodexWaiting != null)
                return windowActivity.CodexWaiting;
            var feed = ActiveFeed;
            return feed == null ? null : feed.Latest;
        }
    }
    private ActivitySnapshot CompletionNotice
    {
        get
        {
            if (activeSource == ActivitySource.Codex && windowActivity.CodexWaiting != null)
                return null;
            var feed = ActiveFeed;
            return feed == null ? null : feed.Completion;
        }
    }
    private DateTimeOffset speechUntil;
    private DateTimeOffset nextGreeting;
    private bool pinnedTask;
    private bool taskBubble;
    private bool completionBubble;
    private IntPtr handle;
    private IntPtr observedForeground;
    private IntPtr codexWindow;
    private uint codexProcessId;
    private DateTimeOffset nextWindowLookup;
    private bool desktopMode;
    private bool pressed;
    private bool dragging;
    private bool hasCustomPosition;
    private bool loadingActivity;
    private bool loadingDesktop;
    private int activityViewRevision;
    private Native.CursorPoint pressedAt;
    private Native.Rect originalBounds;
    private Native.Rect anchorArea;
    private int rightOffset;
    private int bottomOffset;
    private int scalePercent;
    private int savedScale;

    private sealed class WindowActivity
    {
        private readonly Dictionary<string, ActivityFeed> codexSessions = new Dictionary<string, ActivityFeed>();
        private readonly ActivityFeed unboundCodex = new ActivityFeed();
        internal readonly ActivityFeed WorkFeed = new ActivityFeed();
        internal readonly WorkTaskTracker Work = new WorkTaskTracker();
        internal readonly uint ProcessId;
        internal WorkDesktopActivity.Sample LastSample;
        internal bool SourceAvailable;
        internal string CodexSession { get; private set; }
        internal ActivityFeed Codex { get; private set; }
        internal ActivitySnapshot CodexWaiting;
        internal DesktopPrompt CodexPrompt;
        internal string CodexTitle;

        internal WindowActivity(uint processId)
        {
            ProcessId = processId;
            Codex = unboundCodex;
        }

        internal bool SelectCodexSession(string id)
        {
            if (CodexSession == id)
                return false;
            CodexSession = id;
            CodexWaiting = null;
            ActivityFeed feed;
            if (id == null)
                feed = unboundCodex;
            else if (!codexSessions.TryGetValue(id, out feed))
            {
                feed = new ActivityFeed();
                codexSessions.Add(id, feed);
            }
            Codex = feed;
            return true;
        }

        internal ActivityFeed FeedFor(ActivitySource source)
        {
            if (source == ActivitySource.Work)
                return WorkFeed;
            return source == ActivitySource.Codex ? Codex : null;
        }
    }

    internal DragonWidget(IReadOnlyDictionary<DragonMood, BitmapSource> poses, bool startOnDesktop)
    {
        BitmapSource art = poses[DragonMood.Idle];
        desktopMode = startOnDesktop;
        aspectRatio = (double)art.PixelHeight / art.PixelWidth;
        Title = "小笨龙挂件";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.Manual;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Opacity = 0;

        var ink = new SolidColorBrush(Color.FromRgb(62, 40, 96));

        portrait = new Image
        {
            Stretch = Stretch.Uniform, Cursor = Cursors.Hand
        };
        AutomationProperties.SetName(portrait, "小笨龙人物");
        RenderOptions.SetBitmapScalingMode(portrait, BitmapScalingMode.HighQuality);
        var transition = new ScaleTransform();
        expression = new DragonExpression(portrait, transition, poses);
        var pose = new Grid
        {
            RenderTransformOrigin = new Point(0.5, 1), RenderTransform = transition
        };
        pose.Children.Add(portrait);
        pose.Children.Add(new Viewbox { Child = expression, IsHitTestVisible = false });
        var surface = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(PortraitMargin, 0, PortraitMargin, 0),
            RenderTransformOrigin = new Point(0.5, 0.66), RenderTransform = portraitSpring
        };
        surface.Children.Add(pose);
        menuButton = CreateOverlayButton(ink, "挂件设置", new TextBlock
        {
            Text = "☰", Foreground = Brushes.White, FontSize = 14
        });
        menuButton.Margin = new Thickness(0, OverlayButtonInset, OverlayButtonInset, 0);
        menuButton.Click += delegate { OpenSettings(); };
        notesButton = CreateOverlayButton(ink, "笔记", new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M 4,1.5 H 11.5 A 1.5,1.5 0 0 1 13,3 V 12 A 1.5,1.5 0 0 1 11.5,13.5 H 4 A 1.5,1.5 0 0 1 2.5,12 V 3 A 1.5,1.5 0 0 1 4,1.5 M 5,1.5 V 13.5 M 7.5,5 H 10.5 M 7.5,8 H 10.5"),
            Stroke = Brushes.White, StrokeThickness = 1.15, StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        });
        studyNotes = new StudyNotesPopup(notesButton, art, Path.Combine(SettingsFolder, "study-plan.json"));
        notesButton.Click += delegate { studyNotes.Toggle(); };
        portraitPanel = new Grid { HorizontalAlignment = HorizontalAlignment.Right };
        portraitPanel.Children.Add(surface);
        portraitPanel.Children.Add(menuButton);
        var layout = new Canvas { ClipToBounds = true };
        layout.Children.Add(portraitPanel);
        layout.Children.Add(bubble);
        layout.Children.Add(notesButton);
        Canvas.SetRight(notesButton, OverlayButtonInset);
        Content = layout;

        savedScale = ReadScale();
        scaleLabel = DragonPanel.FieldLabel(string.Empty);
        var slider = new Slider
        {
            Minimum = MinimumScale, Maximum = MaximumScale, Value = savedScale,
            TickFrequency = 1, IsSnapToTickEnabled = true, IsMoveToPointEnabled = true,
            SmallChange = 1, LargeChange = 10, Margin = new Thickness(0, 6, 0, 0)
        };
        DragonPanel.StyleSlider(slider);
        AutomationProperties.SetName(slider, "挂件大小");
        var scaleStatus = DragonPanel.Feedback();
        scaleStatus.VerticalAlignment = VerticalAlignment.Center;
        scaleStatus.HorizontalAlignment = HorizontalAlignment.Right;
        scaleStatus.Margin = new Thickness(6, 0, 5, 0);
        slider.ValueChanged += delegate
        {
            scaleStatus.Text = string.Empty;
            SetScale((int)Math.Round(slider.Value));
        };

        var panel = new StackPanel();
        var display = new StackPanel();
        var scaleHeader = new DockPanel();
        var resetScale = DragonPanel.Button("默认", delegate
        {
            slider.Value = 100;
            SaveScale();
            scaleStatus.Text = "已恢复 100%";
        });
        resetScale.ToolTip = "恢复默认大小";
        DockPanel.SetDock(resetScale, Dock.Right);
        scaleLabel.VerticalAlignment = VerticalAlignment.Center;
        var size = DragonPanel.ChoiceRail(scaleLabel);
        size.Padding = new Thickness(10, 4, 10, 4);
        size.VerticalAlignment = VerticalAlignment.Center;
        size.Margin = new Thickness(0, 0, 5, 0);
        DockPanel.SetDock(size, Dock.Right);
        var scaleTitle = DragonPanel.FieldLabel("挂件大小");
        scaleTitle.FontSize = 14;
        scaleTitle.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(scaleTitle, Dock.Left);
        scaleHeader.Children.Add(resetScale);
        scaleHeader.Children.Add(size);
        scaleHeader.Children.Add(scaleTitle);
        scaleHeader.Children.Add(scaleStatus);
        display.Children.Add(scaleHeader);
        display.Children.Add(slider);
        panel.Children.Add(DragonPanel.Tile(display));

        var interaction = new StackPanel();
        var switches = new UniformGrid { Columns = 2 };
        automaticOption = DragonPanel.Switch("自动冒泡", greetings.Automatic);
        automaticOption.Margin = new Thickness(0, 0, 13, 0);
        soundOption = DragonPanel.Switch("点击音效", greetings.SoundEnabled);
        var audio = new DockPanel();
        var previewStatus = DragonPanel.Feedback();
        previewStatus.HorizontalAlignment = HorizontalAlignment.Right;
        var previewSound = DragonPanel.Button("试听", async delegate(object sender, RoutedEventArgs args)
        {
            var button = (Button)sender;
            button.IsEnabled = false;
            previewStatus.Text = "正在试听…";
            try
            {
                previewStatus.Text = await clickSound.PreviewAsync() ? "试听已播放" : "试听失败，请重试";
            }
            finally { button.IsEnabled = true; }
        });
        previewSound.Margin = new Thickness(8, 1, 0, 1);
        DockPanel.SetDock(previewSound, Dock.Right);
        soundOption.VerticalAlignment = VerticalAlignment.Center;
        audio.Children.Add(previewSound);
        audio.Children.Add(soundOption);
        switches.Children.Add(automaticOption);
        switches.Children.Add(audio);
        interaction.Children.Add(switches);
        interaction.Children.Add(previewStatus);
        var quietRow = new DockPanel();
        quietButton = DragonPanel.Button("安静 30 分钟", delegate { ToggleQuiet(); });
        quietButton.ToolTip = "暂停主动问候，任务提醒照常";
        DockPanel.SetDock(quietButton, Dock.Left);
        quietRow.Children.Add(quietButton);
        quietStatus = DragonPanel.Feedback();
        quietStatus.VerticalAlignment = VerticalAlignment.Center;
        quietStatus.Margin = new Thickness(8, 0, 0, 0);
        quietRow.Children.Add(quietStatus);
        var quietCard = DragonPanel.ChoiceRail(quietRow);
        quietCard.Margin = new Thickness(0, 5, 0, 9);
        interaction.Children.Add(quietCard);
        var greetingLabel = DragonPanel.FieldLabel("问候语（每行一句）");
        greetingLabel.Margin = new Thickness(0, 0, 0, 5);
        interaction.Children.Add(greetingLabel);
        greetingEditor = new TextBox
        {
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Height = 82, MaxLength = 1700, Text = greetings.EditorText
        };
        DragonPanel.StyleEditor(greetingEditor);
        AutomationProperties.SetName(greetingEditor, "问候语");
        interaction.Children.Add(greetingEditor);
        panel.Children.Add(DragonPanel.Section("互动", interaction));
        followButton = DragonPanel.Button("跟随应用窗口", delegate { ChangeMode(false); });
        desktopButton = DragonPanel.Button("停靠屏幕右下角", delegate { ChangeMode(true); });
        var position = new UniformGrid { Columns = 2 };
        position.Children.Add(followButton);
        position.Children.Add(desktopButton);
        panel.Children.Add(DragonPanel.Section("停靠位置", DragonPanel.ChoiceRail(position)));
        automaticSourceButton = DragonPanel.Button("自动", delegate { ChangeSource(ActivitySource.Automatic); });
        codexSourceButton = DragonPanel.Button("Codex", delegate { ChangeSource(ActivitySource.Codex); });
        workSourceButton = DragonPanel.Button("Work", delegate { ChangeSource(ActivitySource.Work); });
        var sources = new UniformGrid { Columns = 3 };
        sources.Children.Add(automaticSourceButton);
        sources.Children.Add(workSourceButton);
        sources.Children.Add(codexSourceButton);
        var sourceMenu = new StackPanel();
        sourceMenu.Children.Add(DragonPanel.ChoiceRail(sources));
        sourceStatus = DragonPanel.Feedback();
        sourceStatus.Margin = new Thickness(4, 5, 0, 0);
        sourceMenu.Children.Add(sourceStatus);
        panel.Children.Add(DragonPanel.Section("气泡来源", sourceMenu));
        var actions = new DockPanel { LastChildFill = false };
        var done = DragonPanel.Button("完成", delegate { CloseSettings(); }, true);
        done.MinWidth = 106;
        DockPanel.SetDock(done, Dock.Right);
        actions.Children.Add(done);
        actions.Children.Add(DragonPanel.Button("退出挂件", delegate { Close(); }));

        settingsPanel = new DragonPanel(panel, art, actions);
        settingsWindow = new Window
        {
            Title = "小笨龙设置", WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.Manual, SizeToContent = SizeToContent.WidthAndHeight,
            ShowInTaskbar = false, Topmost = true, AllowsTransparency = true, Background = Brushes.Transparent,
            Content = settingsPanel
        };
        settingsWindow.Deactivated += delegate { CloseSettings(); };
        settingsWindow.SizeChanged += delegate { Dispatcher.BeginInvoke(new Action(PositionSettings), DispatcherPriority.Loaded); };
        settingsWindow.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
        {
            if (args.Key != Key.Escape)
                return;
            CloseSettings();
            args.Handled = true;
        };
        BindPointer(portrait);
        bubble.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs args)
        {
            if (!taskBubble || !bubble.IsOpen)
                return;
            PlayClickSound();
            BouncePortrait();
            if (completionBubble)
                DismissCompletion();
            else
                bubble.Pulse();
            args.Handled = true;
        };

        placementTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(120)
        };
        placementTimer.Tick += delegate { UpdatePlacement(); };
        activityTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        activityTimer.Tick += delegate { RefreshActivity(); };
        desktopTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(550)
        };
        desktopTimer.Tick += delegate { RefreshDesktopActivity(); };
        speechTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        speechTimer.Tick += delegate { UpdateSpeech(); };
        SourceInitialized += delegate
        {
            handle = new WindowInteropHelper(this).Handle;
            Native.ConfigureOverlay(handle);
        };
        Loaded += delegate
        {
            UpdateModeButtons();
            UpdateSourceButtons();
            UpdateActivitySource();
            UpdatePlacement();
            placementTimer.Start();
            activityTimer.Start();
            desktopTimer.Start();
            speechTimer.Start();
        };
        SizeChanged += delegate { Dispatcher.BeginInvoke(new Action(UpdatePlacement), DispatcherPriority.Loaded); };
        Closing += delegate { studyNotes.Close(); CloseSettings(); };
        Closed += delegate
        {
            placementTimer.Stop();
            activityTimer.Stop();
            desktopTimer.Stop();
            speechTimer.Stop();
            handle = IntPtr.Zero;
            SaveScale();
        };
        SetScale(savedScale);
    }

    private static Button CreateOverlayButton(Brush ink, string label, FrameworkElement icon)
    {
        var plate = new FrameworkElementFactory(typeof(Border));
        plate.SetValue(Border.BackgroundProperty, ink);
        plate.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        var symbol = new FrameworkElementFactory(typeof(ContentPresenter));
        symbol.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        symbol.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        plate.AppendChild(symbol);
        var button = new Button
        {
            Width = OverlayButtonSize, Height = OverlayButtonSize,
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
            Cursor = Cursors.Hand, ToolTip = label, Content = icon,
            Template = new ControlTemplate(typeof(Button)) { VisualTree = plate }
        };
        AutomationProperties.SetName(button, label);
        return button;
    }

    private void BindPointer(UIElement element)
    {
        element.MouseLeftButtonDown += OnPointerDown;
        element.MouseMove += OnPointerMove;
        element.MouseLeftButtonUp += OnPointerUp;
        element.LostMouseCapture += delegate { pressed = false; dragging = false; };
    }

    private void OpenSettings()
    {
        if (settingsWindow.IsVisible)
            return;
        studyNotes.Close();

        if (!pinnedTask)
        {
            speechUntil = default(DateTimeOffset);
            completionBubble = false;
            bubble.Dismiss(false);
        }
        UpdatePlacement();
        UpdateLayout();
        if (settingsWindow.Owner == null)
            settingsWindow.Owner = this;
        Point marker = menuButton.PointToScreen(new Point(menuButton.ActualWidth, 0));
        var work = Native.GetWorkArea(handle);
        double dpi = Native.GetDpi(handle) / 96.0;
        settingsWindow.MaxHeight = Math.Max(180, Math.Min(668, work.Height / dpi - 18));
        settingsWindow.Left = Math.Max(work.Left, marker.X - settingsPanel.Width * dpi) / dpi;
        settingsWindow.Top = Math.Max(work.Top, marker.Y - 445 * dpi) / dpi;
        UpdateQuietControls(DateTimeOffset.UtcNow);
        settingsWindow.Show();
        settingsWindow.UpdateLayout();
        PositionSettings();
        settingsWindow.Activate();
        settingsPanel.Reopen();
    }

    private void PositionSettings()
    {
        if (!settingsWindow.IsVisible || handle == IntPtr.Zero || !IsVisible)
            return;
        Point marker = menuButton.PointToScreen(new Point(menuButton.ActualWidth, 0));
        var work = Native.GetWorkArea(handle);
        IntPtr settingsHandle = new WindowInteropHelper(settingsWindow).Handle;
        Native.Rect rect;
        if (Native.GetWindowRect(settingsHandle, out rect))
        {
            int left = Math.Max(work.Left, Math.Min((int)marker.X - rect.Width, work.Right - rect.Width));
            int top = Math.Max(work.Top, Math.Min((int)marker.Y - rect.Height - 8, work.Bottom - rect.Height));
            Native.MoveIfNeeded(settingsHandle, rect, left, top);
        }
    }

    private void CloseSettings()
    {
        if (!settingsWindow.IsVisible)
            return;
        greetings.Save(greetingEditor.Text, automaticOption.IsChecked == true, soundOption.IsChecked == true);
        SaveScale();
        settingsWindow.Hide();
        greetingEditor.Text = greetings.EditorText;
        nextGreeting = default(DateTimeOffset);
    }

    private void ToggleQuiet()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        greetings.SetQuietUntil(greetings.QuietUntil > now ? default(DateTimeOffset) :
            now.AddMinutes(DragonGreetings.QuietMinutes));
        nextGreeting = default(DateTimeOffset);
        UpdateQuietControls(now);
    }

    private void UpdateQuietControls(DateTimeOffset now)
    {
        TimeSpan remaining = greetings.QuietUntil - now;
        if (remaining <= TimeSpan.Zero)
        {
            quietButton.Content = "安静 30 分钟";
            quietStatus.Text = string.Empty;
            return;
        }

        int seconds = (int)Math.Ceiling(remaining.TotalSeconds);
        quietButton.Content = "提前结束安静";
        quietStatus.Text = string.Format(CultureInfo.InvariantCulture, "安静中 · {0:00}:{1:00}", seconds / 60, seconds % 60);
    }

    private void UpdateModeButtons()
    {
        DragonPanel.SetChoice(followButton, !desktopMode);
        DragonPanel.SetChoice(desktopButton, desktopMode);
    }

    private void ChangeMode(bool pinToScreen)
    {
        desktopMode = pinToScreen;
        hasCustomPosition = false;
        UpdateModeButtons();
        UpdatePlacement();
    }

    private void ChangeSource(ActivitySource source)
    {
        if (source == greetings.Source)
            return;
        greetings.SetSource(source);
        UpdateSourceButtons();
        activityViewRevision++;
        UpdateActivitySource();
        RefreshDesktopActivity();
        RefreshActivity();
    }

    private void UpdateActivitySource()
    {
        ActivitySource detected = windowActivity.LastSample.Source;
        ActivitySource selected = greetings.Source == ActivitySource.Automatic || greetings.Source == detected ?
            detected : ActivitySource.Automatic;
        if (!windowActivity.SourceAvailable)
            sourceStatus.Text = "等待识别当前应用模式";
        else if (selected == ActivitySource.Automatic)
            sourceStatus.Text = detected == ActivitySource.Automatic ? "普通聊天 · 待机" : "等待 " + greetings.Source + " 窗口";
        else
            sourceStatus.Text = selected == ActivitySource.Codex && windowActivity.CodexSession == null ?
                "等待识别当前 Codex 会话" : "气泡来源 · " + selected;
        if (selected == activeSource)
            return;
        activeSource = selected;
        activityViewRevision++;
        ResetBubbleView();
    }

    private void ResetBubbleView()
    {
        pinnedTask = false;
        taskBubble = false;
        completionBubble = false;
        speechUntil = default(DateTimeOffset);
        nextGreeting = default(DateTimeOffset);
        bubble.Dismiss(false);
    }

    private void UpdateSourceButtons()
    {
        DragonPanel.SetChoice(automaticSourceButton, greetings.Source == ActivitySource.Automatic);
        DragonPanel.SetChoice(codexSourceButton, greetings.Source == ActivitySource.Codex);
        DragonPanel.SetChoice(workSourceButton, greetings.Source == ActivitySource.Work);
    }

    private void SetScale(int percentage)
    {
        scalePercent = percentage;
        scaleLabel.Text = percentage.ToString(CultureInfo.InvariantCulture) + "%";
        if (handle == IntPtr.Zero)
            ApplyLayout(MeasureOverlay(DefaultSize * percentage / 100.0, new Size(800, 600)));
        else
            UpdatePlacement();
    }

    private static int ReadScale()
    {
        try
        {
            int value;
            if (int.TryParse(File.ReadAllText(ScalePath), NumberStyles.None, CultureInfo.InvariantCulture, out value)
                && value >= MinimumScale && value <= MaximumScale)
                return value;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return 100;
    }

    private void SaveScale()
    {
        if (savedScale == scalePercent)
            return;

        try
        {
            Directory.CreateDirectory(SettingsFolder);
            File.WriteAllText(ScalePath, scalePercent.ToString(CultureInfo.InvariantCulture));
            savedScale = scalePercent;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async void RefreshActivity()
    {
        IntPtr host = codexWindow;
        WindowActivity context = windowActivity;
        if (loadingActivity || handle == IntPtr.Zero || !IsVisible || host == IntPtr.Zero || activeSource != ActivitySource.Codex ||
            !context.SourceAvailable)
            return;

        int revision = activityViewRevision;
        double gap = 148 * Native.GetDpi(host) / 96.0;
        string priorTitle = context.CodexTitle;
        DesktopPrompt priorPrompt = context.CodexPrompt;
        loadingActivity = true;
        try
        {
            var reading = await Task.Run(() =>
            {
                var desktop = WorkDesktopActivity.ReadCodexWindow(host, gap, priorTitle, priorPrompt);
                return Tuple.Create(activity.Read(desktop.Title), desktop);
            });
            if (handle == IntPtr.Zero || !IsVisible || context != windowActivity || revision != activityViewRevision ||
                host != codexWindow || context.ProcessId != Native.WindowProcessId(host) || Native.IsIconic(host))
                return;

            var sample = reading.Item1;
            var view = reading.Item2;
            if (!view.Available)
            {
                if (context.CodexWaiting != null)
                    context.CodexWaiting.InteractionControls = Rect.Empty;
                return;
            }
            if ((view.Title != null || context.CodexWaiting == null) && context.SelectCodexSession(sample.SessionId))
            {
                ResetBubbleView();
                UpdateActivitySource();
            }
            context.CodexTitle = view.Title ?? priorTitle;
            context.CodexPrompt = view.Prompt;
            AcceptActivity(context.Codex, sample.Snapshot, view.Prompt);
        }
        finally { loadingActivity = false; }
    }

    private async void RefreshDesktopActivity()
    {
        IntPtr host = codexWindow;
        if (loadingDesktop || handle == IntPtr.Zero || !IsVisible || host == IntPtr.Zero)
            return;

        int revision = activityViewRevision;
        uint hostPid = codexProcessId;
        WindowActivity context = windowActivity;
        ActivitySource preference = greetings.Source;
        var previous = context.LastSample;
        double maximumGap = 148 * Native.GetDpi(host) / 96.0;
        loadingDesktop = true;
        try
        {
            var sample = await Task.Run(() => desktopActivity.Read(host, preference, previous, maximumGap));
            if (handle == IntPtr.Zero || !IsVisible || revision != activityViewRevision || host != codexWindow ||
                hostPid != Native.WindowProcessId(host) || Native.IsIconic(host))
                return;

            bool firstRead = !context.SourceAvailable;
            context.SourceAvailable = sample.Available;
            if (context.SourceAvailable)
            {
                if (previous.Source == ActivitySource.Work && sample.Source != ActivitySource.Work)
                    context.WorkFeed.Accept(null);
                if (sample.Source != ActivitySource.Codex)
                {
                    context.CodexWaiting = null;
                    context.CodexPrompt = default(DesktopPrompt);
                    context.CodexTitle = null;
                }
                context.LastSample = sample;
            }
            UpdateActivitySource();

            if (sample.Available && sample.Source == ActivitySource.Codex &&
                (firstRead || previous.Source != ActivitySource.Codex || previous.Interaction != sample.Interaction))
                RefreshActivity();
            if (activeSource != ActivitySource.Work)
                return;
            context.Work.Observe(sample, DateTimeOffset.UtcNow);
            if (sample.Available && !sample.Working && context.Work.Current == null)
                context.WorkFeed.DismissCompletion();
            AcceptActivity(context.WorkFeed, context.Work.Current);
        }
        finally { loadingDesktop = false; }
    }

    private void SelectWindowActivity()
    {
        activityViewRevision++;
        foreach (var entry in new List<KeyValuePair<IntPtr, WindowActivity>>(windowActivities))
        {
            if (Native.WindowProcessId(entry.Key) != entry.Value.ProcessId)
                windowActivities.Remove(entry.Key);
        }

        if (!windowActivities.TryGetValue(codexWindow, out windowActivity))
        {
            windowActivity = new WindowActivity(codexProcessId);
            if (codexWindow != IntPtr.Zero && codexProcessId != 0)
                windowActivities.Add(codexWindow, windowActivity);
        }
        if (windowActivity.CodexWaiting != null)
            windowActivity.CodexWaiting.InteractionControls = Rect.Empty;
        if (windowActivity.Work.Current != null)
            windowActivity.Work.Current.InteractionControls = Rect.Empty;
        ResetBubbleView();
        UpdateActivitySource();
        Dispatcher.BeginInvoke(new Action(delegate { RefreshDesktopActivity(); RefreshActivity(); }), DispatcherPriority.Background);
    }

    private void AcceptActivity(ActivityFeed feed, ActivitySnapshot snapshot, DesktopPrompt prompt = default(DesktopPrompt))
    {
        var previous = LatestActivity;
        TaskInteraction priorInteraction = previous == null ? TaskInteraction.None : previous.PendingInteraction;
        if (feed == windowActivity.Codex)
        {
            var waiting = windowActivity.CodexWaiting;
            bool finishedWhileAway = prompt.Remembered && snapshot != null && (snapshot.Finished || snapshot.Interrupted) &&
                waiting != null && (waiting.TurnId == snapshot.TurnId || snapshot.End >= waiting.Start);
            if (prompt.Kind == TaskInteraction.None || finishedWhileAway)
            {
                windowActivity.CodexWaiting = null;
                if (finishedWhileAway)
                    windowActivity.CodexPrompt = default(DesktopPrompt);
            }
            else
            {
                var task = snapshot != null && !snapshot.Finished && !snapshot.Interrupted ? snapshot :
                    waiting ?? new ActivitySnapshot { Start = DateTimeOffset.UtcNow };
                windowActivity.CodexWaiting = task.CopyWithInteraction(prompt);
            }
        }
        feed.Accept(snapshot);
        if (feed != ActiveFeed || !IsVisible || !bubble.IsOpen || !taskBubble)
            return;
        if (completionBubble && CompletionNotice != null && CompletionNotice.IsWork &&
            !string.IsNullOrEmpty(CompletionNotice.Title) && !Equals(bubble.ToolTip, CompletionNotice.Title))
            bubble.Completed(CompletionNotice);
        if (completionBubble || CompletionNotice != null || LatestActivity == null)
            return;
        bubble.TaskStatus(LatestActivity, DateTimeOffset.UtcNow);
        if (LatestActivity.PendingInteraction != priorInteraction)
            bubble.Pulse();
    }

    private void DismissCompletion()
    {
        var feed = ActiveFeed;
        if (feed != null)
            feed.DismissCompletion();
        completionBubble = false;
        taskBubble = false;
        pinnedTask = false;
        speechUntil = default(DateTimeOffset);
        nextGreeting = default(DateTimeOffset);
        bubble.Dismiss(true);
        UpdateSpeech();
    }

    private bool Working()
    {
        return LatestActivity != null && !LatestActivity.Finished && !LatestActivity.Interrupted;
    }

    private bool WaitingForConfirmation()
    {
        return LatestActivity != null && LatestActivity.WaitingForConfirmation;
    }

    private void UpdateSpeech()
    {
        if (!IsVisible)
            return;
        DateTimeOffset now = DateTimeOffset.UtcNow;
        if (settingsWindow.IsVisible)
            UpdateQuietControls(now);
        if (CompletionNotice != null && (greetings.Automatic || (bubble.IsOpen && taskBubble)))
        {
            expression.Update(DragonMood.Done, now);
            if (!completionBubble || !bubble.IsOpen)
                ShowCompletion();
            return;
        }

        if (bubble.IsOpen && taskBubble && !completionBubble && LatestActivity != null)
            bubble.UpdateElapsed(LatestActivity, now);
        bool working = Working();
        bool waiting = WaitingForConfirmation();
        DragonMood mood = waiting ? DragonMood.Waiting : working ? DragonMood.Working : DragonMood.Idle;
        expression.Update(mood, now);
        if (working && (waiting || greetings.Automatic))
        {
            nextGreeting = default(DateTimeOffset);
            if ((completionBubble || !pinnedTask || !bubble.IsOpen) && !settingsWindow.IsVisible && !pressed)
                Speak(false);
            return;
        }

        if (completionBubble)
        {
            completionBubble = false;
            taskBubble = false;
            bubble.Dismiss(true);
        }
        if (pinnedTask)
        {
            pinnedTask = false;
            if (working || LatestActivity == null)
            {
                speechUntil = default(DateTimeOffset);
                bubble.Dismiss(true);
            }
            else
            {
                speechUntil = now + TimeSpan.FromSeconds(4);
            }
        }

        if (speechUntil != default(DateTimeOffset) && now >= speechUntil)
        {
            speechUntil = default(DateTimeOffset);
            bubble.Dismiss(true);
        }

        if (greetings.QuietUntil > now || (windowActivity.LastSample.Available &&
            windowActivity.LastSample.Source == ActivitySource.Automatic))
        {
            nextGreeting = default(DateTimeOffset);
            return;
        }

        if (nextGreeting == default(DateTimeOffset))
            nextGreeting = now + greetings.GreetingDelay(true);
        if (!working && greetings.Automatic && !settingsWindow.IsVisible && !pressed &&
            bubble.Visibility == Visibility.Collapsed && now >= nextGreeting)
            Speak(false);
    }

    private void Speak(bool manual)
    {
        if (CompletionNotice != null)
        {
            ShowCompletion();
            return;
        }
        if (!CanShowBubble())
            return;

        DateTimeOffset now = DateTimeOffset.UtcNow;
        bool working = Working();
        bool wasPinnedAndVisible = (pinnedTask || completionBubble) && bubble.IsOpen;
        completionBubble = false;
        pinnedTask = working && (greetings.Automatic || WaitingForConfirmation());
        taskBubble = working || (manual && LatestActivity != null && LatestActivity.ShowAt(now));
        if (taskBubble)
            bubble.TaskStatus(LatestActivity, now);
        else
            bubble.Greeting(greetings.Next());
        if (!wasPinnedAndVisible || !pinnedTask)
            bubble.Pop();
        speechUntil = pinnedTask ? default(DateTimeOffset) : now + TimeSpan.FromSeconds(taskBubble ? 8 : 5.5);
        nextGreeting = working ? default(DateTimeOffset) : now + greetings.GreetingDelay(false);
        UpdatePlacement();
    }

    private bool CanShowBubble()
    {
        if (!IsVisible || settingsWindow.IsVisible || !TryGetAnchor())
            return false;
        return !GetOverlayPlacement(Native.GetDpi(handle) / 96.0).Bubble.IsEmpty;
    }

    private void ShowCompletion()
    {
        if (pressed || !CanShowBubble())
            return;
        ActivitySnapshot completion = CompletionNotice;
        if (completion == null)
            return;
        bool visible = bubble.IsOpen;
        completionBubble = true;
        taskBubble = true;
        pinnedTask = false;
        speechUntil = default(DateTimeOffset);
        bubble.Completed(completion);
        if (visible)
            bubble.Pulse();
        else
            bubble.Pop();
        UpdatePlacement();
    }

    private bool TryGetAnchor()
    {
        IntPtr previousHost = codexWindow;
        uint previousPid = codexProcessId;
        IntPtr foreground = Native.GetForegroundWindow();
        if (foreground != observedForeground)
        {
            observedForeground = foreground;
            if (Native.IsCodexWindow(foreground))
            {
                if (foreground == codexWindow)
                    studyNotes.ReloadAfterReturn();
                codexWindow = foreground;
                codexProcessId = Native.WindowProcessId(foreground);
            }
        }

        if (codexWindow == IntPtr.Zero || Native.WindowProcessId(codexWindow) != codexProcessId)
        {
            DateTimeOffset now = DateTimeOffset.UtcNow;
            if (now < nextWindowLookup)
                return false;
            nextWindowLookup = now.AddSeconds(2);
            codexWindow = Native.FindCodexWindow();
            codexProcessId = Native.WindowProcessId(codexWindow);
        }

        if (codexWindow != previousHost || codexProcessId != previousPid)
        {
            studyNotes.Close();
            SelectWindowActivity();
        }

        if (codexWindow == IntPtr.Zero || Native.IsIconic(codexWindow) ||
            !Native.IsWindowVisible(codexWindow) || Native.IsCloaked(codexWindow))
            return false;

        Native.Rect work = Native.GetWorkArea(codexWindow);
        if (desktopMode)
            anchorArea = work;
        else
        {
            Native.Rect frame;
            if (!Native.TryGetWindowBounds(codexWindow, out frame))
                return false;
            anchorArea = frame.Intersect(work);
        }

        return anchorArea.Width > 50 && anchorArea.Height > 50;
    }

    private bool TryFitBubble(double avatarWidth, Size room, out Rect bounds, out Size extent)
    {
        const double padding = 9;
        double avatarHeight = Math.Ceiling(avatarWidth * aspectRatio);
        double panelWidth = avatarWidth + 2 * PortraitMargin;
        double headX = PortraitMargin + avatarWidth * HeadSideX;
        double headY = avatarHeight * HeadSideY;
        double reach = panelWidth - headX;
        double ratio = DragonThoughtBubble.PreferredTipRatio;
        double sideRoom = Math.Min(room.Width - 2 * padding, (room.Width - reach - padding) / ratio);
        double preferred = Math.Min(DragonThoughtBubble.PreferredWidth,
            Math.Max(DragonThoughtBubble.MinimumWidth, avatarWidth + 28));
        double sideWidth = Math.Min(preferred, sideRoom);
        double upperSpace = Math.Max(NotesButtonSpace, DragonThoughtBubble.TipForWidth(sideWidth) + padding - headY);
        bool besideFace = sideWidth >= DragonThoughtBubble.MinimumWidth && avatarHeight + upperSpace <= room.Height;
        double bubbleWidth = besideFace ? sideWidth : Math.Min(preferred, room.Width - padding * 2);
        double bubbleHeight = DragonThoughtBubble.HeightForWidth(bubbleWidth);
        double top = besideFace ? upperSpace + headY - DragonThoughtBubble.TipForWidth(bubbleWidth) : padding;
        double height = avatarHeight + (besideFace ? upperSpace : Math.Max(NotesButtonSpace, bubbleHeight + padding));
        double width = besideFace
            ? Math.Max(panelWidth, Math.Max(bubbleWidth + 2 * padding, bubbleWidth * ratio + reach + padding))
            : Math.Min(room.Width, Math.Max(panelWidth, bubbleWidth + padding * 2));
        if (bubbleWidth < DragonThoughtBubble.MinimumWidth || width > room.Width || height > room.Height)
        {
            bounds = Rect.Empty;
            extent = Size.Empty;
            return false;
        }

        double left = besideFace ? Math.Max(padding, Math.Min(width - bubbleWidth - padding, width - reach - bubbleWidth * ratio)) : padding;
        bounds = new Rect(left, top, bubbleWidth, bubbleHeight);
        extent = new Size(width, height);
        return true;
    }

    private struct OverlayLayout
    {
        internal double PortraitWidth;
        internal Rect Bubble;
        internal Size Extent;
        internal Point Origin;
        internal bool ShowPortrait;
    }

    private OverlayLayout MeasureOverlay(double portraitWidth, Size room)
    {
        var layout = new OverlayLayout { PortraitWidth = portraitWidth, ShowPortrait = true };
        // Reserve the transparent bubble space so showing or hiding it never resizes the layered window.
        if (!TryFitBubble(portraitWidth, room, out layout.Bubble, out layout.Extent))
            layout.Extent = ExtentWithoutBubble(portraitWidth);
        return layout;
    }

    private Size ExtentWithoutBubble(double portraitWidth)
    {
        return new Size(portraitWidth + 2 * PortraitMargin,
            Math.Ceiling(portraitWidth * aspectRatio) + NotesButtonSpace);
    }

    private void ApplyLayout(OverlayLayout layout)
    {
        portrait.Width = layout.PortraitWidth;
        portrait.Height = Math.Ceiling(layout.PortraitWidth * aspectRatio);
        portraitPanel.Width = layout.PortraitWidth + 2 * PortraitMargin;
        portraitPanel.Height = portrait.Height;
        portraitPanel.Visibility = layout.ShowPortrait ? Visibility.Visible : Visibility.Collapsed;
        notesButton.Visibility = portraitPanel.Visibility;
        Width = layout.Extent.Width;
        Height = layout.Extent.Height;
        Rect bounds = layout.Bubble;
        if (!bounds.IsEmpty)
        {
            Canvas.SetLeft(bubble, bounds.Left);
            Canvas.SetTop(bubble, bounds.Top);
            bubble.Width = bounds.Width;
            bubble.AimAt(Width - portraitPanel.Width + PortraitMargin + layout.PortraitWidth * HeadSideX - bounds.Left);
        }
        else
            bubble.Dismiss(false);
        Canvas.SetLeft(portraitPanel, Width - portraitPanel.Width);
        Canvas.SetTop(portraitPanel, Height - portrait.Height);
        Canvas.SetTop(notesButton, Height - portrait.Height + OverlayButtonInset - NotesButtonSpace);
        if (!layout.ShowPortrait)
            studyNotes.Close();
    }

    private OverlayLayout GetOverlayPlacement(double dpi)
    {
        double availableWidth = anchorArea.Width / dpi - 18;
        double availableHeight = (anchorArea.Height / dpi - NotesButtonSpace) / aspectRatio;
        double fit = Math.Max(1, Math.Min(DefaultSize * scalePercent / 100.0,
            Math.Min(availableWidth - 2 * PortraitMargin, availableHeight)));
        int inset = hasCustomPosition ? rightOffset : (int)Math.Round(10 * dpi);
        int bottom = hasCustomPosition ? bottomOffset : 0;
        var room = new Size(Math.Max(0, (anchorArea.Width - inset) / dpi),
            Math.Max(0, (anchorArea.Height - bottom) / dpi));
        var layout = MeasureOverlay(fit, room);
        var area = new Rect(anchorArea.Left, anchorArea.Top, anchorArea.Width, anchorArea.Height);
        var activity = LatestActivity;
        Rect controls = activity != null && activity.WaitingForConfirmation ? activity.InteractionControls : Rect.Empty;
        if (!controls.IsEmpty && controls.Width > 0 && controls.Height > 0)
        {
            // Leave room for the bounce and physical-pixel rounding at the edge of a button.
            controls.Inflate(Math.Ceiling(16 * dpi), Math.Ceiling(16 * dpi));
        }
        else
            controls = Rect.Empty;

        Size pixels = PixelExtent(layout.Extent, dpi);
        Point preferred = DockOrigin(area, pixels, inset, bottom);
        if (TryAvoidControls(area, pixels, preferred, controls, out layout.Origin))
            return layout;

        layout.Bubble = Rect.Empty;
        layout.Extent = ExtentWithoutBubble(fit);
        pixels = PixelExtent(layout.Extent, dpi);
        preferred = DockOrigin(area, pixels, inset, bottom);
        layout.ShowPortrait = TryAvoidControls(area, pixels, preferred, controls, out layout.Origin);
        return layout;
    }

    private static Size PixelExtent(Size extent, double dpi)
    {
        return new Size(Math.Ceiling(extent.Width * dpi), Math.Ceiling(extent.Height * dpi));
    }

    private static Point DockOrigin(Rect area, Size extent, int inset, int bottom)
    {
        return new Point(Math.Max(area.Left, area.Right - extent.Width - inset),
            Math.Max(area.Top, area.Bottom - extent.Height - bottom));
    }

    internal static bool TryAvoidControls(Rect area, Size extent, Point preferred, Rect controls, out Point origin)
    {
        origin = preferred;
        controls.Intersect(area);
        if (controls.IsEmpty || !controls.IntersectsWith(new Rect(preferred, extent)))
            return true;

        // All possible placements fit on at least one full side of the protected controls.
        var regions = new[]
        {
            new Rect(area.Left, area.Top, area.Width, controls.Top - area.Top),
            new Rect(area.Left, controls.Bottom, area.Width, area.Bottom - controls.Bottom),
            new Rect(area.Left, area.Top, controls.Left - area.Left, area.Height),
            new Rect(controls.Right, area.Top, area.Right - controls.Right, area.Height)
        };
        double bestDistance = double.PositiveInfinity;
        foreach (Rect region in regions)
        {
            if (region.Width < extent.Width || region.Height < extent.Height)
                continue;
            var candidate = new Point(
                Math.Max(region.Left, Math.Min(preferred.X, region.Right - extent.Width)),
                Math.Max(region.Top, Math.Min(preferred.Y, region.Bottom - extent.Height)));
            double distance = (candidate - preferred).LengthSquared;
            if (distance < bestDistance)
            {
                origin = candidate;
                bestDistance = distance;
            }
        }
        return !double.IsPositiveInfinity(bestDistance);
    }

    private void UpdatePlacement()
    {
        if (handle == IntPtr.Zero)
            return;
        if (!TryGetAnchor())
        {
            studyNotes.Close();
            CloseSettings();
            if (pressed)
                Mouse.Capture(null);
            SetOverlayVisible(false);
            return;
        }
        if (pressed)
            return;

        OverlayLayout layout = GetOverlayPlacement(Native.GetDpi(handle) / 96.0);
        ApplyLayout(layout);

        Native.Rect current;
        if (!Native.GetWindowRect(handle, out current))
            return;
        int left = (int)Math.Round(layout.Origin.X);
        int top = (int)Math.Round(layout.Origin.Y);
        SetOverlayVisible(true);
        Native.PlaceAboveHost(handle, codexWindow, current, left, top);
        if (left != current.Left || top != current.Top)
            studyNotes.Reposition();
    }

    private void SetOverlayVisible(bool visible)
    {
        if (visible == IsVisible && Opacity == (visible ? 1 : 0))
            return;

        if (visible)
        {
            Show();
            Opacity = 1;
            RefreshActivity();
            RefreshDesktopActivity();
        }
        else
        {
            nextGreeting = default(DateTimeOffset);
            speechUntil = default(DateTimeOffset);
            pinnedTask = false;
            completionBubble = false;
            taskBubble = false;
            activityViewRevision++;
            expression.Reset();
            bubble.Dismiss(false);
            Opacity = 0;
            Hide();
        }
    }

    private void OnPointerDown(object sender, MouseButtonEventArgs args)
    {
        if (!Native.GetCursorPos(out pressedAt) || !Native.GetWindowRect(handle, out originalBounds))
            return;

        pressed = true;
        dragging = false;
        Mouse.Capture((IInputElement)sender);
        PlayClickSound();
        args.Handled = true;
    }

    private void OnPointerMove(object sender, MouseEventArgs args)
    {
        Native.CursorPoint pointer;
        if (!pressed || args.LeftButton != MouseButtonState.Pressed || !Native.GetCursorPos(out pointer))
            return;

        int dx = pointer.X - pressedAt.X;
        int dy = pointer.Y - pressedAt.Y;
        if (!dragging && Math.Abs(dx) + Math.Abs(dy) < 8)
            return;

        dragging = true;
        hasCustomPosition = true;
        int left = Math.Max(anchorArea.Left, Math.Min(originalBounds.Left + dx, anchorArea.Right - originalBounds.Width));
        int top = Math.Max(anchorArea.Top, Math.Min(originalBounds.Top + dy, anchorArea.Bottom - originalBounds.Height));
        rightOffset = Math.Max(0, anchorArea.Right - left - originalBounds.Width);
        bottomOffset = Math.Max(0, anchorArea.Bottom - top - originalBounds.Height);
        Native.Rect current;
        if (Native.GetWindowRect(handle, out current))
            Native.MoveIfNeeded(handle, current, left, top);
    }

    private void OnPointerUp(object sender, MouseButtonEventArgs args)
    {
        if (!pressed)
            return;

        bool wasDragging = dragging;
        pressed = false;
        dragging = false;
        Mouse.Capture(null);
        if (wasDragging)
            UpdatePlacement();
        else
        {
            BouncePortrait();
            if (completionBubble && bubble.IsOpen)
                DismissCompletion();
            else
                Speak(true);
        }
        args.Handled = true;
    }

    private void PlayClickSound()
    {
        if (greetings.SoundEnabled)
            clickSound.PlayAsync();
    }

    private void BouncePortrait()
    {
        DragonSpring.Bounce(portraitSpring, 0.036, 0.115);
    }
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        internal int Left, Top, Right, Bottom;
        internal int Width { get { return Right - Left; } }
        internal int Height { get { return Bottom - Top; } }

        internal Rect Intersect(Rect other)
        {
            return new Rect
            {
                Left = Math.Max(Left, other.Left), Top = Math.Max(Top, other.Top),
                Right = Math.Min(Right, other.Right), Bottom = Math.Min(Bottom, other.Bottom)
            };
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct CursorPoint { internal int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        internal uint Size;
        internal Rect Bounds;
        internal Rect Work;
        internal uint Flags;
    }

    [DllImport("user32.dll")]
    internal static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    internal static extern bool GetWindowRect(IntPtr window, out Rect bounds);

    [DllImport("user32.dll")]
    internal static extern bool GetCursorPos(out CursorPoint point);

    [DllImport("user32.dll")]
    internal static extern short GetAsyncKeyState(int virtualKey);

    [DllImport("user32.dll")]
    internal static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    internal static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    internal static extern IntPtr GetWindow(IntPtr window, uint relative);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

    [DllImport("user32.dll")]
    private static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, uint attribute, out Rect bounds, int size);

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmGetFlag(IntPtr window, uint attribute, out int value, int size);

    internal static void TryEnablePerMonitorDpi()
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
    }

    internal static void ConfigureOverlay(IntPtr window)
    {
        const int extendedStyle = -20;
        const long toolWindow = 0x80;
        const long noActivate = 0x08000000;
        long value = GetWindowLongPtr(window, extendedStyle).ToInt64();
        SetWindowLongPtr(window, extendedStyle, new IntPtr(value | toolWindow | noActivate));
    }

    internal static uint WindowProcessId(IntPtr window)
    {
        uint pid;
        return window != IntPtr.Zero && GetWindowThreadProcessId(window, out pid) != 0 ? pid : 0;
    }

    internal static bool IsCloaked(IntPtr window)
    {
        int cloaked;
        return DwmGetFlag(window, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    internal static bool IsCodexWindow(IntPtr window)
    {
        uint id = WindowProcessId(window);
        // A dialog or tool popup must never replace its application's main window.
        if (id == 0 || GetWindow(window, 4) != IntPtr.Zero ||
            (GetWindowLongPtr(window, -20).ToInt64() & 0x80) != 0)
            return false;
        try
        {
            using (Process process = Process.GetProcessById((int)id))
            {
                string name = process.ProcessName;
                return string.Equals(name, "ChatGPT", StringComparison.OrdinalIgnoreCase) ||
                       string.Equals(name, "Codex", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    internal static IntPtr FindCodexWindow()
    {
        foreach (string name in new[] { "ChatGPT", "Codex" })
        {
            Process[] processes = Process.GetProcessesByName(name);
            IntPtr found = IntPtr.Zero;
            foreach (Process process in processes)
            {
                using (process)
                {
                    if (found != IntPtr.Zero)
                        continue;
                    try
                    {
                        IntPtr window = process.MainWindowHandle;
                        if (window != IntPtr.Zero && IsWindowVisible(window) && !IsCloaked(window))
                            found = window;
                    }
                    catch (InvalidOperationException) { }
                    catch (System.ComponentModel.Win32Exception) { }
                }
            }
            if (found != IntPtr.Zero)
                return found;
        }
        return IntPtr.Zero;
    }

    internal static bool TryGetWindowBounds(IntPtr window, out Rect area)
    {
        const uint frameBounds = 9;
        return DwmGetWindowAttribute(window, frameBounds, out area, Marshal.SizeOf(typeof(Rect))) == 0 ||
               GetWindowRect(window, out area);
    }

    internal static Rect GetWorkArea(IntPtr reference)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf(typeof(MonitorInfo)) };
        if (GetMonitorInfo(MonitorFromWindow(reference, 2), ref info))
            return info.Work;

        System.Windows.Rect fallback = SystemParameters.WorkArea;
        return new Rect { Left = (int)fallback.Left, Top = (int)fallback.Top, Right = (int)fallback.Right, Bottom = (int)fallback.Bottom };
    }

    internal static uint GetDpi(IntPtr window)
    {
        uint value = GetDpiForWindow(window);
        return value == 0 ? 96 : value;
    }

    internal static void MoveIfNeeded(IntPtr window, Rect current, int left, int top)
    {
        if (current.Left == left && current.Top == top)
            return;
        const uint keepSizeAndFocus = 0x0001 | 0x0004 | 0x0010 | 0x0200;
        SetWindowPos(window, IntPtr.Zero, left, top, 0, 0, keepSizeAndFocus);
    }

    internal static void PlaceAboveHost(IntPtr widget, IntPtr host, Rect current, int left, int top)
    {
        const uint keepFocusAndSize = 0x0001 | 0x0010 | 0x0200;
        const uint keepPosition = 0x0002;
        const uint windowAbove = 3;
        bool hostTopmost = IsTopmost(host);
        if (IsTopmost(widget) != hostTopmost)
            SetWindowPos(widget, new IntPtr(hostTopmost ? -1 : -2), 0, 0, 0, 0, keepFocusAndSize | keepPosition);

        IntPtr aboveHost = GetWindow(host, windowAbove);
        if (aboveHost == widget)
        {
            MoveIfNeeded(widget, current, left, top);
            return;
        }

        if (hostTopmost && aboveHost == IntPtr.Zero)
            aboveHost = new IntPtr(-1);
        else if (!hostTopmost && IsTopmost(aboveHost))
            aboveHost = IntPtr.Zero;

        SetWindowPos(widget, aboveHost, left, top, 0, 0, keepFocusAndSize);
    }

    private static bool IsTopmost(IntPtr window)
    {
        return window != IntPtr.Zero && (GetWindowLongPtr(window, -20).ToInt64() & 8) != 0;
    }
}
