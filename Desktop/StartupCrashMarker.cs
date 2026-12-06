using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace MeowChan.Desktop;

/// <summary>
/// A tiny marker file in the log directory (never in the profile) that tells the next regular start the previous run ended
/// in an unhandled error. It holds only a UTC timestamp: no path, URL or exception text.
/// </summary>
internal static class StartupCrashMarker
{
    internal const string FileName = ".last-crash";

    /// <summary>Best effort and never throws: it runs on the crash path.</summary>
    internal static void Write(string? logDirectory)
    {
        if (string.IsNullOrWhiteSpace(logDirectory)) return;
        try
        {
            string path = Path.Combine(logDirectory, FileName);
            using FileStream stream = new(path, FileMode.Create, FileAccess.Write, FileShare.None);
            byte[] text = new UTF8Encoding(false).GetBytes(DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            stream.Write(text, 0, text.Length);
            stream.Flush(flushToDisk: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException)
        { Serilog.Debugging.SelfLog.WriteLine("Could not write the crash marker: {0}", error.GetType().Name); }
    }

    /// <summary>True exactly once per marker: the file is deleted when found. Any I/O problem gives false and never blocks the start.</summary>
    internal static bool TryConsume(string? logDirectory)
    {
        if (string.IsNullOrWhiteSpace(logDirectory)) return false;
        try
        {
            string path = Path.Combine(logDirectory, FileName);
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException
            or System.Security.SecurityException)
        { return false; }
    }
}
