using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Windows;

internal sealed class ActivitySnapshot
{
    internal string TurnId;
    internal string Title = "Codex 任务";
    internal string Stage = "正在处理";
    internal int Completed;
    internal int Total;
    internal DateTimeOffset Start;
    internal DateTimeOffset End;
    internal bool Finished;
    internal bool Interrupted;
    internal bool WaitingForResult;
    internal ActivitySource Source = ActivitySource.Codex;
    internal TaskInteraction Interaction;
    internal Rect InteractionControls = Rect.Empty;
    internal string Confirmation;
    internal string Result;

    internal TaskInteraction PendingInteraction
    {
        get { return Interaction == TaskInteraction.None && !string.IsNullOrEmpty(Confirmation) ? TaskInteraction.Answer : Interaction; }
    }
    internal bool WaitingForConfirmation { get { return PendingInteraction != TaskInteraction.None; } }
    internal bool IsWork { get { return Source == ActivitySource.Work; } }

    internal ActivitySnapshot CopyWithInteraction(DesktopPrompt prompt)
    {
        var view = (ActivitySnapshot)MemberwiseClone();
        view.Interaction = prompt.Kind;
        view.InteractionControls = prompt.Controls;
        if (prompt.Kind != PendingInteraction)
            view.Confirmation = null;
        return view;
    }

    internal TimeSpan ElapsedAt(DateTimeOffset now)
    {
        DateTimeOffset until = Finished || Interrupted ? End : now;
        return Start != default(DateTimeOffset) && until > Start ? until - Start : TimeSpan.Zero;
    }

    internal bool ShowAt(DateTimeOffset now)
    {
        if (Start == default(DateTimeOffset))
            return false;
        return Finished || Interrupted ? now - End <= TimeSpan.FromSeconds(24) : true;
    }
}

internal sealed class ActivityFeed
{
    private readonly DateTimeOffset started = DateTimeOffset.UtcNow;
    private DateTimeOffset newestTaskStart;
    private string lastCompletionTurn;
    private string dismissedTurn;
    internal ActivitySnapshot Latest { get; private set; }
    internal ActivitySnapshot Completion { get; private set; }

    internal void Accept(ActivitySnapshot snapshot)
    {
        if (snapshot != null && snapshot.Finished && dismissedTurn != null && snapshot.TurnId == dismissedTurn)
            return;
        if (snapshot != null && snapshot.Start < newestTaskStart)
            return;
        Latest = snapshot;
        if (snapshot == null)
            return;
        if (snapshot.Start > newestTaskStart)
        {
            newestTaskStart = snapshot.Start;
            Completion = null;
        }
        if (snapshot.Finished && snapshot.End >= started && !string.IsNullOrEmpty(snapshot.Result) &&
            !string.IsNullOrEmpty(snapshot.TurnId) && snapshot.TurnId != lastCompletionTurn)
        {
            lastCompletionTurn = snapshot.TurnId;
            Completion = snapshot;
        }
    }

    internal void DismissCompletion()
    {
        if (Completion != null)
            dismissedTurn = Completion.TurnId;
        else if (Latest != null && Latest.Finished)
            dismissedTurn = Latest.TurnId;
        if (Latest != null && Latest.Finished && Latest.TurnId == dismissedTurn)
            Latest = null;
        Completion = null;
    }
}

