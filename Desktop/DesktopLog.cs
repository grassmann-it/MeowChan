using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MeowChan.Booru;
using Serilog;
using Serilog.Events;
using Serilog.Formatting;
using Serilog.Formatting.Display;

namespace MeowChan.Desktop;

/// <summary>
/// Local rolling log file of the desktop host. It never depends on the profile: the profile may be locked,
/// missing on first start or selected later, and creating it early would change first-run detection.
/// The file stays on this machine and is never sent anywhere.
/// </summary>
internal static class DesktopLog
{
    internal const string FileName = "meowchan-.log";
    internal const long FileSizeLimitBytes = 8L * 1024 * 1024;
    internal const int RetainedFileCount = 10;
    internal static readonly TimeSpan RetainedFileAge = TimeSpan.FromDays(14);

    // Support switches. The log is profile-independent, so these are environment variables and are read once at start:
    // a changed value takes effect after a restart.
    internal const string LogLevelEnvironmentVariable = "MEOWCHAN_LOG_LEVEL";
    internal const string FileSizeMiBEnvironmentVariable = "MEOWCHAN_LOG_FILE_SIZE_MIB";
    internal const string RetainedFilesEnvironmentVariable = "MEOWCHAN_LOG_RETAINED_FILES";
    internal const string RetainedDaysEnvironmentVariable = "MEOWCHAN_LOG_RETAINED_DAYS";
    internal const int FileSizeLimitMiBDefault = 8, FileSizeLimitMiBMinimum = 1, FileSizeLimitMiBMaximum = 128;
    internal const int RetainedFileCountDefault = 10, RetainedFileCountMinimum = 1, RetainedFileCountMaximum = 100;
    internal const int RetainedFileDaysDefault = 14, RetainedFileDaysMinimum = 1, RetainedFileDaysMaximum = 365;

    internal readonly record struct LogRetentionOptions(long FileSizeLimitBytes, int RetainedFileCount, TimeSpan RetainedFileAge);

    /// <summary>The retention the running logger was configured with (the defaults until <see cref="Configure"/> ran).</summary>
    internal static LogRetentionOptions ActiveRetention { get; private set; } = new(FileSizeLimitBytes, RetainedFileCount, RetainedFileAge);

    /// <summary>The minimum level the running logger was configured with.</summary>
    internal static LogEventLevel ActiveMinimumLevel { get; private set; } = LogEventLevel.Information;

    /// <summary>
    /// Reads <c>MEOWCHAN_LOG_LEVEL</c>. Missing, empty or unknown values give Information. Debug output goes through the
    /// same redacting formatters as every other line.
    /// </summary>
    internal static LogEventLevel ResolveMinimumLevel(Func<string, string?>? readEnv = null)
    {
        string? raw = ReadEnvironment(readEnv, LogLevelEnvironmentVariable)?.Trim();
        LogEventLevel level = raw?.ToLowerInvariant() switch
        {
            "verbose" => LogEventLevel.Verbose,
            "debug" => LogEventLevel.Debug,
            "warning" or "warn" => LogEventLevel.Warning,
            "error" => LogEventLevel.Error,
            "fatal" => LogEventLevel.Fatal,
            _ => LogEventLevel.Information // includes "information", "info", missing and invalid
        };
        if (readEnv == null) ActiveMinimumLevel = level; // only the real environment describes the running logger
        return level;
    }

    /// <summary>Reads the retention variables; valid numbers are clamped to their bounds, anything else falls back to the default.</summary>
    internal static LogRetentionOptions ResolveRetention(Func<string, string?>? readEnv = null)
    {
        long mib = ReadClamped(readEnv, FileSizeMiBEnvironmentVariable, FileSizeLimitMiBDefault, FileSizeLimitMiBMinimum, FileSizeLimitMiBMaximum);
        long files = ReadClamped(readEnv, RetainedFilesEnvironmentVariable, RetainedFileCountDefault, RetainedFileCountMinimum, RetainedFileCountMaximum);
        long days = ReadClamped(readEnv, RetainedDaysEnvironmentVariable, RetainedFileDaysDefault, RetainedFileDaysMinimum, RetainedFileDaysMaximum);
        return new LogRetentionOptions(mib * 1024 * 1024, (int)files, TimeSpan.FromDays(days));
    }

    private static string? ReadEnvironment(Func<string, string?>? readEnv, string name)
    {
        try { return (readEnv ?? Environment.GetEnvironmentVariable)(name); }
        catch (Exception error) when (error is System.Security.SecurityException or ArgumentException) { return null; }
    }

