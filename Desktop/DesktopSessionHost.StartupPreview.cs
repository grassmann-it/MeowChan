using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Desktop.Warmstart;
using MeowChan.Persistence;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    // Display data has its own channel. It never enters Projection or the handle maps.
    private StartupPreviewSnapshot? _startupPreview;
    private StartupPreviewSnapshot? _startupPreviewCheckpoint;
    private DownloadsWarmstartSnapshot? _startupDownloadsWarmstart;
    private DownloadsWarmstartView _downloadsWarmstartView = DownloadsWarmstartView.Default;
    private WarmstartStore? _downloadsWarmstartStore;
    private IDisposable? _downloadsWarmstartModel;
    private Task _downloadsWarmstartRead = Task.CompletedTask;
    private long _downloadsReadyRevision;
    private bool _legacyDownloadsCacheRetired;
    private DownloadsWarmstartDiagnostics? _downloadsWarmstartDiagnostics;
    private bool _downloadsWarmstartClosed;
    private bool _startupDownloadsWarmstartPending;
    private long _downloadsWarmstartReadAttempts;
    internal StartupPreviewSnapshot? StartupPreview => Volatile.Read(ref _startupPreview);
    internal DownloadsWarmstartSnapshot? StartupDownloadsWarmstart => Volatile.Read(ref _startupDownloadsWarmstart);
    // A stored warmstart is expected and has not been resolved yet, so the Downloads surface
    // must not claim a brand-new profile while the reader retries a briefly held profile monitor.
    internal bool StartupDownloadsWarmstartPending => Volatile.Read(ref _startupDownloadsWarmstartPending);
    internal bool CanRememberDownloadsWarmstart => _downloadsWarmstartStore != null && State == DesktopSessionState.Ready
        && Config.SaveUrlsOnExit;
    internal event Action? StartupPreviewChanged;
    internal Func<CancellationToken, Task>? AfterStartupPreviewForTests { get; set; }
    internal Action? AfterDownloadsWarmstartReadForTests { get; set; }

    // Test-only reader seam for platform/error-path coverage. The production path
    // always uses StartupPreviewStore; this seam must never become an authority source.
    internal Func<CancellationToken, StartupPreviewSnapshot?>? StartupPreviewReadForTests { get; set; }

    internal void SeedDownloadsWarmstartForTests(ReadOnlyMemory<byte> payload)
    {
        lock (_lifecycle)
        {
            if (_state != DesktopSessionState.Starting || _startTask != null)
                throw new InvalidOperationException("The startup display fixture must precede restoration.");
            Volatile.Write(ref _startupDownloadsWarmstart,
                Config.SaveUrlsOnExit && Config.WarmstartCacheLimitMiB > 0
                    ? DownloadsWarmstartSection.Decode(payload, CancellationToken.None) : null);
        }
    }

    private void StartDownloadsWarmstartRead(ProfileAdmissionToken admission, CancellationToken token)
    {
        _downloadsWarmstartDiagnostics = new DownloadsWarmstartDiagnostics(_logger, System.Diagnostics.Stopwatch.GetTimestamp());
        try
        {
            if (ProfileManifest.Read(ProfileDirectory) is not { } manifest)
            {
                RecordDownloadsWarmstartMiss("missing");
                return;
            }
            _downloadsWarmstartStore = new WarmstartStore(_profileLease, manifest.ProfileId, manifest.Generation, Config);
            _downloadsWarmstartStore.CheckpointPersisted += RetireLegacyDownloadsCache;
        }
        catch (Exception error) when (IsWarmstartCacheError(error))
        {
            _logger.Debug(error, "Downloads warmstart initialization failed.");
            RecordDownloadsWarmstartMiss("init");
            return;
        }

        if (_downloadsWarmstartStore is not { } store)
        {
            RecordDownloadsWarmstartMiss("missing");
            return;
        }
        // A brand-new profile has nothing to restore; only an existing profile suppresses the
        // "Restoring session…" placeholder while the reader waits for a briefly held monitor.
        Volatile.Write(ref _startupDownloadsWarmstartPending, Config.Origin != ProfileOrigin.ConfirmedNew
            && Config.SaveUrlsOnExit && Config.WarmstartCacheLimitMiB > 0 && !Config.StartInTray);
        _downloadsWarmstartRead = ReadDownloadsWarmstartAsync(store, admission, token);
    }

    private async Task ReadDownloadsWarmstartAsync(WarmstartStore store, ProfileAdmissionToken admission, CancellationToken token)
    {
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        IDisposable? reservation = null;
        try
        {
            if (!Config.SaveUrlsOnExit || Config.WarmstartCacheLimitMiB == 0)
            {
                store.ApplySettings(Config, admission);
                new StartupPreviewStore(ProfileDirectory, _profileLease).DeleteAdmitted(admission);
                RecordDownloadsWarmstartMiss("disabled");
                return;
            }
            if (Config.StartInTray)
            {
                RecordDownloadsWarmstartMiss("tray");
                return;
            }

            DownloadsWarmstartSnapshot? snapshot = null;
            WarmstartRead result = await WarmstartReadRetry.ReadAsync(
                () =>
                {
                    Interlocked.Increment(ref _downloadsWarmstartReadAttempts);
                    DownloadsWarmstartSnapshot? decoded = null;
                    WarmstartRead read = store.TryRead(DownloadsWarmstartSection.Name, DownloadsWarmstartSection.Schema, token,
                        payload => (decoded = DownloadsWarmstartSection.Decode(payload, token)) != null, displayOnly: true);
                    if (read.IsHit) snapshot = decoded;
                    return read;
                },
                () => Volatile.Read(ref _downloadsWarmstartClosed)
                    || State is not (DesktopSessionState.Starting or DesktopSessionState.Ready),
                token).ConfigureAwait(false);

            AfterDownloadsWarmstartReadForTests?.Invoke();
            if (snapshot != null)
            {
                reservation = store.TryReserveModelBytes(checked(result.Payload.Length * 3));
                if (reservation == null)
                {
                    snapshot = null;
                    result = WarmstartRead.Miss(WarmstartMissReason.TooLarge);
                }
            }
            StartupPreviewSnapshot? legacy = result.Header == null && result.Reason == WarmstartMissReason.Missing
                ? new StartupPreviewStore(ProfileDirectory, _profileLease).Load(token) : null;
            bool published = false;
            lock (_lifecycle)
            {
                // A late hit still binds while no live list owns the surface. Once the UI reports
                // that live rows are displayed, the closed flag prevents any resurrection.
                if (!token.IsCancellationRequested && !Volatile.Read(ref _downloadsWarmstartClosed)
                    && _state is DesktopSessionState.Starting or DesktopSessionState.Ready)
                {
                    Volatile.Write(ref _startupDownloadsWarmstart, snapshot);
                    Volatile.Write(ref _startupPreview, legacy);
                    if (snapshot != null)
                    {
                        _downloadsWarmstartModel = reservation;
                        reservation = null;
                    }
                    published = snapshot != null || legacy != null;
                }
            }
            if (published) NotifyStartupPreviewChanged();
            // A published hit is logged as "bound" by the UI once it owns the rows. Every other
            // outcome is one final miss with a concrete reason.
            if (snapshot == null || !published)
                RecordDownloadsWarmstartMiss(Volatile.Read(ref _downloadsWarmstartClosed) ? "superseded"
                    : token.IsCancellationRequested || State is not (DesktopSessionState.Starting or DesktopSessionState.Ready)
                        ? "cancelled" : MissReasonText(result));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { RecordDownloadsWarmstartMiss("cancelled"); }
        catch (InvalidOperationException) when (_profileLease.Admission.Phase != ProfileAdmissionPhase.Starting) { RecordDownloadsWarmstartMiss("cancelled"); }
        catch (Exception error) when (IsWarmstartCacheError(error))
        {
            _logger.Debug(error, "Downloads warmstart unavailable.");
            RecordDownloadsWarmstartMiss("io");
        }
        finally
        {
            // A published hit keeps suppressing the "new profile" placeholder until the UI
            // binds or retires it; a miss resolves the expectation immediately.
            if (Volatile.Read(ref _startupDownloadsWarmstart) is null)
                Volatile.Write(ref _startupDownloadsWarmstartPending, false);
            reservation?.Dispose();
        }
    }

    internal void RecordDownloadsWarmstartBound(int rows)
    {
        Volatile.Write(ref _startupDownloadsWarmstartPending, false);
        _downloadsWarmstartDiagnostics?.TryRecordBound(rows, (int)Interlocked.Read(ref _downloadsWarmstartReadAttempts));
    }

    internal void RecordDownloadsWarmstartMiss(string reason) =>
        _downloadsWarmstartDiagnostics?.TryRecordMiss(reason);

    private static string MissReasonText(WarmstartRead read) => read.Reason switch
    {
        WarmstartMissReason.TooLarge => "too-large",
        WarmstartMissReason.LeaseBusy => "lease-busy",
        WarmstartMissReason.Missing => "missing",
        WarmstartMissReason.Disabled => "disabled",
        WarmstartMissReason.Schema => "schema",
        WarmstartMissReason.Identity => "identity",
        WarmstartMissReason.Hash => "hash",
        WarmstartMissReason.Parse => "parse",
        WarmstartMissReason.Io => "io",
        _ => "unknown"
    };

    private void RetireLegacyDownloadsCache(string section, ProfileAdmissionToken admission)
    {
        if (section != DownloadsWarmstartSection.Name) return;
        MeowChan.Diagnostics.PerformanceDiagnostics.Record("startup.warmstart-write", section);
        if (_legacyDownloadsCacheRetired) return;
        try
        {
            new StartupPreviewStore(ProfileDirectory, _profileLease).DeleteAdmitted(admission);
            _legacyDownloadsCacheRetired = true;
        }
        catch (Exception error) when (IsWarmstartCacheError(error))
        {
            _logger.Debug(error, "Legacy Downloads preview could not be retired.");
        }
    }

    internal void RetireStartupDownloadsWarmstart(DownloadsWarmstartSnapshot? consumed = null)
    {
        IDisposable? reservation;
        lock (_lifecycle)
        {
            if (consumed != null && !ReferenceEquals(consumed, _startupDownloadsWarmstart)) return;
            // The live list owns the surface now; a reader that is still retrying must not
            // republish into it, and a hit the UI never displayed is a diagnostic miss.
            Volatile.Write(ref _downloadsWarmstartClosed, true);
            Volatile.Write(ref _startupDownloadsWarmstartPending, false);
            Volatile.Write(ref _startupDownloadsWarmstart, null);
            reservation = _downloadsWarmstartModel;
            _downloadsWarmstartModel = null;
        }
        reservation?.Dispose();
        RecordDownloadsWarmstartMiss("superseded");
    }

    private static bool IsWarmstartCacheError(Exception error) => error is InvalidDataException or IOException
        or UnauthorizedAccessException or PlatformNotSupportedException or System.Text.Json.JsonException or ArgumentException;

    private void NotifyStartupPreviewChanged()
    {
        foreach (Action observer in StartupPreviewChanged?.GetInvocationList() ?? Array.Empty<Delegate>())
            try { observer(); } catch (Exception error) { _logger.Debug(error, "Startup preview observer failed."); }
    }

    internal void RememberDownloadsWarmstartView(DownloadsWarmstartView view, bool pageChanged)
    {
        if (!CanRememberDownloadsWarmstart) return;
        DownloadsWarmstartView previous = Volatile.Read(ref _downloadsWarmstartView);
        if ((previous with { Selected = view.Selected }) == view && previous.Selected.SequenceEqual(view.Selected)) return;
        Volatile.Write(ref _downloadsWarmstartView, view);
        OfferDownloadsWarmstart(Projection);
        if (pageChanged) FlushDownloadsWarmstart();
    }

    internal void FlushDownloadsWarmstart()
    {
        WarmstartStore store;
        CancellationToken token;
        lock (_lifecycle)
        {
            if (_disposed || _state != DesktopSessionState.Ready || !Config.SaveUrlsOnExit
                || _downloadsWarmstartStore is not { } current) return;
            store = current;
            token = _startupCancellation.Token;
        }
        OpenActions.Start(() => store.Writer.FlushAsync(token), "startup.warmstart-flush");
    }

    private void OfferDownloadsWarmstart(DesktopSessionProjection projection)
    {
        if (_downloadsWarmstartStore is not { } store || projection.View.State != DesktopSessionState.Ready
            || projection.IsStale || projection.Version != Volatile.Read(ref _downloadsReadyRevision)
            || !Config.SaveUrlsOnExit) return;
        Config confirmed = Volatile.Read(ref _confirmedConfig) ?? Config;
        WarmstartBudget budget = WarmstartBudget.FromConfig(confirmed);
        int limit = (int)Math.Min(budget.CacheBytes, Math.Min(budget.SectionBytes, budget.MemoryBytes / 4));
        if (limit == 0) return;
        DownloadsWarmstartView view = Volatile.Read(ref _downloadsWarmstartView);
        DateTimeOffset captured = DateTimeOffset.UtcNow;
        store.Writer.Offer(DownloadsWarmstartSection.Name, DownloadsWarmstartSection.Schema,
            FormattableString.Invariant($"{projection.Epoch}/{projection.Version}"),
            () => DownloadsWarmstartSection.Capture(projection, view, limit, captured));
    }

    private void CommitDownloadsSettings(Config candidate, ProfileAdmissionToken admission)
    {
        bool revokeLegacy = Config.SaveUrlsOnExit && !candidate.SaveUrlsOnExit
            || Config.WarmstartCacheLimitMiB > 0 && candidate.WarmstartCacheLimitMiB == 0;
        void Persist()
        {
            if (revokeLegacy)
            {
                new StartupPreviewStore(ProfileDirectory, _profileLease).DeleteAdmitted(admission);
                RetireStartupDownloadsWarmstart();
                Volatile.Write(ref _startupPreview, null);
                _startupPreviewCheckpoint = null;
            }
            candidate.SaveConfigAdmitted(ProfileDirectory, admission);
        }
        if (_downloadsWarmstartStore is { } store && WarmstartBudget.FromConfig(Config) != WarmstartBudget.FromConfig(candidate))
            store.CommitSettings(candidate, Persist, admission);
        else Persist();
    }

    // Keep ownership of the session monitor inside a synchronous call. The
    // caller handles cancellation and notifies observers only after it returns.
    private bool TryPublishStartupPreview(StartupPreviewSnapshot? preview, CancellationToken cancellationToken)
    {
        lock (_lifecycle)
        {
            if (_state != DesktopSessionState.Starting || cancellationToken.IsCancellationRequested) return false;
            Volatile.Write(ref _startupPreview, preview);
            return true;
        }
    }

    private async Task LoadStartupPreviewAsync(CancellationToken cancellationToken)
    {
        if (Config.SaveUrlsOnExit && Config.WarmstartCacheLimitMiB > 0 && !Config.StartInTray
            && (_downloadsWarmstartStore == null || StartupPreviewReadForTests != null))
        {
            try
            {
                StartupPreviewSnapshot? preview = StartupPreviewReadForTests is { } read
                    ? read(cancellationToken)
                    : new StartupPreviewStore(ProfileDirectory, _profileLease).Load(cancellationToken);
                if (!TryPublishStartupPreview(preview, cancellationToken))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return;
                }
                if (preview != null) NotifyStartupPreviewChanged();
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.Text.Json.JsonException or ArgumentException)
            {
                // A disposable display cache is never an authoritative recovery dependency.
                _logger.Debug("Startup preview unavailable ({Kind}); normal restoration continues.", error.GetType().Name);
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (AfterStartupPreviewForTests is { } barrier) await barrier(cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    // Called before Stopping, while holding the lifecycle lock. No I/O on this path.
    private void CaptureStartupPreviewCheckpoint()
    {
        DesktopSessionProjection projection = Projection;
        if (_downloadsWarmstartStore != null)
        {
            OfferDownloadsWarmstart(projection);
            return;
        }
        if (!Config.SaveUrlsOnExit || Config.WarmstartCacheLimitMiB == 0 || _state != DesktopSessionState.Ready || projection.IsStale
            || projection.View.State != DesktopSessionState.Ready) return;
        // At most256 rows/128 chars per label: even fully JSON-escaped labels fit the1MiB store cap.
        const int checkpointRows = 256;
        static string Label(string? value)
        {
            string text = new((value ?? string.Empty).Where(c => !char.IsControl(c)).Take(129).ToArray());
            if (text.Length <= 128) return text;
            int length = char.IsHighSurrogate(text[126]) ? 126 : 127;
            return text[..length] + "…";
        }
        // Display-only keys: plain ASCII, short. Anything else is stored as unknown (empty), never altered.
        static string Key(string? value, int limit) =>
            value is { Length: > 0 } text && text.Length <= limit && text.All(c => c is > ' ' and < '\u007f') ? text : string.Empty;
        List<StartupPreviewRow> rows = new();
        foreach (DesktopThreadEntry entry in projection.View.Threads.Take(checkpointRows))
        {
            int completed = Math.Max(0, entry.Snapshot.CompletedMedia), known = Math.Max(completed, entry.Snapshot.KnownMedia);
            rows.Add(new(false, Label(entry.HostName), Label(entry.Snapshot.Id.Board), Label(entry.Snapshot.Title), known, completed,
                Key(entry.Snapshot.Url, 200), Key(entry.Snapshot.Id.Thread, 32)));
        }
        foreach (DesktopBoardEntry entry in projection.View.Boards.Take(checkpointRows - rows.Count))
            rows.Add(new(true, Label(entry.HostName), Label(entry.Snapshot.Id.Board), Label(entry.Snapshot.Name), 0, 0));
        _startupPreviewCheckpoint = new(DateTimeOffset.UtcNow, projection.View.Threads.Count, projection.View.Boards.Count, rows.AsReadOnly());
    }

    // Instance-local observers forwarded to the real checkpoint store, inside its pin.
    internal Action<ProfileAdmissionToken>? BeforeStartupPreviewAdmittedSaveMutationForTests { get; set; }
    internal Action<ProfileAdmissionToken>? AfterStartupPreviewAdmittedSaveMutationForTests { get; set; }

    private async Task FlushDownloadsWarmstartAsync(ProfileAdmissionToken admission)
    {
        if (_downloadsWarmstartStore is { } store)
            await store.Writer.FlushTerminalAsync(admission, CancellationToken.None).ConfigureAwait(false);
        else SaveStartupPreviewCheckpoint(admission);
    }

    // The Terminal-Use owns this complete synchronous operation. Validation is
    // outside the non-authoritative cache catch; missing authority is not a cache warning.
    private void SaveStartupPreviewCheckpoint(ProfileAdmissionToken admission)
    {
        Config.EnsureOrdinaryWritesAllowed();
        _profileLease.Admission.RunWithToken(admission, () =>
        {
            if (!Config.SaveUrlsOnExit || _startupPreviewCheckpoint is not { } snapshot) return false;
            try
            {
                var store = new StartupPreviewStore(ProfileDirectory, _profileLease)
                {
                    BeforeAdmittedSaveMutationForTests = BeforeStartupPreviewAdmittedSaveMutationForTests,
                    AfterAdmittedSaveMutationForTests = AfterStartupPreviewAdmittedSaveMutationForTests
                };
                store.SaveAdmitted(snapshot, admission);
            }
            catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException or PlatformNotSupportedException or System.Text.Json.JsonException or ArgumentException)
            { _logger.Debug("Startup preview checkpoint not saved ({Kind}).", error.GetType().Name); }
            return true;
        }, ProfileAdmissionKind.Ordinary);
    }
}