internal sealed class CodexActivity
{
    private const int MaximumBytes = 1024 * 1024 * 3;
    private readonly string home;
    private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = MaximumBytes };
    private readonly Dictionary<string, bool> desktopSessions = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CachedLog> parsedLogs = new Dictionary<string, CachedLog>(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> sessionPaths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    internal struct WindowSample
    {
        internal string SessionId;
        internal ActivitySnapshot Snapshot;
    }

    private sealed class CachedLog
    {
        internal DateTime LastWrite;
        internal long Length;
        internal DateTimeOffset LastEvent;
        internal ActivitySnapshot Snapshot;
    }

    private sealed class PendingQuestion
    {
        internal string Tool;
        internal string Call;
        internal int Index;
        internal string Prompt;
    }

    internal CodexActivity()
    {
        home = Environment.GetEnvironmentVariable("CODEX_HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    }

    internal WindowSample Read(string conversationTitle)
    {
        if (string.IsNullOrWhiteSpace(conversationTitle))
            return default(WindowSample);
        var sample = new WindowSample();
        try
        {
            // The visible document title identifies the selected Codex conversation only if it is unique.
            string match = null;
            foreach (var entry in CodexUsage.ReadThreadTitles(home))
            {
                if (!string.Equals(entry.Value, conversationTitle, StringComparison.Ordinal))
                    continue;
                if (match != null)
                    return sample;
                match = entry.Key;
            }
            Guid id;
            if (!Guid.TryParse(match, out id))
                return sample;
            sample.SessionId = id.ToString("D");
            string path;
            if (!sessionPaths.TryGetValue(sample.SessionId, out path) || !File.Exists(path))
            {
                var folder = new DirectoryInfo(Path.Combine(home, "sessions"));
                var file = folder.Exists ? folder.EnumerateFiles("rollout-*-" + sample.SessionId + ".jsonl", SearchOption.AllDirectories)
                    .OrderByDescending(candidate => candidate.LastWriteTimeUtc).FirstOrDefault() : null;
                if (file == null)
                    return sample;
                path = file.FullName;
                sessionPaths[sample.SessionId] = path;
            }

            if (!IsDesktopUserSession(path))
                return sample;
            var selected = new FileInfo(path);
            DateTimeOffset now = DateTimeOffset.UtcNow;
            CachedLog cached;
            parsedLogs.TryGetValue(path, out cached);
            if (cached == null || selected.LastWriteTimeUtc != cached.LastWrite || selected.Length != cached.Length)
            {
                cached = new CachedLog { LastWrite = selected.LastWriteTimeUtc, Length = selected.Length };
                cached.Snapshot = ReadFile(path, out cached.LastEvent);
                parsedLogs[path] = cached;
            }
            if (cached.Snapshot == null)
                return sample;

            // An open log can grow while Windows still reports its previous write time.
            DateTimeOffset latest = cached.LastEvent > cached.LastWrite ? cached.LastEvent : cached.LastWrite;
            if (!cached.Snapshot.WaitingForConfirmation && now - latest >= TimeSpan.FromMinutes(30))
                return sample;
            // A window may return to a finished turn after the brief manual-status period.
            if (cached.Snapshot.Finished || cached.Snapshot.ShowAt(now))
                sample.Snapshot = cached.Snapshot;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return sample;
    }

    private static FileStream OpenLog(string file)
    {
        return new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
    }

    private bool IsDesktopUserSession(string file)
    {
        bool candidate;
        if (desktopSessions.TryGetValue(file, out candidate))
            return candidate;

        using (var reader = new StreamReader(OpenLog(file)))
        {
            string first = reader.ReadLine();
            var row = Parse(first);
            var payload = AsDictionary(Value(row, "payload"));
            if (payload == null)
                return false;
            string source = Text(payload, "thread_source");
            candidate = Text(row, "type") == "session_meta" &&
                Text(payload, "originator") == "Codex Desktop" &&
                (source == "user" || (source.Length == 0 && Text(payload, "source") == "vscode"));
            desktopSessions[file] = candidate;
            return candidate;
        }
    }

    private ActivitySnapshot ReadFile(string file, out DateTimeOffset lastEvent)
    {
        using (var stream = OpenLog(file))
        {
            bool partial = stream.Length > MaximumBytes;
            if (partial)
                stream.Seek(-MaximumBytes, SeekOrigin.End);
            using (var reader = new StreamReader(stream))
            {
                if (partial)
                    reader.ReadLine();
                return ReadEvents(reader, out lastEvent);
            }
        }
    }

    internal ActivitySnapshot ReadEvents(TextReader source, out DateTimeOffset lastEvent)
    {
        ActivitySnapshot snapshot = null;
        string turnId = null;
        string finalAnswer = null;
        var pending = new List<PendingQuestion>();
        string previousRecord = null;
        string latestRecord = null;
        string line;
        while ((line = source.ReadLine()) != null)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                previousRecord = latestRecord;
                latestRecord = line;
            }
            if (line.IndexOf("\"task_started\"", StringComparison.Ordinal) < 0 &&
                line.IndexOf("\"task_complete\"", StringComparison.Ordinal) < 0 &&
                line.IndexOf("\"turn_aborted\"", StringComparison.Ordinal) < 0 &&
                line.IndexOf("\"UserMessage\"", StringComparison.Ordinal) < 0 &&
                line.IndexOf("\"AgentMessage\"", StringComparison.Ordinal) < 0 &&
                line.IndexOf("\"CommandExecution\"", StringComparison.Ordinal) < 0 &&
                line.IndexOf("\"McpToolCall\"", StringComparison.Ordinal) < 0 &&
                line.IndexOf("request_user_input", StringComparison.Ordinal) < 0 &&
                (pending.Count == 0 || line.IndexOf("\"function_call_output\"", StringComparison.Ordinal) < 0) &&
                line.IndexOf("update_plan", StringComparison.Ordinal) < 0)
                continue;

            var row = Parse(line);
            var payload = AsDictionary(Value(row, "payload"));
            if (payload == null)
                continue;
            string recordType = Text(row, "type");
            string type = Text(payload, "type");
            if (recordType == "event_msg")
            {
                if (type == "task_started")
                {
                    turnId = Text(payload, "turn_id");
                    finalAnswer = null;
                    pending.Clear();
                    snapshot = new ActivitySnapshot { Start = Timestamp(row), TurnId = turnId };
                }
                else if (snapshot != null && (type == "task_complete" || type == "turn_aborted") &&
                    Text(payload, "turn_id") == turnId)
                {
                    snapshot.End = Timestamp(row);
                    snapshot.Finished = type == "task_complete";
                    snapshot.Interrupted = type == "turn_aborted";
                    if (snapshot.Finished)
                    {
                        string answer = Text(payload, "last_agent_message");
                        snapshot.Result = CompletionResult(string.IsNullOrWhiteSpace(answer) ? finalAnswer : answer);
                    }
                    pending.Clear();
                }
                else if (type == "item_completed" || type == "item_started")
                {
                    var item = AsDictionary(Value(payload, "item"));
                    string itemType = Text(item, "type");
                    if (itemType == "UserMessage" && type == "item_completed")
                        ResolveQuestionReplies(Value(item, "content"), pending);
                    else if (snapshot != null && !snapshot.Finished && !snapshot.Interrupted &&
                        Text(payload, "turn_id") == turnId)
                    {
                        if (itemType == "CommandExecution")
                            snapshot.Stage = "正在执行";
                        else if (itemType == "McpToolCall")
                        {
                            if (Text(item, "server") == "codex_app" && Text(item, "tool") == "update_running_summary")
                            {
                                if (type == "item_completed")
                                {
                                    string heading = RunningHeading(item);
                                    if (heading != null)
                                        snapshot.Title = heading;
                                }
                            }
                            else
                                snapshot.Stage = "正在处理";
                        }
                        else if (itemType == "AgentMessage")
                        {
                            snapshot.Stage = "正在整理";
                            if (type == "item_completed" && Text(item, "phase") == "final_answer")
                                finalAnswer = VisibleAnswer(item);
                        }
                    }
                }
            }
            else if (snapshot != null && !snapshot.Finished && !snapshot.Interrupted && recordType == "response_item")
            {
                var metadata = AsDictionary(Value(payload, "internal_chat_message_metadata_passthrough"));
                string eventTurn = Text(metadata, "turn_id");
                if (eventTurn.Length > 0 && eventTurn != turnId)
                    continue;

                string name = Text(payload, "name");
                string call = Text(payload, "call_id");
                if (type == "function_call" && (name == "request_user_input" || name == "request_user_input_async"))
                    AddQuestions(payload, name, call, pending);
                else if (type == "function_call_output" && pending.Count > 0)
                {
                    var matching = pending.FirstOrDefault(question => question.Call == call);
                    if (matching != null)
                    {
                        object output = Value(payload, "output");
                        var acknowledgement = AsDictionary(output) ?? Parse(output as string);
                        if (matching.Tool == "request_user_input" || object.Equals(Value(acknowledgement, "accepted"), false))
                            pending.RemoveAll(question => question.Call == call);
                    }
                }
                else if (type == "function_call" && name == "update_plan")
                {
                    var plan = Value(Parse(Text(payload, "arguments")), "plan") as IList;
                    if (plan != null)
                    {
                        snapshot.Total = plan.Count;
                        snapshot.Completed = plan.Cast<object>().Count(item => Text(AsDictionary(item), "status") == "completed");
                    }
                }
            }
        }
        if (snapshot != null && pending.Count > 0)
            snapshot.Confirmation = pending[0].Prompt;
        lastEvent = Timestamp(Parse(latestRecord));
        // The last line can still be in the middle of a write.
        if (lastEvent == default(DateTimeOffset))
            lastEvent = Timestamp(Parse(previousRecord));
        return snapshot;
    }

    private static string VisibleAnswer(Dictionary<string, object> item)
    {
        var parts = Value(item, "content") as IList;
        if (parts == null)
            return null;
        return string.Join("\n", parts.Cast<object>()
            .Select(part => Text(AsDictionary(part), "text")).Where(text => text.Length > 0));
    }

    private static string CompletionResult(string answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return null;

        bool fenced = false;
        foreach (string line in answer.Split('\n'))
        {
            string text = line.Trim();
            if (text.StartsWith("```", StringComparison.Ordinal) || text.StartsWith("~~~", StringComparison.Ordinal))
            {
                fenced = !fenced;
                continue;
            }
            if (fenced || text.StartsWith("::", StringComparison.Ordinal) || text.StartsWith("|", StringComparison.Ordinal))
                continue;
            if (Regex.IsMatch(text, @"^#{1,6}\s"))
                continue;

            text = Regex.Replace(text, @"!\[[^\]]*\]\([^)]+\)", string.Empty);
            text = Regex.Replace(text, @"\[([^\]]+)\]\((?:<[^>]+>|[^)]+)\)", "$1");
            text = Regex.Replace(text, @"^(?:[-+*]\s+|\d+[.)]\s+|>\s*)+", string.Empty);
            text = Regex.Replace(text, @"\*{1,3}|__|`|<[^>]+>|https?://\S+", string.Empty);
            foreach (string part in Regex.Split(text, @"(?<=[。！？!?])\s*|(?<=\.)\s+"))
            {
                string sentence = Regex.Replace(part.Trim(), @"^主人[，,、：:\s]+", string.Empty).Trim();
                if (!Regex.IsMatch(sentence, @"[\p{L}\p{N}]") ||
                    Regex.IsMatch(sentence, @"^(好[的呀啊吧]?|明白了?|收到|知道了?|试过了|改好了|完成了|搞定了|好了)([，,]\s*主人)?[。！？.!?]*$"))
                    continue;
                return sentence;
            }
        }
        return null;
    }

    private string RunningHeading(Dictionary<string, object> item)
    {
        var result = AsDictionary(Value(item, "result"));
        if (Text(item, "status") != "completed" || object.Equals(Value(result, "isError"), true))
            return null;

        object arguments = Value(item, "arguments");
        var labels = Value(AsDictionary(arguments) ?? Parse(arguments as string), "labels") as IList;
        if (labels == null || (labels.Count != 2 && labels.Count != 3))
            return null;

        string heading = (labels[0] as string ?? string.Empty).Trim();
        if (heading.Length == 0)
            return null;

        // Three labels hold the running and completed verbs followed by their shared subject.
        string subject = labels.Count == 3 ? (labels[2] as string ?? string.Empty).Trim() : string.Empty;
        return subject.Length > 0 ? heading + " " + subject : heading;
    }

    private void AddQuestions(Dictionary<string, object> payload, string tool, string call, List<PendingQuestion> pending)
    {
        var questions = Value(Parse(Text(payload, "arguments")), "questions") as IList;
        if (questions == null || call.Length == 0 || pending.Any(question => question.Call == call))
            return;
        for (int index = 0; index < questions.Count; index++)
        {
            var question = AsDictionary(questions[index]);
            string prompt = Text(question, tool == "request_user_input_async" ? "title" : "question");
            prompt = Regex.Replace(prompt, @"\s+", " ").Trim();
            if (prompt.Length > 0)
                pending.Add(new PendingQuestion { Tool = tool, Call = call, Index = index, Prompt = prompt });
        }
    }

    private void ResolveQuestionReplies(object content, List<PendingQuestion> pending)
    {
        var blocks = content as IList;
        if (blocks == null || pending.Count == 0)
            return;
        const string opening = "<send_user_message_question_reply>";
        const string closing = "</send_user_message_question_reply>";
        foreach (object block in blocks)
        {
            string text = Text(AsDictionary(block), "text").Trim();
            if (!text.StartsWith(opening, StringComparison.Ordinal) || !text.EndsWith(closing, StringComparison.Ordinal))
                continue;
            object reply = ParseValue(text.Substring(opening.Length, text.Length - opening.Length - closing.Length));
            var answers = reply as IList;
            if (answers == null)
                ResolveQuestionReply(reply, pending);
            else
                foreach (object answer in answers)
                    ResolveQuestionReply(answer, pending);
        }
    }

    private void ResolveQuestionReply(object reply, List<PendingQuestion> pending)
    {
        var parts = ParseValue(Text(AsDictionary(reply), "questionItemId")) as IList;
        if (parts != null && parts.Count == 3 && parts[2] is int)
            pending.RemoveAll(question => question.Tool == parts[0] as string &&
                question.Call == parts[1] as string && question.Index == (int)parts[2]);
    }

    private Dictionary<string, object> Parse(string line)
    {
        return ParseValue(line) as Dictionary<string, object>;
    }

    private object ParseValue(string line)
    {
        if (string.IsNullOrEmpty(line) || line.Length > MaximumBytes)
            return null;
        try { return json.DeserializeObject(line); }
        catch (ArgumentException) { return null; }
        catch (InvalidOperationException) { return null; }
    }

    private static DateTimeOffset Timestamp(Dictionary<string, object> row)
    {
        DateTimeOffset timestamp;
        return DateTimeOffset.TryParse(Text(row, "timestamp"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out timestamp) ? timestamp : default(DateTimeOffset);
    }

    private static Dictionary<string, object> AsDictionary(object value)
    {
        return value as Dictionary<string, object>;
    }

    private static object Value(Dictionary<string, object> row, string key)
    {
        object result;
        return row != null && row.TryGetValue(key, out result) ? result : null;
    }

    private static string Text(Dictionary<string, object> row, string key)
    {
        return Value(row, key) as string ?? string.Empty;
    }
}
