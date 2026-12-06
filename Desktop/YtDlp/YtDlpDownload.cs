using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.PluginHost.Runtime;
using MeowChan.PluginProtocol;

namespace MeowChan.Desktop;

internal enum YtDlpImportError
{
    InvalidUrl, MissingTool, ToolStart, ToolVersion, MissingFfmpeg, ToolFailed,
    NoFinishedVideo, TooLarge, DestinationChanged, DestinationUnconfirmed, ImportFailed
}

internal sealed class YtDlpImportException(YtDlpImportError error) : Exception(error.ToString())
{
    internal YtDlpImportError Error { get; } = error;
}

internal enum YtDlpImportStage { Resolving, Downloading, PostProcessing, Checking, Importing }

internal readonly record struct YtDlpImportProgress(YtDlpImportStage Stage, double? Percent = null);

internal sealed record YtDlpVideo(string Path, string? Title, string? Uploader);

internal static class YtDlpDownload
{
    private const string DownloadPrefix = "meowchan-progress:";
    private const string PostProcessMarker = "meowchan-postprocess";
    private const string ResultPrefix = "meowchan-result:";
    private const string MissingToolMarker = "meowchan-launch-missing-tool";
    private const string ToolStartMarker = "meowchan-launch-failed";
    private const int MaximumOutputLine = 32 * 1024;
    private static readonly TimeSpan ProcessDrainTimeout = TimeSpan.FromSeconds(5);