    private static long ReadClamped(Func<string, string?>? readEnv, string name, long fallback, long minimum, long maximum)
    {
        string? raw = ReadEnvironment(readEnv, name)?.Trim();
        if (string.IsNullOrEmpty(raw)) return fallback;
        if (!long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value))
        {
            // A digits-only value too large for long is still "too big", not "invalid".
            return raw.All(char.IsAsciiDigit) ? maximum : fallback;
        }
        return Math.Clamp(value, minimum, maximum);
    }

    private static readonly object FlushGate = new();
    private static BufferedLogSink? _fileSink;

    /// <summary>Writes the buffered lines of the active file sink now (idempotent; safe at process exit and after disposal).</summary>
    internal static void Flush()
    {
        BufferedLogSink? sink;
        lock (FlushGate) sink = _fileSink;
        try { sink?.Flush(); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { Serilog.Debugging.SelfLog.WriteLine("Log flush failed: {0}", error); }
    }

    // Render first: exceptions, nested properties and literal message text can all echo an input URL.
    // This is output redaction only; never use it to change a request, watch identity or provider query.
    // A linear scan is deliberate: log text is untrusted and a backtracking regex here would make
    // an error path an avoidable CPU sink. Known Booru addresses consume their line remainder because Add
    // queries may contain unencoded spaces. For other links, only sensitive query values are removed.
    internal static string RedactText(string text)
    {
        if (text.Length == 0) return text;

        StringBuilder? redacted = null;
        int copyFrom = 0;
        int searchFrom = 0;
        bool inQuery = false;
        while (true)
        {
            int start = FindHttpStart(text, searchFrom);
            if (start < 0) break;
            if (start != searchFrom) inQuery = false;
            int tokenEnd = FindHttpTokenEnd(text, start);

            string? replacement = AddressRedaction(text, start, tokenEnd);
            if (replacement is null)
            {
                searchFrom = RedactQueryValues(text, start, tokenEnd, ref inQuery, ref redacted, ref copyFrom);
                continue;
            }

            int lineEnd = FindLineEnd(text, start);
            redacted ??= new StringBuilder(text.Length);
            redacted.Append(text, copyFrom, start - copyFrom);
            redacted.Append(replacement);
            copyFrom = lineEnd;
            searchFrom = lineEnd;
            inQuery = false;
        }

        return redacted == null ? text : redacted.Append(text, copyFrom, text.Length - copyFrom).ToString();
    }

    private static int FindHttpStart(string text, int start)
    {
        // A pair of IndexOf calls would rescan the entire suffix for an absent scheme
        // on every URL (quadratic for a line containing only http or only https).
        // Advance one cursor and inspect at most the fixed scheme length per character.
        for (int index = start; index < text.Length; index++)
            if (text[index] is 'h' or 'H' && IsHttpStartAt(text, index)) return index;
        return -1;
    }

    private static int FindHttpTokenEnd(string text, int start)
    {
        int end = start;
        while (end < text.Length && !IsUrlTokenDelimiter(text[end]))
        {
            if (end > start && IsHttpStartAt(text, end)) return end;
            end++;
        }
        return end;
    }

    private static bool IsUrlTokenDelimiter(char value) => char.IsWhiteSpace(value) || value is '"' or '<' or '>';

    private static bool IsHttpStartAt(string text, int index) =>
        text.AsSpan(index).StartsWith("http://", StringComparison.OrdinalIgnoreCase)
        || text.AsSpan(index).StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static int FindLineEnd(string text, int start)
    {
        int end = start;
        while (end < text.Length && text[end] is not ('\r' or '\n')) end++;
        return end;
    }

    private static string? AddressRedaction(string text, int start, int tokenEnd)
    {
        int schemeLength = text.AsSpan(start).StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? 8 : 7;
        int authorityStart = start + schemeLength;
        int authorityEnd = authorityStart;
        while (authorityEnd < tokenEnd && text[authorityEnd] is not ('/' or '?' or '#')) authorityEnd++;
        while (authorityEnd > authorityStart && IsAuthorityPunctuation(text[authorityEnd - 1])) authorityEnd--;
        if (authorityEnd <= authorityStart) return null;

        // Strip userinfo and an optional port without parsing the query/path. This keeps a very
        // long pasted credential bounded to one linear pass and does not mistake a host mention
        // in a foreign URL's path or userinfo for the destination host.
        int hostStart = authorityStart;
        for (int index = authorityEnd - 1; index >= authorityStart; index--)
        {
            if (text[index] == '@')
            {
                hostStart = index + 1;
                break;
            }
        }
        int hostEnd = authorityEnd;
        int port = -1;
        for (int index = hostEnd - 1; index > hostStart; index--)
        {
            if (text[index] == ':')
            {
                port = index;
                break;
            }
        }
        if (port > hostStart) hostEnd = port;
        ReadOnlySpan<char> host = text.AsSpan(hostStart, hostEnd - hostStart);
        if (host.Equals(DanbooruPostReference.MetadataHost, StringComparison.OrdinalIgnoreCase)
            || host.Equals(DanbooruPostReference.SafebooruHost, StringComparison.OrdinalIgnoreCase))
            return "[Danbooru address]";
        if (host.Equals("gelbooru.com", StringComparison.OrdinalIgnoreCase)) return "[Gelbooru address]";
        if (host.Equals(DerpibooruRules.Host, StringComparison.OrdinalIgnoreCase)) return "[Derpibooru]";
        return host.Equals(AIBooruSource.MetadataHost, StringComparison.OrdinalIgnoreCase) ? "[AIBooru]" : null;
    }

    private static bool IsAuthorityPunctuation(char value) => value is '.' or ',' or ';' or '!' or ')' or ']' or '}';

    private static int RedactQueryValues(string text, int start, int tokenEnd, ref bool inQuery,
        ref StringBuilder? redacted, ref int copyFrom)
    {
        int cursor = start;
        // An embedded URL can continue an outer query value even when it has no query of its own.
        while (cursor < tokenEnd && text[cursor] is not ('?' or '#') && !(inQuery && text[cursor] == '&')) cursor++;
        if (cursor == tokenEnd) return tokenEnd;
        inQuery = text[cursor] != '#';
        if (!inQuery) return tokenEnd;

        while (++cursor < tokenEnd)
        {
            int nameStart = cursor;
            while (cursor < tokenEnd && text[cursor] is not ('=' or '&' or '#')) cursor++;
            if (cursor == tokenEnd || text[cursor] == '#') break;
            if (text[cursor] == '&') continue;

            bool sensitive = IsSensitiveQueryName(text.AsSpan(nameStart, cursor - nameStart));
            int valueStart = ++cursor;
            if (sensitive)
            {
                // An embedded HTTP scheme can itself be part of a credential. Do not leave its suffix visible.
                while (cursor < text.Length && !IsUrlTokenDelimiter(text[cursor]) && text[cursor] is not ('&' or '#')) cursor++;
                if (cursor > tokenEnd) tokenEnd = FindHttpTokenEnd(text, cursor);
                if (cursor > valueStart)
                {
                    redacted ??= new StringBuilder(text.Length);
                    redacted.Append(text, copyFrom, valueStart - copyFrom);
                    redacted.Append("***");
                    copyFrom = cursor;
                }
            }
            else
                while (cursor < tokenEnd && text[cursor] is not ('&' or '#')) cursor++;

            if (cursor == tokenEnd || text[cursor] == '#') break;
        }
        if (cursor < tokenEnd && text[cursor] == '#') inQuery = false;
        return tokenEnd;
    }

    private static bool IsSensitiveQueryName(ReadOnlySpan<char> name)
    {
        // Only the fixed ASCII names are compared. Decode escaped letters without allocating a URI or string.
        Span<char> decoded = stackalloc char["password".Length];
        if (name.Length > decoded.Length * 3) return false;
        int length = 0;
        for (int i = 0; i < name.Length; i++)
        {
            if (length == decoded.Length) return false;
            char c = name[i];
            if (c == '%' && i + 2 < name.Length && Uri.IsHexDigit(name[i + 1]) && Uri.IsHexDigit(name[i + 2]))
            {
                c = (char)((Uri.FromHex(name[i + 1]) << 4) | Uri.FromHex(name[i + 2]));
                i += 2;
            }
            decoded[length++] = c;
        }
        ReadOnlySpan<char> key = decoded[..length];
        return key.Equals("key", StringComparison.OrdinalIgnoreCase)
            || key.Equals("api_key", StringComparison.OrdinalIgnoreCase)
            || key.Equals("login", StringComparison.OrdinalIgnoreCase)
            || key.Equals("user_id", StringComparison.OrdinalIgnoreCase)
            || key.Equals("password", StringComparison.OrdinalIgnoreCase)
            || key.Equals("token", StringComparison.OrdinalIgnoreCase);
    }

    internal static ITextFormatter ConsoleFormatter { get; } =
        new AddressRedactingFormatter("[{Timestamp:HH:mm:ss} {Level:u3}] {Message:lj}{NewLine}{Exception}");
    private static ITextFormatter FileFormatter { get; } =
        new AddressRedactingFormatter("{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}");

    private sealed class AddressRedactingFormatter(string template) : ITextFormatter
    {
        private const int MaxRetainedBuilderCapacity = 4096;
        [ThreadStatic] private static StringBuilder? t_builder;
        private readonly MessageTemplateTextFormatter _inner = new(template, null);

        public void Format(LogEvent logEvent, TextWriter output)
        {
            StringBuilder? builder = t_builder;
            t_builder = null;
            builder ??= new StringBuilder(256);
            try
            {
                using StringWriter rendered = new(builder, output.FormatProvider);
                _inner.Format(logEvent, rendered);
                output.Write(RedactText(builder.ToString()));
            }
            finally
            {
                builder.Clear();
                if (builder.Capacity <= MaxRetainedBuilderCapacity) t_builder = builder;
            }
        }
    }

    /// <summary>The directory that holds the log files, or null when none is writable (console only).</summary>
    internal static string? Directory { get; private set; }

    internal static LoggerConfiguration Configure(LoggerConfiguration configuration, string? directory,
        long? fileSizeLimitBytes = null, Func<string, Stream>? openFile = null, TimeSpan? flushDelay = null,
        int? retainedFileCount = null, TimeSpan? retainedFileAge = null)
    {
        Directory = directory;
        if (directory == null)
        {
            lock (FlushGate) _fileSink = null;
            return configuration;
        }
        LogRetentionOptions environment = ResolveRetention();
        LogRetentionOptions retention = new(fileSizeLimitBytes ?? environment.FileSizeLimitBytes,
            retainedFileCount ?? environment.RetainedFileCount, retainedFileAge ?? environment.RetainedFileAge);
        if (fileSizeLimitBytes == null && retainedFileCount == null && retainedFileAge == null)
            ActiveRetention = retention;
        BufferedLogSink? sink = null;
        try
        {
            sink = CreateFileSink(directory, retention, openFile, flushDelay);
            lock (FlushGate) _fileSink = sink;
            LoggerConfiguration configured = configuration.WriteTo.Sink(sink);
            sink = null; // Serilog disposes the registered sink with the logger.
            return configured;
        }
        finally { sink?.Dispose(); }
    }

    private static BufferedLogSink CreateFileSink(string directory, LogRetentionOptions retention,
        Func<string, Stream>? openFile, TimeSpan? flushDelay)
    {
        RollingBatchLogFile? file = null;
        try
        {
#pragma warning disable CA2000 // If construction of the buffer throws, finally disposes the file sink; otherwise the buffer owns it.
            file = new RollingBatchLogFile(directory, FileFormatter, retention.FileSizeLimitBytes, openFile,
                retention.RetainedFileCount, retention.RetainedFileAge);
#pragma warning restore CA2000
            BufferedLogSink sink = new(file, flushDelay);
            file = null; // The buffer now owns the file sink.
            return sink;
        }
        finally { file?.Dispose(); }
    }

    /// <summary>
    /// Creates the per-user log directory. Without one the host logs to the console only: a shared temporary
    /// directory is deliberately not a fallback, because the log contains URLs and local paths.
    /// </summary>
    internal static string? ResolveDirectory()
    {
        try
        {
            if (PlatformDirectory() is not { } directory) return null;
            if (OperatingSystem.IsWindows()) System.IO.Directory.CreateDirectory(directory);
            else System.IO.Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            return directory;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException) { return null; }
    }

    internal static string? PlatformDirectory()
    {
        if (OperatingSystem.IsWindows())
            return Rooted(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeowChan", "Logs");
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS()) return Rooted(home, "Library", "Logs", "MeowChan");
        string? state = Environment.GetEnvironmentVariable("XDG_STATE_HOME");
        // The XDG base directory specification ignores relative values.
        return !string.IsNullOrWhiteSpace(state) && Path.IsPathFullyQualified(state)
            ? Path.Combine(state, "MeowChan", "logs") : Rooted(home, ".local", "state", "MeowChan", "logs");
    }

    private static string? Rooted(string root, params string[] parts) =>
        string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) ? null : Path.Combine([root, .. parts]);
}
