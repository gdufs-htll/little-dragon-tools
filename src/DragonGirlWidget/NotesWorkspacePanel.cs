using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

internal sealed class NotesWorkspacePanel : Border
{
    private enum Page { Search, Progress, Plan, Review }
    private enum ReloadMode { None, Changes, Notes, All }
    private sealed class ReviewUndo
    {
        internal string Path;
        internal string Line;
        internal string Topic;
    }
    private const int SearchBatchSize = 16;
    private static readonly Regex Edition = new Regex(@"第\s*[0-9一二两三四五六七八九十]+\s*版(?:\s*全球版|\s*美版)?");

    private readonly StudyPlanStore planStore;
    private readonly Action<string> openPath;
    private readonly ScrollViewer scroll = DragonPanel.VerticalScroll();
    private readonly Button[] tabs;
    private readonly Button[] scopes;
    private readonly Border searchScopes;
    private readonly TextBlock feedback = DragonPanel.Feedback();
    private readonly DockPanel undoRow = new DockPanel();
    private readonly TextBlock undoMessage = DragonPanel.Caption(string.Empty);
    private readonly Button undoButton;
    private readonly StackPanel searchView = new StackPanel();
    private readonly StackPanel results = new StackPanel();
    private readonly StackPanel planView = new StackPanel();
    private readonly StackPanel planRows = new StackPanel();
    private readonly TextBox query = Editor("搜索标题或正文", 160);
    private readonly TextBox planSubject = Editor("科目", 90);
    private readonly TextBox planTask = Editor("计划内容", 220);
    private readonly Button addPlan;
    private readonly Button cancelEdit;
    private readonly Button pickSubject;
    private readonly ScrollViewer subjectPicker = DragonPanel.VerticalScroll();
    private readonly StackPanel subjectChoices = new StackPanel();
    private NotebookLibrary library = new NotebookLibrary();
    private List<StudyPlanItem> plan = new List<StudyPlanItem>();
    private bool canEditPlan;
    private ReloadMode activeRead;
    private ReloadMode queuedRead;
    private double? externalScrollOffset;
    private Page activePage;
    private NotesScope scope;
    private int searchLimit = SearchBatchSize;
    private string editingPlanId;
    private string draftSubject;
    private string draftTask;
    private ReviewUndo lastReviewUndo;
    private bool savingReview;

