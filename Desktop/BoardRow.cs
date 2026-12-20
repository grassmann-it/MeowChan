using System;
using System.ComponentModel;
using System.Collections.Generic;
using MeowChan.Desktop.Localization;
using MeowChan.Http;

namespace MeowChan.Desktop;

/// <summary>Passive board binding state. Its owner applies snapshots on the desktop dispatcher.</summary>
public sealed class BoardRow : INotifyPropertyChanged, IDisposable
{
    private bool _disposed;
    private string? _presentationLanguage;
    // Initialize replaces this immutable list even when reloading the same language.
    private IReadOnlyList<LanguageInfo>? _presentationLanguages;

    public long WatchId { get; }
    public BoardSnapshot Snapshot { get; private set; }
    public string Url => Snapshot.Url;
    public string BoardCode => Snapshot.Id.Board;
    public string HostName { get; private set; } = string.Empty;
    public string NiceName { get; private set; } = string.Empty;
    public int? WatchedThreads { get; private set; }
    public int? IntervalSeconds { get; private set; }
    public string ThreadsText => WatchedThreads?.ToString("N0", Texts.Culture) ?? "—";
    public string IntervalText => IntervalSeconds is { } seconds
        ? Texts.T("perf.duration.seconds", seconds.ToString("N0", Texts.Culture)) : "—";
    public string Status { get; private set; } = string.Empty;
    public string ErrorDetails { get; private set; } = string.Empty;
    public string DownloadDirectory { get; private set; } = string.Empty;
    /// <summary>Precomputed problem flag for status filtering.</summary>
    public bool HasProblem { get; private set; }
    /// <summary>Precomputed waiting flag for status filtering.</summary>
    public bool IsWaitingStatus { get; private set; }
    public bool StatusDotError => HasProblem;
    public bool StatusDotWarning => IsWaitingStatus;
    public bool StatusDotSuccess => !StatusDotError && !StatusDotWarning;

    public event PropertyChangedEventHandler? PropertyChanged;

    internal static string DisplayName(string code, string name) =>
        name.Equals($"/{code}/ - {code}", StringComparison.OrdinalIgnoreCase) ? $"/{code}/" : name;

    public BoardRow(DesktopBoardEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        WatchId = entry.WatchId;
        Snapshot = entry.Snapshot;
        UpdateSnapshot(entry);
    }

    public void UpdateSnapshot(DesktopBoardEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (_disposed)
        {
            return;
        }

        if (entry.WatchId != WatchId)
            throw new ArgumentException("A row cannot be rebound to another watch lifetime.", nameof(entry));
        BoardSnapshot snapshot = entry.Snapshot;
        bool unchanged = _presentationLanguage == Texts.Language
            && WatchedThreads == entry.WatchedThreads && IntervalSeconds == entry.IntervalSeconds
            && ReferenceEquals(_presentationLanguages, Texts.Languages)
            && HostName == entry.HostName && NiceName == entry.BoardName && Snapshot == snapshot;
        Snapshot = snapshot;
        if (unchanged) return;
        _presentationLanguage = Texts.Language;
        _presentationLanguages = Texts.Languages;
        HostName = entry.HostName;
        NiceName = entry.BoardName;
        WatchedThreads = entry.WatchedThreads;
        IntervalSeconds = entry.IntervalSeconds;
        DownloadDirectory = snapshot.DownloadDirectory;
        string? request = RequestStatus.Format(snapshot.RequestProgress);
        // Same headline and inspector text as threads, Diagnostics and Sources (DiagnosticFailurePresentation).
        Status = snapshot.LastCheckFailure is not FailureInfo failure ? request ?? Texts.T("status.monitoring")
            : Texts.T("status.error") + (request == null ? string.Empty : " · " + request)
                + " · " + DiagnosticFailurePresentation.Headline(failure, DiagnosticOperation.Board);
        ErrorDetails = snapshot.LastCheckFailure is FailureInfo detail
            ? DiagnosticFailurePresentation.Inspector(detail, DiagnosticOperation.Board) : string.Empty;
        HasProblem = snapshot.LastCheckFailure != null;
        IsWaitingStatus = !HasProblem
            && snapshot.RequestProgress?.Phase is RequestPolicyPhase.WaitingForAdmission or RequestPolicyPhase.Cooldown;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }

    public void Dispose()
    {
        _disposed = true;
    }
}
