using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

internal enum NotesScope { All, Study, Work }

internal sealed class NotebookFile
{
    internal string Path;
    internal string Folder;
    internal string Subject;
    internal string Title;
    internal string Chapter;
    internal char ChapterUnit;
    internal int ChapterNumber;
    internal string Book;
    internal string Edition;
    internal string Body;
    internal string SearchTitle;
    internal string SearchBody;
    internal DateTime UpdatedUtc;
    internal DateTime ArchivedUtc;
    internal DateTime? StudiedOn;
    internal DateTime StudyDate => StudiedOn ?? ArchivedUtc.ToLocalTime().Date;
    internal long Length;
    internal IReadOnlyList<ReviewRecord> PendingReviews = Array.Empty<ReviewRecord>();
    internal NotesScope Scope;
}

internal sealed class NotebookSubject
{
    internal string Name;
    internal string Folder;
    internal DateTime UpdatedUtc;
    internal int Notes;
    internal int PendingReview;
    internal NotebookFile LatestStudyNote;
}

internal sealed class NotebookLibrary
{
    private static readonly string NotesRoot = ResolveNotesRoot();
    internal static readonly string StudyFolder = Path.Combine(NotesRoot, "学习笔记");
    internal static readonly string WorkFolder = Path.Combine(NotesRoot, "Codex工作笔记");
    private static readonly Regex ChapterOrder = new Regex(@"第\s*([0-9]+|[零〇一二两三四五六七八九十百千]{1,8})\s*([章课节])", RegexOptions.CultureInvariant);
    private static readonly string[] StudyDateFormats = { "yyyy-M-d", "yyyy/M/d", "yyyy年M月d日" };
    private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
    internal readonly List<NotebookFile> Files = new List<NotebookFile>();
    internal int FailedReads;
    private readonly string studyFolder;
    private readonly string workFolder;

    internal NotebookLibrary() : this(StudyFolder, WorkFolder) { }

    private NotebookLibrary(string study, string work)
    {
        studyFolder = study;
        workFolder = work;
    }

    internal static NotebookLibrary Read(string study = null, string work = null)
    {
        study = study ?? StudyFolder;
        work = work ?? WorkFolder;
        var library = new NotebookLibrary(study, work);
        library.ReadFolder(study, NotesScope.Study, null);
        library.ReadFolder(work, NotesScope.Work, null);
        return library;
    }

    internal static void CreateDefaultFolders()
    {
        Directory.CreateDirectory(StudyFolder);
        Directory.CreateDirectory(WorkFolder);
    }

