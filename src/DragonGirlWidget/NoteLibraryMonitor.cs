using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Threading;

internal sealed class NoteLibraryMonitor
{
    private readonly string root;
    private readonly Action reload;
    private readonly DispatcherTimer timer;
    private volatile FileSystemWatcher watcher;
    private long lastChange;
    private int watcherFailed;
    private DateTime tryAgainAt;

    internal NoteLibraryMonitor(Dispatcher dispatcher, string root, Action reload)
    {
        this.root = root;
        this.reload = reload;
        timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromMilliseconds(450) };
        timer.Tick += delegate { CheckChanges(); };
    }

    internal void Start()
    {
        if (timer.IsEnabled)
            return;
        StartWatcher();
        timer.Start();
    }

    internal void Stop()
    {
        timer.Stop();
        ReleaseWatcher();
        Interlocked.Exchange(ref lastChange, 0);
        Interlocked.Exchange(ref watcherFailed, 0);
    }

    private void StartWatcher()
    {
        tryAgainAt = DateTime.UtcNow.AddSeconds(3);
        try
        {
            watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
            };
            watcher.Changed += RecordChange;
            watcher.Created += RecordChange;
            watcher.Deleted += RecordChange;
            watcher.Renamed += RecordChange;
            watcher.Error += delegate(object sender, ErrorEventArgs args)
            {
                if (ReferenceEquals(sender, watcher))
                    Interlocked.Exchange(ref watcherFailed, 1);
            };
            watcher.EnableRaisingEvents = true;
        }
        catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is ArgumentException || error is Win32Exception)
        {
            ReleaseWatcher();
        }
    }

    private void RecordChange(object sender, FileSystemEventArgs args)
    {
        if (ReferenceEquals(sender, watcher) && (args.ChangeType != WatcherChangeTypes.Changed ||
            string.Equals(Path.GetExtension(args.FullPath), ".md", StringComparison.OrdinalIgnoreCase)))
            Interlocked.Exchange(ref lastChange, Stopwatch.GetTimestamp());
    }

    private void ReleaseWatcher()
    {
        var previous = watcher;
        watcher = null;
        previous?.Dispose();
    }

    private void CheckChanges()
    {
        if (Interlocked.Exchange(ref watcherFailed, 0) != 0)
        {
            ReleaseWatcher();
            tryAgainAt = DateTime.UtcNow;
        }
        if (watcher == null && DateTime.UtcNow >= tryAgainAt)
        {
            StartWatcher();
            reload();
            return;
        }
        long change = Interlocked.Read(ref lastChange);
        if (change != 0 && Stopwatch.GetTimestamp() - change >= Stopwatch.Frequency / 3 &&
            Interlocked.CompareExchange(ref lastChange, 0, change) == change)
            reload();
    }
}
