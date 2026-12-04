using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

internal sealed class ReviewRecord
{
    internal string Topic;
    internal string Date;
    internal string Detail;
    internal string Status;
    internal string SourceLine;
    internal int StatusOffset;
    internal int StatusInLine;
}

internal sealed class ReviewRecordChangedException : IOException { }

internal static class ReviewRecords
{
    internal const string Pending = "待复习";
    internal const string Mastered = "已掌握";
    private static readonly Regex Entry = new Regex(
        @"^[-*+]\s+\*\*(?<status>待复习|已掌握)\s*·\s*(?<topic>.+?)\s*\*\*\s*(?:[(（](?<date>[\d年月日/\-]+)[)）]\s*)?[。.:：]?\s*(?<detail>.*)$",
        RegexOptions.CultureInvariant);
    private static readonly Regex Section = new Regex(@"^#{1,2}(?:\s|$)", RegexOptions.CultureInvariant);
    private static readonly Regex ReviewHeading = new Regex(@"^##\s+复习记录(?:\s+#+)?$", RegexOptions.CultureInvariant);
    private static readonly Regex Fence = new Regex(@"^(?<marker>\x60{3,}|~{3,})(?<rest>.*)$", RegexOptions.CultureInvariant);

    internal static IEnumerable<ReviewRecord> Read(string body)
    {
        int lineOffset = 0;
        bool inReview = false;
        string fence = null;
        foreach (string raw in body.Split('\n'))
        {
            int start = lineOffset;
            lineOffset += raw.Length + 1;
            string line = raw.Trim();
            var delimiter = Fence.Match(line);
            if (delimiter.Success)
            {
                string marker = delimiter.Groups["marker"].Value;
                if (fence == null)
                    fence = marker;
                else if (marker.StartsWith(fence, StringComparison.Ordinal) && delimiter.Groups["rest"].Length == 0)
                    fence = null;
                continue;
            }
            if (fence != null)
                continue;
            if (Section.IsMatch(line))
                inReview = ReviewHeading.IsMatch(line);
            if (!inReview)
                continue;

            var match = Entry.Match(line);
            if (!match.Success)
                continue;
            var status = match.Groups["status"];
            yield return new ReviewRecord
            {
                Topic = match.Groups["topic"].Value.Trim(), Date = match.Groups["date"].Value,
                Detail = match.Groups["detail"].Value.Trim(), Status = status.Value, SourceLine = line,
                StatusOffset = start + raw.IndexOf(line, StringComparison.Ordinal) + status.Index, StatusInLine = status.Index
            };
        }
    }

    internal static string SetMastered(string path, string expectedLine, bool mastered)
    {
        string expected = mastered ? Pending : Mastered;
        string replacement = mastered ? Mastered : Pending;
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new ReviewRecordChangedException();

        // Hold the original file against other writers and preserve its bytes outside the status field.
        using (var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            string body;
            Encoding encoding;
            using (var reader = new StreamReader(stream, new UTF8Encoding(false, true), true, 4096, true))
            {
                body = reader.ReadToEnd();
                encoding = reader.CurrentEncoding;
            }
            var matches = Read(body).Where(entry => entry.Status == expected && entry.SourceLine == expectedLine).Take(2).ToList();
            if (matches.Count != 1)
                throw new ReviewRecordChangedException();
            var target = matches[0];
            byte[] original = encoding.GetBytes(expected);
            byte[] updated = encoding.GetBytes(replacement);
            long preamble = stream.Length - encoding.GetByteCount(body);
            if (preamble < 0 || preamble > 4 || original.Length != updated.Length)
                throw new InvalidDataException("无法识别笔记编码。");
            long byteOffset = preamble + encoding.GetByteCount(body.Substring(0, target.StatusOffset));
            stream.Position = byteOffset;
            foreach (byte value in original)
                if (stream.ReadByte() != value)
                    throw new InvalidDataException("无法定位复习状态。");

            stream.Position = byteOffset;
            try
            {
                stream.Write(updated, 0, updated.Length);
                stream.Flush(true);
            }
            catch (IOException)
            {
                stream.Position = byteOffset;
                stream.Write(original, 0, original.Length);
                stream.Flush(true);
                throw;
            }
            return expectedLine.Remove(target.StatusInLine, expected.Length).Insert(target.StatusInLine, replacement);
        }
    }
}
