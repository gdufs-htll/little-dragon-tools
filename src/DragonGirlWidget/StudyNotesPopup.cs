using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal sealed class StudyNotesPopup
{
    private readonly Button anchor;
    private readonly Window window;
    private readonly NotesWorkspacePanel panel;
    private readonly NoteLibraryMonitor monitor;
    private bool openedExternalPath;

    internal StudyNotesPopup(Button anchor, BitmapSource avatar, string planPath)
    {
        this.anchor = anchor;
        panel = new NotesWorkspacePanel(avatar, new StudyPlanStore(planPath), OpenPath, Dismiss);
        window = new Window
        {
            Title = "小笨龙笔记", Width = 406, Height = 515, Background = Brushes.Transparent,
            WindowStyle = WindowStyle.None, WindowStartupLocation = WindowStartupLocation.Manual,
            ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Topmost = true,
            ShowInTaskbar = false, Content = panel
        };
        monitor = new NoteLibraryMonitor(window.Dispatcher, Path.GetDirectoryName(NotebookLibrary.StudyFolder), panel.ReloadChangedNotes);
        window.IsVisibleChanged += delegate
        {
            if (window.IsVisible)
                monitor.Start();
            else
                monitor.Stop();
        };
        window.Deactivated += delegate
        {
            // The icon handles its own closing click, even when Windows first changes focus.
            if (!openedExternalPath && !ClickingAnchor())
                Close();
        };
        window.Activated += delegate
        {
            ReloadAfterReturn();
            window.Topmost = true;
        };
        window.Closing += delegate(object sender, CancelEventArgs args)
        {
            args.Cancel = true;
            Dismiss();
        };
        window.PreviewKeyDown += delegate(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.Escape)
            {
                Dismiss();
                args.Handled = true;
            }
        };
    }

    internal void Toggle()
    {
        if (window.IsVisible)
        {
            Dismiss();
            return;
        }
        var owner = Window.GetWindow(anchor);
        if (owner == null || !anchor.IsVisible || PresentationSource.FromVisual(anchor) == null)
            return;
        if (window.Owner != owner)
            window.Owner = owner;

        var handle = new WindowInteropHelper(owner).Handle;
        var work = Native.GetWorkArea(handle);
        double dpi = Native.GetDpi(handle) / 96.0;
        var point = anchor.PointToScreen(new Point(anchor.ActualWidth, 0));
        var lower = anchor.PointToScreen(new Point(0, anchor.ActualHeight));
        window.Width = Math.Min(406, work.Width / dpi - 14);
        window.Height = Math.Min(515, work.Height / dpi - 14);
        window.Left = Math.Max(work.Left, point.X - window.Width * dpi) / dpi;
        window.Top = Math.Max(work.Top, point.Y - window.Height * dpi - 7) / dpi;
        window.Show();
        Position(work, point, lower.Y);
        window.Activate();
        panel.Reload();
        panel.FocusInput();
    }

    internal void Close()
    {
        openedExternalPath = false;
        if (window.IsVisible)
            window.Hide();
    }

    internal void ReloadAfterReturn()
    {
        if (!openedExternalPath || !window.IsVisible)
            return;
        openedExternalPath = false;
        panel.ReloadChangedNotes();
    }

    private void Dismiss()
    {
        Close();
        panel.ClearInputs();
    }

    internal void Reposition()
    {
        if (!window.IsVisible || PresentationSource.FromVisual(anchor) == null)
            return;
        var handle = new WindowInteropHelper(window.Owner).Handle;
        var point = anchor.PointToScreen(new Point(anchor.ActualWidth, 0));
        var lower = anchor.PointToScreen(new Point(0, anchor.ActualHeight));
        Position(Native.GetWorkArea(handle), point, lower.Y);
    }

    private bool ClickingAnchor()
    {
        Native.CursorPoint cursor;
        if ((Native.GetAsyncKeyState(1) & 0x8000) == 0 || PresentationSource.FromVisual(anchor) == null ||
            !Native.GetCursorPos(out cursor))
            return false;
        return new Rect(anchor.RenderSize).Contains(anchor.PointFromScreen(new Point(cursor.X, cursor.Y)));
    }

    private void Position(Native.Rect work, Point point, double anchorBottom)
    {
        var handle = new WindowInteropHelper(window).Handle;
        Native.Rect current;
        if (Native.GetWindowRect(handle, out current))
        {
            int left = Math.Max(work.Left, Math.Min((int)point.X - current.Width, work.Right - current.Width));
            int above = (int)point.Y - current.Height - 7;
            int below = (int)anchorBottom + 7;
            int top = above < work.Top && below + current.Height <= work.Bottom ? below :
                Math.Max(work.Top, Math.Min(above, work.Bottom - current.Height));
            Native.MoveIfNeeded(handle, current, left, top);
        }
    }

    private void OpenPath(string path)
    {
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                panel.SetFeedback("找不到这个文件或文件夹，请刷新笔记面板。");
                return;
            }
            // Let the viewer come to the front while keeping the panel and its current results alive.
            panel.RememberScrollForReturn();
            openedExternalPath = true;
            window.Topmost = false;
            using (Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })) { }
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is Win32Exception)
        {
            openedExternalPath = false;
            window.Topmost = true;
            panel.SetFeedback("无法打开这项笔记，请检查文件或默认打开方式。");
        }
    }
}