    internal static bool IsUsableExecutable(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        string trimmed = path.Trim();
        if (trimmed.Length > Config.YtDlpExecutablePathMaximumLength
            || trimmed.Any(char.IsControl)
            || !Path.IsPathFullyQualified(trimmed))
            return false;
        try
        {
            return File.Exists(trimmed) && (OperatingSystem.IsWindows() || (File.GetUnixFileMode(trimmed)
                & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    internal static string? FindExecutable(string? configuredPath = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPath))
            return IsUsableExecutable(configuredPath) ? Path.GetFullPath(configuredPath.Trim()) : null;

        string name = OperatingSystem.IsWindows() ? "yt-dlp.exe" : "yt-dlp";
        foreach (string directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string entry = directory.Trim('"');
            if (!Path.IsPathFullyQualified(entry)) continue;
            string file = Path.Combine(entry, name);
            if (IsUsableExecutable(file)) return file;
        }
        return null;
    }

    internal static ProcessStartInfo CreateStartInfo(string executable, string directory, Uri url, long maximumBytes,
        int socketTimeoutSeconds = Config.YtDlpSocketTimeoutSecondsDefault)
    {
        int timeout = Math.Clamp(socketTimeoutSeconds,
            Config.YtDlpSocketTimeoutSecondsMinimum, Config.YtDlpSocketTimeoutSecondsMaximum);
        bool windows = OperatingSystem.IsWindows();
        ProcessStartInfo info = new(windows ? executable : LauncherPath())
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (windows) info.CreateNewProcessGroup = true;
        else
        {
            if (Path.GetFileName(info.FileName) == "dotnet")
                info.ArgumentList.Add(typeof(ProcessEntry).Assembly.Location);
            info.ArgumentList.Add(ProcessEntry.VideoToolSwitch);
            info.ArgumentList.Add(executable);
        }
        // --no-playlist handles video-plus-list URLs. The empty range prevents playlist or multi-video results
        // from downloading any entry, including when a single social post resolves to several videos.
        // --ignore-config and --no-config-locations keep yt-dlp's default usenetrc=false without passing the invalid --no-netrc flag.
        string[] arguments =
        [
            "--ignore-config", "--no-config-locations", "--no-plugin-dirs", "--no-remote-components", "--no-cache-dir",
            "--no-cookies", "--no-cookies-from-browser", "--no-exec", "--no-mark-watched",
            "--no-playlist", "--playlist-items", "1:0", "--use-extractors", "youtube,twitter",
            "--match-filters", "!playlist_index & availability=?public & live_status!~=?'^(is_live|is_upcoming|post_live)$'",
            "--abort-on-error", "--abort-on-unavailable-fragments", "--socket-timeout", timeout.ToString(CultureInfo.InvariantCulture),
            "--no-overwrites", "--max-filesize", maximumBytes.ToString(CultureInfo.InvariantCulture),
            "--format", "b/bv*+ba", "--output", "video.%(ext)s",
            "--quiet", "--no-simulate", "--encoding", "utf-8", "--color", "never",
            "--newline", "--progress", "--progress-delta", "0.25",
            "--progress-template", "download:" + DownloadPrefix + "%(progress._percent).1f",
            "--progress-template", "postprocess:" + PostProcessMarker,
            "--print", "after_move:" + ResultPrefix + "%(.{filepath,title,uploader,playlist_index,availability,live_status})j",
            "--", url.AbsoluteUri
        ];
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        return info;
    }

    private static string LauncherPath() => Assembly.GetEntryAssembly() == typeof(ProcessEntry).Assembly
        ? Environment.ProcessPath ?? throw new YtDlpImportException(YtDlpImportError.ToolStart)
        : Path.Combine(AppContext.BaseDirectory, "MeowChan");

    internal static int RunPosixTool(string[] arguments)
    {
        if (!OperatingSystem.IsWindows() && arguments is [string executable, ..] && Path.IsPathFullyQualified(executable))
        {
            // Only the child can reliably create its group before starting the tool and any of its descendants.
            ProcessGroup.InitializeWorker();
            if (ProcessGroup.IsWorkerGroup(Environment.ProcessId))
            {
                ProcessStartInfo info = new(executable) { UseShellExecute = false };
                foreach (string argument in arguments.AsSpan(1)) info.ArgumentList.Add(argument);
                try
                {
                    using Process? tool = Process.Start(info);
                    if (tool is not null)
                    {
                        tool.WaitForExit();
                        return tool.ExitCode;
                    }
                }
                catch (Win32Exception error)
                {
                    Console.Error.WriteLine(error.NativeErrorCode is 2 or 3 ? MissingToolMarker : ToolStartMarker);
                    return 1;
                }
            }
        }
        Console.Error.WriteLine(ToolStartMarker);
        return 1;
    }

    internal static async Task<YtDlpVideo> FetchAsync(string executable, string directory, Uri url, long maximumBytes,
        IProgress<YtDlpImportProgress>? progress, CancellationToken token,
        int socketTimeoutSeconds = Config.YtDlpSocketTimeoutSecondsDefault)
    {
        token.ThrowIfCancellationRequested();
        using Process process = Start(CreateStartInfo(executable, directory, url, maximumBytes, socketTimeoutSeconds));
        using OwnedProcessTree tree = Own(process);
        process.StandardInput.Close();
        using CancellationTokenSource readLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task<string?> output = ReadOutputAsync(process.StandardOutput, progress, readLifetime.Token);
        Task<YtDlpImportError?> diagnostic = ReadErrorsAsync(process.StandardError, progress, readLifetime.Token);
        Task drained = Task.WhenAll(output, diagnostic);
        try
        {
            await tree.WaitForExitAsync(token).ConfigureAwait(false);
            await drained.WaitAsync(ProcessDrainTimeout, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            string? result = await output.ConfigureAwait(false);
            YtDlpImportError? knownFailure = await diagnostic.ConfigureAwait(false);
            if (process.ExitCode != 0) throw new YtDlpImportException(knownFailure ?? YtDlpImportError.ToolFailed);
            if (result == null && knownFailure is { } error) throw new YtDlpImportException(error);
            return CheckOutput(directory, result, maximumBytes);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            tree.Kill();
            await WaitForStoppedTreeAsync(tree).ConfigureAwait(false);
            throw;
        }
        catch (TimeoutException)
        {
            tree.Kill();
            await WaitForStoppedTreeAsync(tree).ConfigureAwait(false);
            throw new YtDlpImportException(YtDlpImportError.ToolFailed);
        }
        finally
        {
            readLifetime.Cancel();
            try { await drained.WaitAsync(ProcessDrainTimeout, CancellationToken.None).ConfigureAwait(false); }
            catch (OperationCanceledException) when (readLifetime.IsCancellationRequested) { }
            catch (IOException) { }
            catch (TimeoutException)
            {
                // A descendant can inherit the pipes. Keep shutdown bounded even if an open pipe cannot be drained.
                _ = drained.ContinueWith(task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    private static async Task WaitForStoppedTreeAsync(OwnedProcessTree tree)
    {
        using CancellationTokenSource timeout = new(ProcessDrainTimeout);
        try { await tree.WaitForExitAsync(timeout.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        { throw new YtDlpImportException(YtDlpImportError.ToolFailed); }
    }

    private static Process Start(ProcessStartInfo info)
    {
        try { return Process.Start(info) ?? throw new YtDlpImportException(YtDlpImportError.ToolStart); }
        catch (Win32Exception error)
        {
            throw new YtDlpImportException(OperatingSystem.IsWindows() && error.NativeErrorCode is 2 or 3
                ? YtDlpImportError.MissingTool : YtDlpImportError.ToolStart);
        }
    }

    private static OwnedProcessTree Own(Process process)
    {
        try { return new OwnedProcessTree(process, ownProcessGroup: true); }
        catch (Win32Exception)
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            throw new YtDlpImportException(YtDlpImportError.ToolStart);
        }
    }

    private static async Task<string?> ReadOutputAsync(StreamReader stream, IProgress<YtDlpImportProgress>? progress,
        CancellationToken token)
    {
        string? result = null;
        int count = 0;
        await ReadLinesAsync(stream, line =>
        {
            if (line.StartsWith(ResultPrefix, StringComparison.Ordinal))
            {
                if (++count == 1) result = line[ResultPrefix.Length..];
            }
            else ReportProgress(line, progress);
        }, token).ConfigureAwait(false);
        return count == 1 ? result : null;
    }

    private static async Task<YtDlpImportError?> ReadErrorsAsync(StreamReader stream, IProgress<YtDlpImportProgress>? progress,
        CancellationToken token)
    {
        YtDlpImportError? error = null;
        await ReadLinesAsync(stream, line =>
        {
            ReportProgress(line, progress);
            if (line == MissingToolMarker) error = YtDlpImportError.MissingTool;
            if (line == ToolStartMarker) error = YtDlpImportError.ToolStart;
            if (line.StartsWith("ERROR:", StringComparison.OrdinalIgnoreCase) && line.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase)
                && (line.Contains("not installed", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("not found", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("could not find ffmpeg", StringComparison.OrdinalIgnoreCase)))
                error = YtDlpImportError.MissingFfmpeg;
            if (line.Contains("no such option:", StringComparison.OrdinalIgnoreCase)
                || line.Contains("unrecognized arguments:", StringComparison.OrdinalIgnoreCase))
                error = YtDlpImportError.ToolVersion;
        }, token).ConfigureAwait(false);
        return error;
    }

    // Keep draining both pipes, even if an extractor emits an unusually large metadata or diagnostic line.
    private static async Task ReadLinesAsync(StreamReader stream, Action<string> accept, CancellationToken token)
    {
        char[] buffer = new char[4096];
        StringBuilder line = new();
        bool oversized = false;
        int read;
        while ((read = await stream.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
        {
            for (int index = 0; index < read; index++)
            {
                char character = buffer[index];
                if (character is '\n' or '\r')
                {
                    if (!oversized && line.Length > 0) accept(line.ToString());
                    line.Clear();
                    oversized = false;
                }
                else if (line.Length < MaximumOutputLine) line.Append(character);
                else oversized = true;
            }
        }
        if (!oversized && line.Length > 0) accept(line.ToString());
    }

    private static void ReportProgress(string line, IProgress<YtDlpImportProgress>? progress)
    {
        if (progress == null) return;
        if (line == PostProcessMarker) progress.Report(new(YtDlpImportStage.PostProcessing));
        else if (line.StartsWith(DownloadPrefix, StringComparison.Ordinal))
        {
            double? percent = double.TryParse(line.AsSpan(DownloadPrefix.Length), NumberStyles.Float, CultureInfo.InvariantCulture,
                out double value) && value is >= 0 and <= 100 ? value : null;
            progress.Report(new(YtDlpImportStage.Downloading, percent));
        }
    }

    private static YtDlpVideo CheckOutput(string directory, string? result, long maximumBytes)
    {
        YtDlpImportException NoVideo() => new(YtDlpImportError.NoFinishedVideo);
        if (result == null) throw NoVideo();
        try
        {
            using JsonDocument document = JsonDocument.Parse(result, new JsonDocumentOptions { MaxDepth = 4 });
            JsonElement metadata = document.RootElement;
            if (metadata.ValueKind != JsonValueKind.Object || Field(metadata, "filepath") is not { } reported
                || metadata.TryGetProperty("playlist_index", out JsonElement index) && index.ValueKind != JsonValueKind.Null
                || Field(metadata, "availability") is not (null or "public")
                || Field(metadata, "live_status") is "is_live" or "is_upcoming" or "post_live") throw NoVideo();

            string name = Path.GetFileName(reported);
            string extension = Path.GetExtension(name);
            if (name != "video" + extension || SavedMediaTypes.Classify(name) != SavedMediaKind.Video) throw NoVideo();
            string path = Path.Combine(directory, name);
            StringComparison comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!string.Equals(reported, name, comparison) && !string.Equals(reported, path, comparison)) throw NoVideo();
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                if (!string.Equals(entry, path, comparison)) throw NoVideo();
            using FileStream stream = ManualImportPlanner.OpenSource(path);
            if (stream.Length > maximumBytes) throw new YtDlpImportException(YtDlpImportError.TooLarge);
            using GalleryDiskReadStream metered = new(stream, leaveOpen: true);
            if (!YtDlpVideoValidation.IsCompleteVideo(metered, extension.ToLowerInvariant())) throw NoVideo();
            return new(path, Field(metadata, "title"), Field(metadata, "uploader"));
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { throw NoVideo(); }
    }

    private static string? Field(JsonElement metadata, string name) =>
        metadata.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
