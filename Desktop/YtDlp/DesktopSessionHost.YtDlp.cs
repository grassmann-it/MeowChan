using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Downloader;
using MeowChan.Import;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal sealed record YtDlpImportTarget(string DownloadRoot, LocalImportTargetVolume? Volume);

internal sealed partial class DesktopSessionHost
{
    internal string? YtDlpExecutableForTests { get; set; }
    internal Func<string, string?>? YtDlpReadVolumeForTests { get; set; }

    internal string? ResolveYtDlpExecutable() =>
        YtDlpExecutableForTests ?? YtDlpDownload.FindExecutable(Config.YtDlpExecutablePath);

    internal Task SaveYtDlpExecutablePathAsync(string? path) =>
        SaveViewPreferencesAsync(config => config.YtDlpExecutablePath = Config.NormalizeYtDlpExecutablePath(path));

    internal YtDlpImportTarget CaptureVideoImportTarget()
    {
        if (ConfirmedDownloadRoot is not { } selectedRoot) return new(Config.CanonicalDownloadPath, null);

        string root = selectedRoot.Path;
        Func<string, string?>? testReader = YtDlpReadVolumeForTests;
        if (!RootMatches()) return new(root, null);

        return new(root, new(ManualImportIdentity.ImportRoot(root), directory =>
        {
            // Media publication calls this guard again for the batch directory.
            string? volume = testReader == null ? DownloadVolumeIdentity.Read(directory) : testReader(directory);
            return volume != null && RootMatches() ? volume : null;
        }));

        bool RootMatches() => ConfirmedDownloadRoot == selectedRoot &&
            selectedRoot.Volume == (testReader == null ? DownloadVolumeIdentity.Read(root, requireExistingDirectory: true)
                : Directory.Exists(root) ? testReader(root) : null);
    }

    internal Task<ManualImportBatch> ImportVideoLinkAsync(string? input, YtDlpImportTarget target,
        IProgress<YtDlpImportProgress>? progress, CancellationToken token)
    {
        if (YtDlpVideoUrl.Parse(input) is not { } url)
            return Task.FromException<ManualImportBatch>(new YtDlpImportException(YtDlpImportError.InvalidUrl));
        return RunInteractiveWithAdmissionAsync(ManualImportAdmissionAction, ManualImportAdmissionTarget, async admission =>
        {
            using CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, _startupCancellation.Token);
            CancellationToken run = lifetime.Token;
            run.ThrowIfCancellationRequested();
            EnsureReady();
            RequireVideoImportTarget(target);
            if (ManualImportBlocked() is { } blocked) throw new ManualImportException(blocked);
            string executable = ResolveYtDlpExecutable()
                ?? throw new YtDlpImportException(YtDlpImportError.MissingTool);
            ManualImportLimits limits = Config.ImportLimits;
            long maximumBytes = Math.Min(limits.MaximumFileBytes, limits.MaximumBatchBytes);
            int socketTimeoutSeconds = Config.YtDlpSocketTimeoutSeconds;
            DirectoryInfo work = Directory.CreateTempSubdirectory("meowchan-ytdlp-");
            try
            {
                progress?.Report(new(YtDlpImportStage.Resolving));
                YtDlpVideo video = await YtDlpDownload.FetchAsync(executable, work.FullName, url, maximumBytes, progress, run, socketTimeoutSeconds)
                    .ConfigureAwait(false);
                progress?.Report(new(YtDlpImportStage.Checking));
                // This one file came from the private workspace's validated final-output marker. Each explicit import
                // keeps its own occurrence so a second URL remains attributable even when its bytes are identical.
                ManualImportPlan plan = await ManualImportPlanner.PlanAsync(new([video.Path]), limits, downloadRoot: null,
                    _ => Task.FromResult(ManualImportKnownMedia.Empty), null, run).ConfigureAwait(false);
                run.ThrowIfCancellationRequested();
                if (plan.Status != ManualImportPlanStatus.Ready || plan.Items.SingleOrDefault() is not { Importable: true } item)
                    throw new YtDlpImportException(YtDlpImportError.NoFinishedVideo);
                string title = CleanVideoMetadata(video.Title, 130) ?? "yt-dlp";
                string? uploader = CleanVideoMetadata(video.Uploader, 60);
                string name = ManualImportPlanner.DisplayName(title.Replace('/', '_').Replace('\\', '_') + item.Extension);
                plan = plan with { SourceLabel = "yt-dlp", Items = [item with { Name = name }] };

                await _commands.WaitAsync(run).ConfigureAwait(false);
                try
                {
                    LocalImportTargetVolume targetVolume = RequireVideoImportTarget(target);
                    ManualImportOptions options = new(uploader == null ? title : title + " — " + uploader, [],
                        Math.Max(0, Config.MinimumFreeSpaceGiB) * 1024L * 1024 * 1024)
                    { SourceUrl = url, TargetVolume = targetVolume };
                    ManualImportExecutor executor = new(ManualImportStore, ManualImportMedia, freeSpace: ManualImportFreeSpaceForTests);
                    progress?.Report(new(YtDlpImportStage.Importing));
                    ManualImportResult result = await executor.ExecuteAsync(plan, options, target.DownloadRoot, admission,
                        null, run).ConfigureAwait(false);
                    // The existing executor can commit the file just before a cancellation. A committed receipt wins.
                    if (result.Copied != 1)
                    {
                        run.ThrowIfCancellationRequested();
                        if (result.Batch.Items.SingleOrDefault()?.Failure == ManualImportFailure.NoSpace)
                            throw new ManualImportException(ManualImportError.NotEnoughSpace);
                        throw new YtDlpImportException(YtDlpImportError.ImportFailed);
                    }
                    SignalChanged();
                    return result.Batch;
                }
                catch (LocalImportTargetChangedException)
                {
                    throw new YtDlpImportException(YtDlpImportError.DestinationChanged);
                }
                finally { _commands.Release(); }
            }
            finally
            {
                try { work.Delete(recursive: true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { _logger.Warning("yt-dlp temporary workspace cleanup failed: {ErrorType}.", error.GetType().Name); }
            }
        });
    }

    private LocalImportTargetVolume RequireVideoImportTarget(YtDlpImportTarget target)
    {
        if (!ProfileSnapshot.PathComparer.Equals(Config.CanonicalDownloadPath, target.DownloadRoot))
            throw new YtDlpImportException(YtDlpImportError.DestinationChanged);
        LocalImportTargetVolume volume = target.Volume
            ?? throw new YtDlpImportException(YtDlpImportError.DestinationUnconfirmed);
        if (!volume.Matches(ManualImportIdentity.ImportRoot(target.DownloadRoot)))
            throw new YtDlpImportException(YtDlpImportError.DestinationChanged);
        return volume;
    }

    private static string? CleanVideoMetadata(string? value, int maximum)
    {
        if (value == null) return null;
        StringBuilder text = new();
        foreach (Rune rune in value.Trim().EnumerateRunes())
        {
            if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Control or UnicodeCategory.Format
                or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator) continue;
            if (text.Length + rune.Utf16SequenceLength > maximum) break;
            text.Append(rune.ToString());
        }
        string cleaned = text.ToString().Trim();
        return cleaned.Length == 0 ? null : cleaned;
    }
}
