using System.Threading.Tasks;
using System.Threading;
using System.Text;
using System.IO;
using System;
using static DevConsole;
using UnityEngine;

/// <summary>
/// Nestoras
/// 
/// Logs debug messages and exceptions from any thread to the developer console and a log file.
/// </summary>
public static class ExceptionLogger
{
    public static readonly string logFilePath = Path.Combine(Application.persistentDataPath, "Console.log");
    public static readonly string oldLogFilePath = Path.Combine(Application.persistentDataPath, "Console-prev.log");
    private static readonly object fileLock = new object();
    private static bool initialized = false;

    // Why: File.AppendAllText opened and closed the file for every line. Lines now collect here
    // and go to disk about once per second; errors, asserts and exceptions go at once.
    private static readonly StringBuilder pending = new StringBuilder();
    // Why: the buffer has its own lock, so a thread that logs never waits for a disk write.
    private static readonly object bufferLock = new object();
    private static Timer flushTimer;

    // Why: a log loop must not fill the player's disk. Past this size the file rotates.
    private const long MaxFileChars = 20L * 1024 * 1024;
    private static long charsWritten;

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSplashScreen)]
    private static void Init()
    {
        if (initialized) return;
        initialized = true;

        // Why: building the managed stack trace is the most expensive part of a log call. Release
        // builds skip it for plain logs only. Warnings, errors, asserts and exceptions keep theirs,
        // so a bug report still shows where a problem came from. Player.log stays on.
        if (!Debug.isDebugBuild) Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);

        RotateLogs();

        // Initialize the log file to ensure it exists
        WriteToFile($"SESSION START: {DateTime.Now:yyyy-MM-dd HH:mm:ss}", important: true);

        // Why: a worker-thread timer writes the buffer once per second; quitting writes the rest.
        // The static field keeps the timer alive: an unreferenced Timer is garbage collected.
        flushTimer = new Timer(_ => Flush(), null, 1000, 1000);
        Application.quitting += Flush;

        AppDomain.CurrentDomain.UnhandledException += HandleUnhandledException;
        TaskScheduler.UnobservedTaskException += HandleTaskException;
        Application.logMessageReceivedThreaded += HandleUnityLog;
    }

    private static void HandleUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        // Attempt to convert it to an exception
        Exception ex = e.ExceptionObject as Exception;
        LogEntry entry;
        if (ex != null)
        {
            if (ex.Message.ToLower().Contains("unicode")) return; // Skip unicode errors because they cause positive feedback loops and crashes.
            entry = new LogEntry($"UNHANDLED: {ex.Message}", ex.StackTrace, LogType.Exception);
        }
        else
        {
            entry = new LogEntry($"UNHANDLED: {e}", "", LogType.Exception);
        }

        // Why: the process may be about to end, so this line goes to disk at once.
        WriteToFile(entry.Format(true, true), important: true);
        Log(entry);
    }

    private static void HandleTaskException(object sender, UnobservedTaskExceptionEventArgs e)
    {
        foreach (var ex in e.Exception.Flatten().InnerExceptions)
        {
            if (ex.Message.ToLower().Contains("unicode")) return; // Skip unicode errors because they cause positive feedback loops and crashes.
            LogEntry entry = new LogEntry($"TASK EXCEPTION: {ex.Message}", ex.StackTrace, LogType.Exception);
            WriteToFile(entry.Format(true, true), important: true);
            Log(entry);
        }
        e.SetObserved();
    }

    private static void HandleUnityLog(string condition, string stackTrace, LogType type)
    {
        // Why: IndexOf with OrdinalIgnoreCase finds the word without a lower-case copy of every message.
        if (condition.IndexOf("unicode", StringComparison.OrdinalIgnoreCase) >= 0) return; // Skip unicode errors because they cause positive feedback loops and crashes.
        LogEntry entry = new LogEntry(condition, stackTrace, type);
        // if (type != LogType.Log) // Use this to skip Debug.Log events in the log file
        // Why: errors, asserts and exceptions reach the disk at once, so a crash right after them
        // still leaves them in Console.log.
        bool important = type == LogType.Error || type == LogType.Exception || type == LogType.Assert;
        WriteToFile(entry.Format(includeStackTrace: true, includeTimestamp: true), important);
        Log(entry);
    }

    // Why: buffered; Flush writes the buffer to disk, and important lines call it at once.
    public static void WriteToFile(string text, bool important = false)
    {
        lock (bufferLock) pending.Append(text).Append("\n\n");
        if (important) Flush();
    }

    // Why: public so BugReporter can write the buffer before it copies the log.
    public static void Flush()
    {
        // Why: fileLock keeps the writes in order; the buffer itself is swapped under bufferLock only.
        lock (fileLock)
        {
            string chunk;
            lock (bufferLock)
            {
                if (pending.Length == 0) return;
                chunk = pending.ToString();
                pending.Clear();
            }
            try
            {
                // Why: at the size limit the file moves to Console-prev.log and a new one starts, so
                // disk use stays bounded and the file always ends with the latest lines.
                if (charsWritten > MaxFileChars)
                {
                    RotateLogs();
                    charsWritten = 0;
                }
                File.AppendAllText(logFilePath, chunk);
                charsWritten += chunk.Length;
            }
            catch { }
        }
    }

    private static void RotateLogs()
    {
        try
        {
            lock (fileLock)
            {
                // Delete previous backup if it exists
                if (File.Exists(oldLogFilePath)) File.Delete(oldLogFilePath);

                // Move current log to -prev
                if (File.Exists(logFilePath)) File.Move(logFilePath, oldLogFilePath);
            }
        }
        catch { }
    }
}