    internal NotesWorkspacePanel(BitmapSource avatar, StudyPlanStore planStore, Action<string> openPath, Action close)
    {
        this.planStore = planStore;
        this.openPath = openPath;
        DragonPanel.StyleFrame(this);
        var frame = new DockPanel();
        var exit = DragonPanel.Button("×", delegate { close(); });
        exit.Width = 34;
        exit.FontSize = 17;
        exit.ToolTip = "关闭笔记面板";
        AutomationProperties.SetName(exit, "关闭笔记面板");
        AddDocked(frame, DragonPanel.Header("笔记", avatar, exit), Dock.Top);

        tabs = new[]
        {
            DragonPanel.Button("搜索", delegate { SelectPage(Page.Search); }),
            DragonPanel.Button("学习进度", delegate { SelectPage(Page.Progress); }),
            DragonPanel.Button("学习计划", delegate { SelectPage(Page.Plan); })
        };
        var navigation = Choices(tabs);
        navigation.Margin = new Thickness(0, 0, 0, 10);
        AddDocked(frame, navigation, Dock.Top);

        var footer = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
        feedback.TextWrapping = TextWrapping.Wrap;
        feedback.TextTrimming = TextTrimming.None;
        undoButton = DragonPanel.Button("撤销", delegate { UndoReviewStatus(); });
        undoButton.Margin = new Thickness(8, 0, 0, 0);
        AutomationProperties.SetName(undoButton, "撤销最近一次复习标记");
        undoMessage.VerticalAlignment = VerticalAlignment.Center;
        AddDocked(undoRow, undoButton, Dock.Right);
        undoRow.Children.Add(undoMessage);
        footer.Children.Add(undoRow);
        footer.Children.Add(feedback);
        var shortcuts = new UniformGrid { Columns = 3, Margin = new Thickness(0, 3, 0, 0) };
        shortcuts.Children.Add(DragonPanel.Button("学习笔记文件夹", delegate { openPath(NotebookLibrary.StudyFolder); }));
        shortcuts.Children.Add(DragonPanel.Button("工作笔记文件夹", delegate { openPath(NotebookLibrary.WorkFolder); }));
        var refresh = DragonPanel.Button("刷新", delegate { ClearInputs(); Reload(); });
        refresh.ToolTip = "重新读取笔记和计划，并清空输入框";
        shortcuts.Children.Add(refresh);
        footer.Children.Add(shortcuts);
        AddDocked(frame, footer, Dock.Bottom);
        frame.Children.Add(scroll);
        Child = frame;

        scopes = new[]
        {
            DragonPanel.Button("全部", delegate { ChangeScope(NotesScope.All); }),
            DragonPanel.Button("学习", delegate { ChangeScope(NotesScope.Study); }),
            DragonPanel.Button("工作", delegate { ChangeScope(NotesScope.Work); })
        };
        var search = new StackPanel();
        search.Children.Add(Labelled("搜索标题或正文", query));
        searchScopes = Choices(scopes);
        searchScopes.Margin = new Thickness(0, 8, 0, 0);
        search.Children.Add(searchScopes);
        searchView.Children.Add(DragonPanel.Tile(search));
        searchView.Children.Add(results);
        searchView.RequestBringIntoView += KeepScrollDuringReturn;
        query.TextChanged += delegate
        {
            externalScrollOffset = null;
            searchLimit = SearchBatchSize;
            RenderSearch();
        };
        scroll.PreviewMouseWheel += delegate { externalScrollOffset = null; };

        var form = new StackPanel();
        var subjectLine = new DockPanel();
        pickSubject = DragonPanel.Button("选已有科目", delegate { ToggleSubjectPicker(); });
        pickSubject.Margin = new Thickness(6, 0, 0, 0);
        AddDocked(subjectLine, pickSubject, Dock.Right);
        subjectLine.Children.Add(planSubject);
        form.Children.Add(Labelled("科目", subjectLine));
        subjectPicker.Visibility = Visibility.Collapsed;
        subjectPicker.MaxHeight = 145;
        subjectPicker.Margin = new Thickness(0, 5, 0, 0);
        subjectPicker.Content = subjectChoices;
        form.Children.Add(subjectPicker);
        var taskField = Labelled("下一步", planTask);
        taskField.Margin = new Thickness(0, 8, 0, 0);
        form.Children.Add(taskField);
        var formActions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 9, 0, 0) };
        cancelEdit = DragonPanel.Button("取消", delegate { FinishEditing(); });
        cancelEdit.Margin = new Thickness(0, 0, 6, 0);
        formActions.Children.Add(cancelEdit);
        addPlan = DragonPanel.Button("添加计划", delegate { SavePlanForm(); }, true);
        formActions.Children.Add(addPlan);
        form.Children.Add(formActions);
        planTask.KeyDown += delegate(object sender, KeyEventArgs args)
        {
            if (args.Key == Key.Enter)
            {
                SavePlanForm();
                args.Handled = true;
            }
        };
        planView.Children.Add(DragonPanel.Tile(form));
        planView.Children.Add(planRows);
        planView.RequestBringIntoView += KeepScrollDuringReturn;

        SetFeedback(string.Empty);
        ChangeScope(NotesScope.All);
        SelectPage(Page.Search);
    }

    private static void AddDocked(DockPanel panel, UIElement content, Dock side)
    {
        DockPanel.SetDock(content, side);
        panel.Children.Add(content);
    }

    private static TextBox Editor(string name, int maximum)
    {
        var field = new TextBox { MinHeight = 34, FontSize = 13, MaxLength = maximum, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(field, name);
        DragonPanel.StyleEditor(field);
        return field;
    }

    private static StackPanel Labelled(string label, UIElement field)
    {
        var stack = new StackPanel();
        var title = DragonPanel.FieldLabel(label);
        title.Margin = new Thickness(0, 0, 0, 5);
        stack.Children.Add(title);
        stack.Children.Add(field);
        return stack;
    }

    private static Border Choices(Button[] buttons)
    {
        var row = new UniformGrid { Columns = buttons.Length };
        foreach (Button button in buttons)
            row.Children.Add(button);
        return DragonPanel.ChoiceRail(row);
    }

    internal void SetFeedback(string message)
    {
        feedback.Text = message;
        feedback.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void FocusInput()
    {
        if (scroll.VerticalOffset > 0)
            return;
        if (activePage == Page.Search)
            query.Focus();
        else if (activePage == Page.Plan)
            planSubject.Focus();
    }

    internal void ClearInputs()
    {
        externalScrollOffset = null;
        query.Clear();
        if (scope != NotesScope.All)
            ChangeScope(NotesScope.All);
        editingPlanId = draftSubject = draftTask = null;
        ClearPlanFields();
        UpdatePlanActions();
        if (activePage == Page.Plan)
            RenderPlan();
        scroll.ScrollToTop();
    }

    internal void Reload()
    {
        externalScrollOffset = null;
        QueueReload(ReloadMode.All);
    }

    internal void RememberScrollForReturn()
    {
        externalScrollOffset = scroll.VerticalOffset;
    }

    private void KeepScrollDuringReturn(object sender, RequestBringIntoViewEventArgs args)
    {
        if (externalScrollOffset.HasValue)
            args.Handled = true;
    }

    internal void ReloadChangedNotes()
    {
        QueueReload(ReloadMode.Changes);
    }

    private async void QueueReload(ReloadMode mode)
    {
        if (mode > queuedRead)
            queuedRead = mode;
        if (activeRead != ReloadMode.None)
            return;
        bool redrawNotes = false;
        bool redrawPlan = false;
        try
        {
            while (queuedRead != ReloadMode.None)
            {
                activeRead = queuedRead;
                queuedRead = ReloadMode.None;
                bool full = activeRead == ReloadMode.All;
                if (full)
                {
                    SetFeedback("正在读取本机笔记…");
                    ReloadPlan();
                    redrawPlan = true;
                }
                var snapshot = library;
                ReloadMode request = activeRead;
                var next = await Task.Run(() =>
                {
                    if (request == ReloadMode.All)
                        return NotebookLibrary.Read();
                    if (request == ReloadMode.Notes)
                        return snapshot.Reread();
                    return snapshot.ReadChanges();
                });
                library = next;
                redrawNotes |= full || next != snapshot;
                if (full || next.FailedReads != snapshot.FailedReads)
                {
                    string planError = canEditPlan ? string.Empty : "无法读取学习计划。";
                    string notesError = next.FailedReads > 0 ? "有 " + next.FailedReads + " 个笔记文件或目录读取失败。" : string.Empty;
                    SetFeedback(planError + notesError);
                }
            }
        }
        finally
        {
            activeRead = ReloadMode.None;
            double offset = scroll.VerticalOffset;
            if (activePage == Page.Plan ? redrawPlan : redrawNotes)
            {
                RefreshPage();
                scroll.ScrollToVerticalOffset(offset);
            }
            else if (activePage == Page.Plan && redrawNotes)
                RefreshSubjectChoices();
            if (externalScrollOffset.HasValue)
            {
                double savedOffset = externalScrollOffset.Value;
                // Let WPF restore keyboard focus before applying the viewer's saved position.
                _ = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    if (externalScrollOffset == savedOffset)
                    {
                        scroll.ScrollToVerticalOffset(savedOffset);
                        externalScrollOffset = null;
                    }
                }));
            }
        }
    }

    private void ReloadPlan()
    {
        try
        {
            plan = planStore.Read();
            canEditPlan = true;
        }
        catch (Exception error) when (PlanError(error))
        {
            canEditPlan = false;
        }
    }

    private void SelectPage(Page page)
    {
        externalScrollOffset = null;
        activePage = page;
        UpdateReviewUndo();
        Page selectedTab = page == Page.Review ? Page.Progress : page;
        for (int index = 0; index < tabs.Length; index++)
            DragonPanel.SetChoice(tabs[index], index == (int)selectedTab);
        RefreshPage();
        scroll.ScrollToTop();
    }

    private void RefreshPage()
    {
        switch (activePage)
        {
            case Page.Progress:
                scroll.Content = MakeProgress();
                break;
            case Page.Review:
                scroll.Content = MakeReviewList();
                break;
            case Page.Plan:
                RenderPlan();
                scroll.Content = planView;
                break;
            default:
                RenderSearch();
                scroll.Content = searchView;
                break;
        }
    }

    private void ChangeScope(NotesScope value)
    {
        externalScrollOffset = null;
        if (scope != value)
            searchLimit = SearchBatchSize;
        scope = value;
        for (int index = 0; index < scopes.Length; index++)
            DragonPanel.SetChoice(scopes[index], index == (int)scope);
        RenderSearch();
    }

    private void RenderSearch()
    {
        results.Children.Clear();
        string text = query.Text.Trim();
        searchScopes.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (text.Length == 0)
        {
            var recent = library.Subjects().Take(3).ToList();
            results.Children.Add(Heading("近期学习科目"));
            foreach (var subject in recent)
            {
                string detail = subject.Notes + " 篇笔记 · 最近更新 " + subject.UpdatedUtc.ToLocalTime().ToString("M 月 d 日");
                results.Children.Add(PathRow(subject.Name, detail, subject.Folder));
            }
            if (recent.Count == 0 && activeRead != ReloadMode.All)
                results.Children.Add(DragonPanel.Tile(DragonPanel.Caption("保存课程笔记后，科目会显示在这里。")));
            return;
        }

        var matches = library.Search(text, scope).ToList();
        results.Children.Add(Heading(matches.Count + " 篇匹配笔记"));
        AppendSearchResults(matches, text, 0);
        if (matches.Count == 0 && activeRead != ReloadMode.All)
            results.Children.Add(DragonPanel.Tile(DragonPanel.Caption("试试其他关键词，或者扩大搜索范围。")));
    }

    private void AppendSearchResults(List<NotebookFile> matches, string text, int start)
    {
        int end = Math.Min(matches.Count, searchLimit);
        for (int index = start; index < end; index++)
        {
            var note = matches[index];
            string info = note.Scope == NotesScope.Work ? "工作 · " : "学习 · ";
            info += note.Subject;
            var edition = Edition.Match(note.Book ?? string.Empty);
            if (edition.Success)
                info += " · " + edition.Value;
            string preview = NotebookLibrary.Preview(note, text);
            var row = PathRow(note.Title, info, note.Path, preview);
            if (!string.IsNullOrWhiteSpace(note.Book))
                row.ToolTip = note.Book + Environment.NewLine + note.Path;
            results.Children.Add(row);
        }
        if (end < matches.Count)
        {
            var more = DragonPanel.Button("显示更多（还有 " + (matches.Count - end) + " 篇）", delegate(object sender, RoutedEventArgs args)
            {
                results.Children.Remove((Button)sender);
                searchLimit = end + SearchBatchSize;
                AppendSearchResults(matches, text, end);
                ((Button)results.Children[end + 1]).Focus();
            });
            results.Children.Add(more);
        }
    }

    private static TextBlock Heading(string title)
    {
        var label = DragonPanel.FieldLabel(title);
        label.Margin = new Thickness(3, 4, 0, 6);
        return label;
    }

    private Button PathRow(string title, string detail, string path, string preview = "", bool wrapDetail = false)
    {
        var line = new DockPanel();
        var arrow = DragonPanel.Caption("›");
        arrow.FontSize = 19;
        arrow.Margin = new Thickness(8, 0, 1, 0);
        arrow.VerticalAlignment = VerticalAlignment.Center;
        AddDocked(line, arrow, Dock.Right);
        var labels = new StackPanel();
        var heading = DragonPanel.Subtitle(title);
        labels.Children.Add(heading);
        var description = DragonPanel.Caption(detail);
        if (wrapDetail)
        {
            heading.TextWrapping = TextWrapping.Wrap;
            heading.TextTrimming = TextTrimming.None;
            description.TextWrapping = TextWrapping.Wrap;
            description.TextTrimming = TextTrimming.None;
        }
        labels.Children.Add(description);
        if (preview.Length > 0)
        {
            var summary = DragonPanel.Caption(preview);
            if (wrapDetail)
            {
                summary.TextWrapping = TextWrapping.Wrap;
                summary.TextTrimming = TextTrimming.None;
            }
            summary.Margin = new Thickness(0, 4, 0, 0);
            labels.Children.Add(summary);
        }
        line.Children.Add(labels);
        var button = DragonPanel.Button(string.Empty, delegate { openPath(path); });
        button.Content = line;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(11, 8, 11, 8);
        button.Margin = new Thickness(0, 0, 0, 6);
        button.ToolTip = path;
        AutomationProperties.SetName(button, title);
        return button;
    }

    private StackPanel MakeProgress()
    {
        var view = new StackPanel();
        view.RequestBringIntoView += KeepScrollDuringReturn;
        var subjects = library.Subjects().ToList();
        var summary = new UniformGrid { Columns = 3 };
        summary.Children.Add(Metric(subjects.Count.ToString(), "学习科目"));
        summary.Children.Add(Metric(subjects.Sum(subject => subject.Notes).ToString(), "归档笔记"));
        int pending = subjects.Sum(subject => subject.PendingReview);
        var review = DragonPanel.Button(string.Empty, delegate { SelectPage(Page.Review); });
        review.Content = Metric(pending.ToString(), "待复习 ›");
        review.Padding = new Thickness(4, 0, 4, 0);
        AutomationProperties.SetName(review, "待复习 " + pending + " 项，打开清单");
        summary.Children.Add(review);
        view.Children.Add(DragonPanel.Tile(summary, true));
        view.Children.Add(Heading("按科目查看"));

        var plans = plan.ToLookup(item => item.Subject, StringComparer.CurrentCultureIgnoreCase);
        var names = subjects.Select(subject => subject.Name).Concat(plans.Select(group => group.Key))
            .Distinct(StringComparer.CurrentCultureIgnoreCase);
        foreach (string name in names)
        {
            var subject = subjects.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.CurrentCultureIgnoreCase));
            var rows = new StackPanel();
            rows.Children.Add(DragonPanel.Subtitle(name));
            if (subject != null)
            {
                var note = subject.LatestStudyNote;
                string chapter = ChapterLabel(note);
                var latest = PathRow("最近学到", chapter, note.Path, wrapDetail: true);
                AutomationProperties.SetName(latest, "最近学到 " + chapter);
                latest.Margin = new Thickness(0, 6, 0, 6);
                rows.Children.Add(latest);
                rows.Children.Add(DragonPanel.Caption(subject.Notes + " 篇归档 · " + subject.PendingReview + " 条待复习"));
            }
            var goals = plans[name].ToList();
            if (goals.Count > 0)
            {
                int complete = goals.Count(item => item.Done);
                var detail = DragonPanel.Caption("计划完成 " + complete + " / " + goals.Count);
                detail.Margin = new Thickness(0, 6, 0, 3);
                rows.Children.Add(detail);
                var bar = new ProgressBar { Maximum = goals.Count, Value = complete, Height = 6 };
                DragonPanel.StyleProgress(bar);
                rows.Children.Add(bar);
            }
            view.Children.Add(DragonPanel.Tile(rows));
        }
        if (subjects.Count == 0 && plan.Count == 0 && activeRead != ReloadMode.All)
            view.Children.Add(DragonPanel.Tile(DragonPanel.Caption("这里会汇总课程笔记、待复习项和计划完成情况。")));
        return view;
    }

    private StackPanel MakeReviewList()
    {
        var view = new StackPanel();
        view.RequestBringIntoView += KeepScrollDuringReturn;
        var pendingNotes = library.Files.Where(note => note.PendingReviews.Count > 0)
            .OrderByDescending(note => note.UpdatedUtc).GroupBy(note => note.Subject, StringComparer.CurrentCultureIgnoreCase);
        int count = library.Files.Sum(note => note.PendingReviews.Count);
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        AddDocked(header, DragonPanel.Button("返回进度", delegate { SelectPage(Page.Progress); }), Dock.Right);
        var title = Heading("待复习 · " + count + " 项");
        title.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(title);
        view.Children.Add(header);

        foreach (var group in pendingNotes)
        {
            view.Children.Add(Heading(group.Key));
            foreach (var note in group)
            {
                string chapter = ChapterLabel(note);
                foreach (var entry in note.PendingReviews)
                {
                    string context = entry.Date.Length > 0 ? chapter + " · " + entry.Date : chapter;
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
                    var mark = DragonPanel.Button("标为已掌握", delegate { ChangeReviewStatus(note.Path, entry.SourceLine, entry.Topic, true); });
                    mark.Margin = new Thickness(6, 0, 0, 0);
                    mark.VerticalAlignment = VerticalAlignment.Center;
                    AutomationProperties.SetName(mark, "标为已掌握 " + entry.Topic);
                    AddDocked(row, mark, Dock.Right);
                    var original = PathRow(entry.Topic, context, note.Path, entry.Detail, wrapDetail: true);
                    original.Margin = new Thickness(0);
                    row.Children.Add(original);
                    view.Children.Add(row);
                }
            }
        }
        if (count == 0 && activeRead != ReloadMode.All)
            view.Children.Add(DragonPanel.Tile(DragonPanel.Caption("暂无待复习的知识点。")));
        return view;
    }

    private void UndoReviewStatus()
    {
        if (lastReviewUndo != null)
            ChangeReviewStatus(lastReviewUndo.Path, lastReviewUndo.Line, lastReviewUndo.Topic, false);
    }

    private async void ChangeReviewStatus(string path, string line, string topic, bool mastered)
    {
        if (savingReview)
            return;
        savingReview = true;
        UpdateReviewUndo();
        try
        {
            string updated = await Task.Run(() => ReviewRecords.SetMastered(path, line, mastered));
            lastReviewUndo = mastered ? new ReviewUndo { Path = path, Line = updated, Topic = topic } : null;
            SetFeedback(mastered ? string.Empty : "已恢复为待复习。");
        }
        catch (ReviewRecordChangedException)
        {
            SetFeedback("这条记录已变化或有重名，请查看刷新后的笔记。");
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is DecoderFallbackException)
        {
            SetFeedback("无法写入原笔记，请检查文件是否打开或为只读。");
        }
        finally
        {
            savingReview = false;
            UpdateReviewUndo();
            QueueReload(ReloadMode.Notes);
        }
    }

    private void UpdateReviewUndo()
    {
        undoRow.Visibility = activePage == Page.Review && lastReviewUndo != null ? Visibility.Visible : Visibility.Collapsed;
        undoButton.IsEnabled = lastReviewUndo != null && !savingReview;
        undoMessage.Text = lastReviewUndo == null ? string.Empty : "已标为已掌握 · " + lastReviewUndo.Topic;
    }

    private static string ChapterLabel(NotebookFile note)
    {
        return !string.IsNullOrWhiteSpace(note.Chapter) && note.Title.IndexOf(note.Chapter, StringComparison.OrdinalIgnoreCase) < 0
            ? note.Chapter + " · " + note.Title : note.Title;
    }

    private static StackPanel Metric(string number, string label)
    {
        var metric = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        var value = DragonPanel.Subtitle(number);
        value.FontSize = 23;
        value.HorizontalAlignment = HorizontalAlignment.Center;
        metric.Children.Add(value);
        metric.Children.Add(DragonPanel.Caption(label));
        return metric;
    }

    private void RenderPlan()
    {
        UpdatePlanActions();
        RefreshSubjectChoices();
        planRows.Children.Clear();
        planRows.Children.Add(Heading("已完成 " + plan.Count(item => item.Done) + " / " + plan.Count));
        foreach (var item in plan)
        {
            var row = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var edit = DragonPanel.Button("编辑", delegate { StartEditing(item); });
            edit.IsEnabled = canEditPlan && editingPlanId == null;
            AutomationProperties.SetName(edit, "编辑 " + item.Task);
            actions.Children.Add(edit);
            var remove = DragonPanel.Button("移除", delegate
            {
                var remaining = plan.Where(goal => goal.Id != item.Id).ToList();
                if (SavePlan(remaining))
                    RenderPlan();
            });
            remove.IsEnabled = canEditPlan && editingPlanId != item.Id;
            remove.Margin = new Thickness(4, 0, 0, 0);
            remove.ToolTip = "移除这项学习计划";
            actions.Children.Add(remove);
            AddDocked(row, actions, Dock.Right);

            var done = DragonPanel.Switch(item.Task, item.Done);
            done.IsEnabled = canEditPlan;
            AutomationProperties.SetName(done, "完成 " + item.Task);
            var description = new StackPanel();
            description.Children.Add(DragonPanel.Caption(item.Subject));
            var task = DragonPanel.Subtitle(item.Task);
            task.TextWrapping = TextWrapping.Wrap;
            task.TextTrimming = TextTrimming.None;
            description.Children.Add(task);
            done.Content = description;
            done.Click += delegate
            {
                var updated = plan.Select(goal => goal.Id != item.Id ? goal : new StudyPlanItem
                {
                    Id = item.Id, Subject = item.Subject, Task = item.Task, Done = done.IsChecked == true
                }).ToList();
                if (SavePlan(updated))
                    RenderPlan();
                else
                    done.IsChecked = item.Done;
            };
            row.Children.Add(done);
            planRows.Children.Add(DragonPanel.Tile(row));
        }
        if (plan.Count == 0)
            planRows.Children.Add(DragonPanel.Tile(DragonPanel.Caption("还没有学习计划。")));
    }

    private void UpdatePlanActions()
    {
        addPlan.IsEnabled = canEditPlan;
        addPlan.Content = editingPlanId == null ? "添加计划" : "保存修改";
        cancelEdit.Visibility = editingPlanId == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ToggleSubjectPicker()
    {
        subjectPicker.Visibility = subjectPicker.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        RefreshSubjectChoices();
    }

    private void RefreshSubjectChoices()
    {
        var names = library.Files.Where(note => note.Scope == NotesScope.Study).Select(note => note.Subject)
            .Concat(plan.Select(item => item.Subject)).Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToList();
        pickSubject.IsEnabled = names.Count > 0;
        if (subjectPicker.Visibility != Visibility.Visible)
            return;
        subjectChoices.Children.Clear();
        foreach (string name in names)
        {
            var choice = DragonPanel.Button(name, delegate
            {
                planSubject.Text = name;
                subjectPicker.Visibility = Visibility.Collapsed;
                planTask.Focus();
            });
            choice.Margin = new Thickness(0, 0, 0, 4);
            choice.HorizontalContentAlignment = HorizontalAlignment.Left;
            subjectChoices.Children.Add(choice);
        }
    }

    private void StartEditing(StudyPlanItem item)
    {
        draftSubject = planSubject.Text;
        draftTask = planTask.Text;
        editingPlanId = item.Id;
        subjectPicker.Visibility = Visibility.Collapsed;
        planSubject.Text = item.Subject;
        planTask.Text = item.Task;
        RenderPlan();
        scroll.ScrollToTop();
        planTask.Focus();
    }

    private void FinishEditing()
    {
        editingPlanId = null;
        subjectPicker.Visibility = Visibility.Collapsed;
        planSubject.Text = draftSubject ?? string.Empty;
        planTask.Text = draftTask ?? string.Empty;
        draftSubject = draftTask = null;
        RenderPlan();
        planSubject.Focus();
    }

    private void SavePlanForm()
    {
        if (!canEditPlan)
            return;
        string subject = planSubject.Text.Trim();
        string task = planTask.Text.Trim();
        if (subject.Length == 0 || task.Length == 0)
        {
            SetFeedback("请填写科目和下一步计划。");
            return;
        }
        if (editingPlanId != null)
        {
            if (!plan.Any(item => item.Id == editingPlanId))
            {
                SetFeedback("这项计划已被移除。可以取消编辑后添加为新计划。");
                return;
            }
            var updated = plan.Select(item => item.Id == editingPlanId
                ? new StudyPlanItem { Id = item.Id, Subject = subject, Task = task, Done = item.Done } : item).ToList();
            if (SavePlan(updated))
                FinishEditing();
            return;
        }
        var next = new List<StudyPlanItem>(plan);
        next.Insert(0, new StudyPlanItem { Id = Guid.NewGuid().ToString("N"), Subject = subject, Task = task });
        if (!SavePlan(next))
            return;
        ClearPlanFields();
        planSubject.Focus();
        RenderPlan();
    }

    private void ClearPlanFields()
    {
        subjectPicker.Visibility = Visibility.Collapsed;
        planSubject.Clear();
        planTask.Clear();
    }

    private bool SavePlan(List<StudyPlanItem> next)
    {
        try
        {
            planStore.Save(next);
            plan = next;
            SetFeedback(string.Empty);
            return true;
        }
        catch (Exception error) when (PlanError(error))
        {
            SetFeedback("学习计划保存失败，请重试。");
            return false;
        }
    }

    private static bool PlanError(Exception error)
    {
        return error is IOException || error is UnauthorizedAccessException || error is ArgumentException ||
            error is InvalidDataException || error is InvalidOperationException;
    }
}