    private static string ResolveNotesRoot()
    {
        string custom = Environment.GetEnvironmentVariable("DRAGON_NOTES_ROOT");
        if (!string.IsNullOrWhiteSpace(custom))
            return Path.GetFullPath(custom.Trim());
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "DragonNotes");
    }

    internal NotebookLibrary ReadChanges()
    {
        var previous = Files.ToLookup(note => note.Path, StringComparer.OrdinalIgnoreCase);
        var next = new NotebookLibrary(studyFolder, workFolder);
        next.ReadFolder(studyFolder, NotesScope.Study, previous);
        next.ReadFolder(workFolder, NotesScope.Work, previous);
        return FailedReads == next.FailedReads && Files.SequenceEqual(next.Files) ? this : next;
    }

    internal NotebookLibrary Reread()
    {
        return Read(studyFolder, workFolder);
    }

    private void ReadFolder(string root, NotesScope scope, ILookup<string, NotebookFile> previous)
    {
        root = Path.GetFullPath(root);
        var folders = new Stack<DirectoryInfo>();
        folders.Push(new DirectoryInfo(root));
        while (folders.Count > 0)
        {
            var folder = folders.Pop();
            try
            {
                if (!folder.Exists)
                {
                    FailedReads++;
                    continue;
                }
                if ((folder.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue;
                foreach (var child in folder.GetDirectories())
                    folders.Push(child);
                foreach (var file in folder.GetFiles("*.md"))
                {
                    if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    try
                    {
                        var archivedUtc = file.CreationTimeUtc < file.LastWriteTimeUtc ? file.CreationTimeUtc : file.LastWriteTimeUtc;
                        var cached = previous?[file.FullName].FirstOrDefault(note => note.Scope == scope);
                        if (cached != null && cached.UpdatedUtc == file.LastWriteTimeUtc && cached.ArchivedUtc == archivedUtc && cached.Length == file.Length)
                            Files.Add(cached);
                        else
                            Files.Add(ReadNote(file, root, scope, archivedUtc));
                    }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is DecoderFallbackException)
                    {
                        FailedReads++;
                    }
                }
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                FailedReads++;
            }
        }
    }

    private static NotebookFile ReadNote(FileInfo file, string root, NotesScope scope, DateTime archivedUtc)
    {
        var relative = file.FullName.Substring(root.TrimEnd(Path.DirectorySeparatorChar).Length + 1);
        int divider = relative.IndexOf(Path.DirectorySeparatorChar);
        string subjectFolder = divider >= 0 ? Path.Combine(root, relative.Substring(0, divider)) : root;
        string defaultTitle = scope == NotesScope.Study ? "未归类学习笔记" : "未归类工作笔记";
        var note = new NotebookFile
        {
            Path = file.FullName, Folder = subjectFolder, Subject = divider >= 0 ? relative.Substring(0, divider) : defaultTitle,
            Title = Path.GetFileNameWithoutExtension(file.Name), Scope = scope, UpdatedUtc = file.LastWriteTimeUtc,
            ArchivedUtc = archivedUtc, Length = file.Length, Body = File.ReadAllText(file.FullName, Utf8)
        };
        foreach (string raw in note.Body.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("## ") || line.StartsWith("```") || line.StartsWith("~~~"))
                break;
            if (line.StartsWith("# "))
                note.Title = line.Substring(2).Trim();
            int split = line.IndexOfAny(new[] { '：', ':' });
            if (split <= 0)
                continue;
            string value = line.Substring(split + 1).Trim();
            string key = line.Substring(0, split).Trim();
            if (value.Length == 0)
                continue;
            if (key == "科目" || key == "课程" || key == "项目")
                note.Subject = value;
            if (key == "教材" || key == "参考教材")
                note.Book = value;
            if (scope == NotesScope.Study)
            {
                if (key == "章节" || key == "课次")
                    note.Chapter = value;
                if (key == "版次")
                    note.Edition = value;
                DateTime date;
                if ((key == "学习日期" || (!note.StudiedOn.HasValue && (key == "整理日期" || key == "日期"))) &&
                    DateTime.TryParseExact(value, StudyDateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                    note.StudiedOn = date;
            }
        }
        if (scope == NotesScope.Study)
        {
            ReadChapterOrder(note, file.Name);
            note.PendingReviews = ReviewRecords.Read(note.Body).Where(record => record.Status == ReviewRecords.Pending).ToArray();
        }
        note.SearchTitle = NormalizeForSearch(note.Title + " " + note.Subject + " " + Path.GetFileNameWithoutExtension(file.Name));
        note.SearchBody = NormalizeForSearch(note.Body);
        return note;
    }

    private static void ReadChapterOrder(NotebookFile note, string fileName)
    {
        foreach (string text in new[] { note.Chapter, note.Title, fileName })
        {
            var match = ChapterOrder.Match((text ?? string.Empty).Normalize(NormalizationForm.FormKC));
            if (!match.Success)
                continue;
            string value = match.Groups[1].Value;
            int number;
            if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number))
            {
                if (value[0] >= '0' && value[0] <= '9')
                    continue;
                int total = 0;
                int digits = 0;
                foreach (char digit in value.Replace('〇', '零').Replace('两', '二'))
                {
                    int place = " 十百千".IndexOf(digit);
                    if (place > 0)
                    {
                        total += Math.Max(digits, 1) * (place == 1 ? 10 : place == 2 ? 100 : 1000);
                        digits = 0;
                    }
                    else
                        digits = digits * 10 + "零一二三四五六七八九".IndexOf(digit);
                }
                number = total + digits;
            }
            note.ChapterUnit = match.Groups[2].Value[0];
            note.ChapterNumber = number;
            return;
        }
    }

    private static NotebookFile LatestStudyNote(IEnumerable<NotebookFile> notes)
    {
        var recent = notes.OrderByDescending(note => note.StudyDate).ThenByDescending(note => note.ArchivedUtc)
            .ThenBy(note => note.Path, StringComparer.OrdinalIgnoreCase).First();
        if (recent.ChapterUnit == '\0')
            return recent;

        // Chapter numbers are comparable within one textbook, edition, and unit.
        return notes.Where(note => note.StudyDate == recent.StudyDate && note.ChapterUnit == recent.ChapterUnit &&
                string.Equals(note.Book, recent.Book, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(note.Edition, recent.Edition, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(note => note.ChapterNumber).ThenByDescending(note => note.ArchivedUtc)
            .ThenBy(note => note.Path, StringComparer.OrdinalIgnoreCase).First();
    }

    internal IEnumerable<NotebookSubject> Subjects()
    {
        return Files.Where(file => file.Scope == NotesScope.Study)
            .GroupBy(file => file.Subject, StringComparer.CurrentCultureIgnoreCase)
            .Select(group =>
            {
                var latestUpdate = group.OrderByDescending(file => file.UpdatedUtc).First();
                return new NotebookSubject
                {
                    Name = group.Key, Folder = latestUpdate.Folder, UpdatedUtc = latestUpdate.UpdatedUtc,
                    Notes = group.Count(), PendingReview = group.Sum(file => file.PendingReviews.Count), LatestStudyNote = LatestStudyNote(group)
                };
            })
            .OrderByDescending(subject => subject.UpdatedUtc).ThenBy(subject => subject.Name);
    }

    internal IEnumerable<NotebookFile> Search(string query, NotesScope scope)
    {
        string[] words = SearchWords(query);
        return Files.Where(file => scope == NotesScope.All || file.Scope == scope)
            .Where(file => words.All(word => Has(file.SearchTitle, word) || Has(file.SearchBody, word)))
            .OrderByDescending(file => words.Count(word => Has(file.SearchTitle, word)))
            .ThenByDescending(file => file.UpdatedUtc).ThenBy(file => file.Path, StringComparer.OrdinalIgnoreCase);
    }

    internal static string Preview(NotebookFile file, string query)
    {
        var words = SearchWords(query);
        string match = file.Body.Split('\n').Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith("#"))
            .Select(line => new { Line = line, Key = NormalizeForSearch(line) })
            .Select(item => new { item.Line, Hits = words.Count(word => Has(item.Key, word)) })
            .Where(item => item.Hits > 0).OrderByDescending(item => item.Hits)
            .Select(item => item.Line).FirstOrDefault() ?? file.Book ?? string.Empty;
        return match.TrimStart('-', '|', ' ').Replace("**", string.Empty).Replace("`", string.Empty)
            .Replace("$", string.Empty).Replace(@"\to", " → ");
    }

    private static string[] SearchWords(string query)
    {
        return NormalizeForSearch(query).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
    }

    private static string NormalizeForSearch(string text)
    {
        try { return text.IsNormalized(NormalizationForm.FormKC) ? text : text.Normalize(NormalizationForm.FormKC); }
        catch (ArgumentException) { return text; }
    }

    private static bool Has(string text, string word)
    {
        return text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
    }
}

internal sealed class StudyPlanItem
{
    public string Id { get; set; }
    public string Subject { get; set; }
    public string Task { get; set; }
    public bool Done { get; set; }
}

internal sealed class StudyPlanStore
{
    private readonly string path;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer();

    internal StudyPlanStore(string path)
    {
        this.path = path;
    }

    internal List<StudyPlanItem> Read()
    {
        try
        {
            var items = json.Deserialize<List<StudyPlanItem>>(File.ReadAllText(path, Encoding.UTF8));
            if (items == null || items.Any(item => item == null || string.IsNullOrWhiteSpace(item.Id) ||
                string.IsNullOrWhiteSpace(item.Subject) || string.IsNullOrWhiteSpace(item.Task)) ||
                items.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count() != items.Count)
                throw new InvalidDataException("学习计划文件的内容有误。");
            return items;
        }
        catch (FileNotFoundException) { return new List<StudyPlanItem>(); }
        catch (DirectoryNotFoundException) { return new List<StudyPlanItem>(); }
    }

    internal void Save(List<StudyPlanItem> items)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, json.Serialize(items), new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(temp, path, null);
            else
                File.Move(temp, path);
        }
        finally
        {
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
