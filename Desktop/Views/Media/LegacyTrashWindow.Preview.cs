using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using Serilog;
using SkiaSharp;

namespace MeowChan.Desktop;

internal sealed partial class LegacyTrashWindow
{
    private const double DefaultPreviewWidthDip = 128;
    private const double DefaultPreviewHeightDip = 96;
    private const double LargePreviewWidthDip = 200;
    private const double LargePreviewHeightDip = 150;
    private const double LargePreviewWindowWidth = 640;
    private const double LargePreviewWindowHeight = 560;
    private bool _largePreview;
    private const double CompactPreviewWidthDip = 96;
    private const double CompactPreviewHeightDip = 72;
    private const double CompactPreviewWindowWidth = 540;
    private const double NarrowStackWindowWidth = 420;
    private const int PreviewImageDecodeWidth = 240;
    private const int PreviewImageDecodeHeight = 180;
    private const int PreviewPosterDecodeWidth = MediaTileThumbnails.PosterWidth * 2;
    private const int PreviewPosterDecodeHeight = MediaTileThumbnails.PosterHeight * 2;
    private const int WindowsPathNotFoundHResult = unchecked((int)0x80070003);

    internal enum PreviewStatus
    {
        None,
        Loading,
        Image,
        VideoPoster,
        Hidden,
        Missing,
        Unavailable,
        VideoUnavailable
    }

    private sealed record PreviewKey(
        Guid Id,
        LegacyTrashPhase Phase,
        string Root,
        string StageName,
        string OriginalName,
        string Sha256,
        long Length,
        long BoundaryRevision);

    private readonly record struct PreviewResult(PreviewStatus Status, Bitmap? Bitmap = null, TimeSpan? Duration = null);

    private readonly Border _previewHost = new()
    {
        Name = "LegacyTrashPreview",
        Width = DefaultPreviewWidthDip,
        Height = DefaultPreviewHeightDip,
        ClipToBounds = true,
        BorderThickness = new Thickness(1),
        HorizontalAlignment = HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        Focusable = false,
        IsTabStop = false,
        [!Border.BackgroundProperty] = new DynamicResourceExtension(WorkspaceTokens.LoadingPlaceholder),
        [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Border"),
        [!Border.CornerRadiusProperty] = new DynamicResourceExtension(WorkspaceTokens.RadiusControl)
    };
    private readonly Image _previewImage = new()
    {
        Name = "LegacyTrashPreviewImage",
        Stretch = Stretch.Uniform,
        StretchDirection = StretchDirection.DownOnly,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Focusable = false,
        IsTabStop = false,
        IsVisible = false
    };
    private readonly MediaBadgeView _previewBadges = new()
    {
        Name = "LegacyTrashPreviewBadges",
        Options = new MediaBadgeOptions(PlayMark: MediaPlayMarkMode.None, Anchor: MediaBadgeAnchor.Slot),
        HorizontalAlignment = HorizontalAlignment.Stretch,
        VerticalAlignment = VerticalAlignment.Stretch,
        IsHitTestVisible = false,
        Focusable = false,
        IsTabStop = false
    };
    private readonly ContentControl _previewPlaceholderIcon = new()
    {
        Name = "LegacyTrashPreviewPlaceholderIcon",
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
        Focusable = false,
        IsTabStop = false
    };
    private readonly TextBlock _previewPlaceholderText = new TextBlock
    {
        Name = "LegacyTrashPreviewPlaceholderText",
        HorizontalAlignment = HorizontalAlignment.Center,
        TextAlignment = TextAlignment.Center,
        TextWrapping = TextWrapping.Wrap,
        MaxLines = 3,
        TextTrimming = TextTrimming.CharacterEllipsis,
        Focusable = false,
        IsTabStop = false
    }.CaptionText();
    private readonly StackPanel _previewPlaceholder = new()
    {
        Name = "LegacyTrashPreviewPlaceholder",
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(WorkspaceMetrics.Space8),
        Spacing = WorkspaceMetrics.Space4,
        Focusable = false,
        IsTabStop = false,
        [!TextElement.ForegroundProperty] = new DynamicResourceExtension(WorkspaceTokens.EmptyStateText)
    };
    private readonly Grid _detailHeader = new()
    {
        Name = "LegacyTrashDetailHeader",
        ColumnDefinitions = new ColumnDefinitions("Auto,*"),
        ColumnSpacing = WorkspaceMetrics.Space12
    };
    private readonly Dictionary<string, Control> _previewIcons = new(StringComparer.Ordinal);
    private readonly ReaderMediaFollowThrottle _previewThrottle = new();
    private readonly Stopwatch _previewClock = Stopwatch.StartNew();
    private DispatcherTimer? _previewFollowTimer;
    [SuppressMessage("Usage", "CA2213", Justification = "LoadPreviewAsync owns and disposes its linked token source in using.")]
    private CancellationTokenSource? _previewCts;
    [SuppressMessage("Usage", "CA2213", Justification = "Leased from MediaTileThumbnails.Cache and released via MediaTileThumbnails.Release in ReleasePreviewBitmap.")]
    private Bitmap? _previewBitmap;
    private Task _previewTask = Task.CompletedTask;
    private readonly List<Task> _previewReads = [];
    private PreviewKey? _previewKey;
    private long _previewRequest;
    private PreviewStatus _previewStatus = PreviewStatus.None;
    private SavedMediaKind _previewKind = SavedMediaKind.Unknown;
    private string _previewFileName = string.Empty;
    private TimeSpan? _previewDuration;

    internal PreviewStatus CurrentPreviewStatusForTests => _previewStatus;
    internal Bitmap? CurrentPreviewBitmapForTests => _previewBitmap;
    internal Task PreviewTaskForTests => _previewTask;
    internal Func<Stream, string?, CancellationToken, Task<byte[]?>>? VideoPosterDecoderForTests { get; set; }

    private void InitializePreview()
    {
        AutomationProperties.SetAutomationId(_previewHost, _previewHost.Name!);
        AutomationProperties.SetAutomationId(_previewImage, _previewImage.Name!);
        AutomationProperties.SetAutomationId(_previewPlaceholder, _previewPlaceholder.Name!);
        AutomationProperties.SetAutomationId(_previewPlaceholderText, _previewPlaceholderText.Name!);
        _previewPlaceholder.Children.Add(_previewPlaceholderIcon);
        _previewPlaceholder.Children.Add(_previewPlaceholderText);
        _previewHost.Child = new Grid
        {
            Children = { _previewImage, _previewBadges, _previewPlaceholder }
        };
        _detailHeader.Children.Add(_previewHost);
        _detailHeader.Children.Add(_details);
        Grid.SetColumn(_details, 1);
        SizeChanged += (_, _) => ArrangeDetailHeader();
        Opened += (_, _) => ArrangeDetailHeader();
        ArrangeDetailHeader();
    }

    private void ArrangeDetailHeader()
    {
        double width = ClientSize.Width > 0 ? ClientSize.Width : Width;
        bool stacked = width > 0 && width < NarrowStackWindowWidth;
        double height = ClientSize.Height > 0 ? ClientSize.Height : Height;
        bool compact = (width > 0 && width < CompactPreviewWindowWidth) || (height > 0 && height < 510);
        bool wantsLarge = width >= LargePreviewWindowWidth && height >= LargePreviewWindowHeight;
        double largeCap = double.PositiveInfinity;
        _largePreview = wantsLarge && CanFitLargeDetail(out largeCap);
        double targetWidth = _largePreview ? LargePreviewWidthDip : compact ? CompactPreviewWidthDip : DefaultPreviewWidthDip;
        double targetHeight = _largePreview ? LargePreviewHeightDip : compact ? CompactPreviewHeightDip : DefaultPreviewHeightDip;
        bool previewResized = Math.Abs(_previewHost.Width - targetWidth) > 0.5 || Math.Abs(_previewHost.Height - targetHeight) > 0.5;
        if (previewResized)
        {
            _previewHost.Width = targetWidth;
            _previewHost.Height = targetHeight;
        }
        UpdateDetailRow(_largePreview ? largeCap : double.PositiveInfinity);
        bool currentlyStacked = _detailHeader.RowDefinitions.Count == 2;
        if (stacked != currentlyStacked || _detailHeader.RowDefinitions.Count == 0)
        {
            if (stacked)
            {
                _detailHeader.ColumnDefinitions = new ColumnDefinitions("*");
                _detailHeader.RowDefinitions = new RowDefinitions("Auto,Auto");
                _detailHeader.RowSpacing = WorkspaceMetrics.Space8;
                _detailHeader.ColumnSpacing = 0;
                Grid.SetColumn(_previewHost, 0);
                Grid.SetRow(_previewHost, 0);
                Grid.SetColumn(_details, 0);
                Grid.SetRow(_details, 1);
            }
            else
            {
                _detailHeader.ColumnDefinitions = new ColumnDefinitions("Auto,*");
                _detailHeader.RowDefinitions = new RowDefinitions("Auto");
                _detailHeader.RowSpacing = 0;
                _detailHeader.ColumnSpacing = WorkspaceMetrics.Space12;
                Grid.SetColumn(_previewHost, 0);
                Grid.SetRow(_previewHost, 0);
                Grid.SetColumn(_details, 1);
                Grid.SetRow(_details, 0);
            }
        }
        if (previewResized) UpdatePreviewBadges();
    }

    private void InvalidatePreview()
    {
        _previewKey = null;
        _previewThrottle.Reset();
    }

    private void UpdatePreviewForSelection(LegacyTrashEntry? entry)
    {
        if (entry == null)
        {
            _detailHeader.IsVisible = false;
            ClearPreview();
            return;
        }

        _detailHeader.IsVisible = true;
        PreviewKey key = KeyFor(entry);
        if (key == _previewKey) return;
        if (_busy)
        {
            ClearPreview();
            return;
        }

        CancelInFlightPreview();
        ReleasePreviewBitmap();
        _previewKey = key;
        _previewFileName = entry.Snapshot.Original.Name;
        _previewKind = SavedMediaTypes.Classify(_previewFileName);
        _previewDuration = null;
        AutomationProperties.SetName(_previewHost, Texts.T("legacyTrash.preview", _previewFileName));
        if (_actions.LocalPreview?.IsActive == true)
        {
            ShowHiddenPreview();
            return;
        }
        ShowPreviewPlaceholder(PreviewStatus.Loading, PlaceholderIconFor(_previewKind), Texts.T("legacyTrash.previewLoading"));

        long now = _previewClock.ElapsedMilliseconds;
        if (_previewThrottle.Request(now))
        {
            StartPreviewLoad(entry, key);
            return;
        }

        DispatcherTimer timer = _previewFollowTimer ??= CreatePreviewFollowTimer();
        timer.Stop();
        timer.Interval = TimeSpan.FromMilliseconds(_previewThrottle.Remaining(now));
        timer.Start();
    }

    private void RefreshPreviewPrivacy()
    {
        if (_closed) return;
        ClearPreview();
        ResumePreviewIfNeeded();
    }

    internal void RefreshBooruPreviewPrivacy()
    {
        if (Selected is { } entry && LegacyTrashSelection.TryReadOwner(entry, out LegacyTrashOwner? owner)
            && owner != null && (owner.BooruPostId != null || BooruMediaIdentity.IsProviderNamespace(owner.Entry.Thread)))
            RefreshPreviewPrivacy();
    }

    private DispatcherTimer CreatePreviewFollowTimer()
    {
        DispatcherTimer timer = new();
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            if (_closed || _disposed || !_previewThrottle.Tick(_previewClock.ElapsedMilliseconds)) return;
            if (Selected is not { } current) return;
            PreviewKey key = KeyFor(current);
            if (key == _previewKey && _previewStatus == PreviewStatus.Loading)
                StartPreviewLoad(current, key);
        };
        return timer;
    }

    private void StartPreviewLoad(LegacyTrashEntry entry, PreviewKey key)
    {
        CancelInFlightPreview();
        if (_closed || _disposed || _busy) return;
        long request = ++_previewRequest;
        string? posterCacheDirectory = _actions.PosterCacheDirectory;
        Func<Stream, string?, CancellationToken, Task<byte[]?>>? customVideoDecoder = VideoPosterDecoderForTests;
        _previewTask = OpenActions.StartObserved(
            () => LoadPreviewAsync(entry, key, request, posterCacheDirectory, customVideoDecoder),
            "legacy-trash.preview");
        _previewReads.RemoveAll(static task => task.IsCompleted);
        if (!_previewTask.IsCompleted) _previewReads.Add(_previewTask);
    }

    private async Task LoadPreviewAsync(
        LegacyTrashEntry entry,
        PreviewKey key,
        long request,
        string? posterCacheDirectory,
        Func<Stream, string?, CancellationToken, Task<byte[]?>>? customVideoDecoder)
    {
        using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _previewCts = cts;
        PreviewResult result = default;
        try
        {
            result = await Task.Run(async () =>
            {
                bool Allowed() => _actions.AllowsPreview?.Invoke(entry, cts.Token) != false;
                if (!Allowed()) return new PreviewResult(PreviewStatus.Hidden);
                PreviewResult loaded = await LoadPreviewCoreAsync(entry, posterCacheDirectory, customVideoDecoder, cts.Token)
                    .ConfigureAwait(false);
                if (loaded.Bitmap is not { } bitmap) return loaded;
                bool publish = false;
                try
                {
                    publish = !cts.IsCancellationRequested && Allowed();
                    return publish ? loaded : new PreviewResult(PreviewStatus.Hidden);
                }
                finally
                {
                    if (!publish) MediaTileThumbnails.Release(bitmap);
                }
            }, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Could not load legacy trash preview.");
            result = new PreviewResult(SavedMediaTypes.Classify(entry.Snapshot.Original.Name) == SavedMediaKind.Video
                ? PreviewStatus.VideoUnavailable : PreviewStatus.Unavailable);
        }
        finally
        {
            if (ReferenceEquals(_previewCts, cts)) _previewCts = null;
        }

        if (_closed || _disposed || request != _previewRequest || key != _previewKey || Selected?.Id != entry.Id
            || _boundaryRevision != key.BoundaryRevision)
        {
            if (result.Bitmap is { } stale) MediaTileThumbnails.Release(stale);
            return;
        }

        if (_actions.LocalPreview?.IsActive == true)
        {
            if (result.Bitmap is { } protectedBitmap) MediaTileThumbnails.Release(protectedBitmap);
            ShowHiddenPreview();
            return;
        }
        ApplyPreviewResult(entry, result);
    }

    private void ApplyPreviewResult(LegacyTrashEntry entry, PreviewResult result)
    {
        if (result.Bitmap is { } bitmap)
        {
            ReleasePreviewBitmap();
            _previewBitmap = bitmap;
            _previewStatus = result.Status;
            _previewDuration = result.Duration;
            _previewImage.Source = bitmap;
            _previewImage.IsVisible = true;
            _previewPlaceholder.IsVisible = false;
            ToolTip.SetTip(_previewHost, entry.Snapshot.Original.Name);
            UpdatePreviewBadges();
            return;
        }

        ReleasePreviewBitmap();
        switch (result.Status)
        {
            case PreviewStatus.Hidden:
                ShowHiddenPreview();
                break;
            case PreviewStatus.Missing:
                ShowPreviewPlaceholder(PreviewStatus.Missing, "x-circle", Texts.T("legacyTrash.previewMissing"));
                break;
            case PreviewStatus.VideoUnavailable:
                ShowPreviewPlaceholder(PreviewStatus.VideoUnavailable, "film", Texts.T("legacyTrash.previewVideoUnavailable"));
                break;
            default:
                ShowPreviewPlaceholder(PreviewStatus.Unavailable, PlaceholderIconFor(_previewKind), Texts.T("legacyTrash.previewUnavailable"));
                break;
        }
    }

    private void ShowHiddenPreview() =>
        ShowPreviewPlaceholder(PreviewStatus.Hidden, PlaceholderIconFor(_previewKind), Texts.T("booru.previewPrivacy.hidden"));

    private void ShowPreviewPlaceholder(PreviewStatus status, string iconKey, string text)
    {
        _previewStatus = status;
        _previewDuration = null;
        _previewImage.Source = null;
        _previewImage.IsVisible = false;
        _previewBadges.Clear();
        _previewPlaceholderIcon.Content = GetPreviewIcon(iconKey);
        _previewPlaceholderText.Text = text;
        _previewPlaceholder.IsVisible = true;
        ToolTip.SetTip(_previewHost, text);
    }

    private Control GetPreviewIcon(string key)
    {
        if (_previewIcons.TryGetValue(key, out Control? cached)) return cached;
        Control icon = CommandBindings.IconFromKey(key, (int)WorkspaceMetrics.IconTitle, deferMask: true);
        _previewIcons[key] = icon;
        return icon;
    }

    private static string PlaceholderIconFor(SavedMediaKind kind) => kind switch
    {
        SavedMediaKind.Video => "film",
        SavedMediaKind.Image => "image",
        _ => "file-text"
    };

    private void UpdatePreviewBadges()
    {
        if (_previewBitmap == null)
        {
            _previewBadges.Clear();
            return;
        }

        Size slot = new(_previewHost.Width, _previewHost.Height);
        if (_previewKind == SavedMediaKind.Video)
        {
            _previewBadges.Apply(new MediaBadgeState(Kind: MediaBadgeKind.Video, Duration: _previewDuration), slot, slot);
            return;
        }

        if (_previewKind == SavedMediaKind.Image
            && string.Equals(Path.GetExtension(_previewFileName), ".gif", StringComparison.OrdinalIgnoreCase))
        {
            _previewBadges.Apply(new MediaBadgeState(Kind: MediaBadgeKind.Gif), slot, slot);
            return;
        }

        _previewBadges.Clear();
    }

    private void CancelInFlightPreview()
    {
        ++_previewRequest;
        _previewFollowTimer?.Stop();
        try { _previewCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private async Task DrainPreviewReadAsync(CancellationToken token)
    {
        CancelInFlightPreview();
        if (_previewStatus == PreviewStatus.Loading) _previewKey = null;
        // A superseded request can still own a payload handle while its decoder unwinds.
        await Task.WhenAll(_previewReads).WaitAsync(TimeSpan.FromSeconds(15), token);
        _previewReads.Clear();
    }

    private void ResumePreviewIfNeeded()
    {
        if (!_closed && !_disposed && Selected is { } current && _previewKey == null)
            UpdatePreviewForSelection(current);
    }

    private void ClearPreview()
    {
        CancelInFlightPreview();
        _previewKey = null;
        _previewThrottle.Reset();
        _previewFileName = string.Empty;
        _previewKind = SavedMediaKind.Unknown;
        _previewDuration = null;
        _previewStatus = PreviewStatus.None;
        ReleasePreviewBitmap();
        _previewImage.IsVisible = false;
        _previewPlaceholder.IsVisible = false;
        _previewPlaceholderText.Text = null;
        _previewBadges.Clear();
        AutomationProperties.SetName(_previewHost, string.Empty);
        ToolTip.SetTip(_previewHost, null);
    }

    private void ReleasePreviewBitmap()
    {
        Bitmap? bitmap = Interlocked.Exchange(ref _previewBitmap, null);
        if (Dispatcher.UIThread.CheckAccess())
        {
            _previewImage.Source = null;
            _previewBadges.Clear();
        }
        if (bitmap != null) MediaTileThumbnails.Release(bitmap);
    }

    private void DisposePreview()
    {
        ++_previewRequest;
        if (Dispatcher.UIThread.CheckAccess())
            _previewFollowTimer?.Stop();
        try { _previewCts?.Cancel(); }
        catch (ObjectDisposedException) { }
        _previewKey = null;
        _previewStatus = PreviewStatus.None;
        ReleasePreviewBitmap();
    }

    private PreviewKey KeyFor(LegacyTrashEntry entry) => new(
        entry.Id,
        entry.Phase,
        entry.Snapshot.Root,
        entry.StageName,
        entry.Snapshot.Original.Name,
        entry.Snapshot.Evidence.Sha256,
        entry.Snapshot.Evidence.Length,
        _boundaryRevision);

    private static async Task<PreviewResult> LoadPreviewCoreAsync(
        LegacyTrashEntry entry,
        string? posterCacheDirectory,
        Func<Stream, string?, CancellationToken, Task<byte[]?>>? customVideoDecoder,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SavedMediaKind kind = SavedMediaTypes.Classify(entry.Snapshot.Original.Name);
        string? payloadPath = TryBuildPayloadPath(entry, out string? stageDirectory);
        if (payloadPath == null || stageDirectory == null)
            return MissingOrUnavailable(entry, kind);

        if (!IsStageDirectoryPresent(stageDirectory, out bool stageMissing))
            return stageMissing ? MissingOrUnavailable(entry, kind) : UnavailableFor(kind);

        if (kind is not (SavedMediaKind.Image or SavedMediaKind.Video))
        {
            using FileStream? probe = OpenRegularPayload(payloadPath, out bool probeMissing);
            if (probe == null) return probeMissing ? MissingOrUnavailable(entry, kind) : new PreviewResult(PreviewStatus.Unavailable);
            return new PreviewResult(PreviewStatus.Unavailable);
        }

        LegacyTrashFileEvidence evidence = entry.Snapshot.Evidence;
        if (evidence.Length <= 0 || evidence.Sha256 is not { Length: 64 } sha || !sha.All(char.IsAsciiHexDigit))
        {
            using FileStream? probe = OpenRegularPayload(payloadPath, out bool probeMissing);
            return probe == null && probeMissing ? MissingOrUnavailable(entry, kind) : UnavailableFor(kind);
        }

        string shaLower = sha.ToLowerInvariant();
        if (kind == SavedMediaKind.Image)
            return await LoadImagePreviewAsync(entry, payloadPath, shaLower, token).ConfigureAwait(false);

        return await LoadVideoPosterPreviewAsync(entry, payloadPath, shaLower, posterCacheDirectory, customVideoDecoder, token)
            .ConfigureAwait(false);
    }

    private static PreviewResult MissingOrUnavailable(LegacyTrashEntry entry, SavedMediaKind kind) =>
        entry.Phase == LegacyTrashPhase.Parked ? new PreviewResult(PreviewStatus.Missing) : UnavailableFor(kind);

    private static PreviewResult UnavailableFor(SavedMediaKind kind) =>
        new(kind == SavedMediaKind.Video ? PreviewStatus.VideoUnavailable : PreviewStatus.Unavailable);

    private static string? TryBuildPayloadPath(LegacyTrashEntry entry, out string? stageDirectory)
    {
        stageDirectory = null;
        string root = entry.Snapshot.Root;
        string stageName = entry.StageName;
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || string.IsNullOrWhiteSpace(stageName))
            return null;
        stageDirectory = Path.Combine(root, stageName);
        return Path.Combine(stageDirectory, "payload");
    }

    private static bool IsStageDirectoryPresent(string stageDirectory, out bool missing)
    {
        missing = false;
        try
        {
            if (!RegularProfileFile.TryGetEntryAttributes(stageDirectory, out FileAttributes attributes))
            {
                missing = true;
                return false;
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                return false;
            return true;
        }
        catch (Exception error) when (IsMissingFileError(error))
        {
            missing = true;
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static FileStream? OpenRegularPayload(string payloadPath, out bool missing)
    {
        missing = false;
        try
        {
            return RegularProfileFile.OpenRead(payloadPath, lockSharedOnUnix: false);
        }
        catch (Exception error) when (IsMissingFileError(error))
        {
            missing = true;
            return null;
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
            or PlatformNotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static bool IsMissingFileError(Exception error) =>
        ArchiveMediaBadges.IsMissingFile(error)
        || (error is IOException io && io.HResult == WindowsPathNotFoundHResult);

    private static async Task<bool> VerifyPayloadStreamAsync(
        string path, FileStream stream, LegacyTrashFileEvidence evidence, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (stream.Length != evidence.Length) return false;

        bool windows = OperatingSystem.IsWindows();
        RegularProfileFileIdentity? identity = null;
        long? changeSequence = null;
        if (!windows) identity = RegularProfileFile.TryGetIdentity(stream);
        else if (RegularProfileFile.TryGetStableWindowsHandleIdentity(stream, deniesWriters: true) is { } stable)
            (identity, changeSequence) = (stable.Identity, stable.ChangeSequence);

        if (identity is { } current
            && MediaTileThumbnails.Verified.IsVerified(path, current, evidence.Sha256, changeSequence)
            && RegularProfileFile.TryGetIdentity(path) == current)
        {
            return true;
        }

        byte[] digest = await MediaAssetSnapshot.HashAssetAsync(path, stream, token, hashed: null).ConfigureAwait(false);
        if (!string.Equals(Convert.ToHexString(digest), evidence.Sha256, StringComparison.OrdinalIgnoreCase))
            return false;

        token.ThrowIfCancellationRequested();
        if (identity is { } before && before.Size == evidence.Length
            && RegularProfileFile.TryGetIdentity(stream) == before
            && RegularProfileFile.TryGetIdentity(path) == before)
        {
            MediaTileThumbnails.Verified.Remember(path, before, evidence.Sha256, changeSequence);
        }

        stream.Position = 0;
        return true;
    }

    private static async Task<PreviewResult> LoadImagePreviewAsync(
        LegacyTrashEntry entry, string payloadPath, string shaLower, CancellationToken token)
    {
        LegacyTrashFileEvidence evidence = entry.Snapshot.Evidence;
        await using FileStream? stream = OpenRegularPayload(payloadPath, out bool missing);
        if (stream == null)
            return missing ? MissingOrUnavailable(entry, SavedMediaKind.Image) : new PreviewResult(PreviewStatus.Unavailable);

        Config.MediaDecoderOptions limits = Config.MediaDecoderOptions.Current;
        if (evidence.Length > limits.ImageBytes)
            return new PreviewResult(PreviewStatus.Unavailable);

        if (!await VerifyPayloadStreamAsync(payloadPath, stream, evidence, token).ConfigureAwait(false))
            return new PreviewResult(PreviewStatus.Unavailable);

        string cacheKey = shaLower + ":" + evidence.Length;
        Bitmap? decoded = await DecodeImageFromVerifiedStreamAsync(stream, cacheKey, limits.ImagePixels, token).ConfigureAwait(false);
        return decoded != null
            ? new PreviewResult(PreviewStatus.Image, decoded)
            : new PreviewResult(PreviewStatus.Unavailable);
    }

    private static async Task<Bitmap?> DecodeImageFromVerifiedStreamAsync(
        FileStream stream, string cacheKey, long maximumPixels, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using BudgetedMediaReadStream? budgeted = BudgetedMediaReadStream.ForVerification(stream, token, nativeCallbacks: true);
        using GalleryDiskReadStream? metered = budgeted == null ? GalleryDiskReadStream.TryWrapFile(stream, lane: MediaReadLane.Image) : null;
        using SKCodec? codec = ImageOrientation.CreateCodec((Stream?)budgeted ?? (Stream?)metered ?? stream, token);
        budgeted?.CheckRead();
        if (codec == null) return null;

        PixelSize shown = ImageOrientation.DisplaySize(codec);
        if (shown.Width <= 0 || shown.Height <= 0
            || (long)shown.Width * shown.Height > maximumPixels
            || (long)shown.Height > (long)PreviewImageDecodeHeight * shown.Width)
            return null;

        if (MediaTileThumbnails.Cache.TryAcquire(cacheKey) is { } warm) return warm;

        int width = Math.Min(shown.Width,
            Math.Min(PreviewImageDecodeWidth, Math.Max(1, (int)((long)PreviewImageDecodeHeight * shown.Width / shown.Height))));
        token.ThrowIfCancellationRequested();
        PixelSize target = ImageOrientation.DisplayTargetForWidth(codec, width);
        long bytes = ImageOrientation.EstimateScaledDecodeBytes(codec, target);
        using IDisposable admitted = await PixelDecodeAdmission.Shared.AcquireAsync(bytes, token).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();

        Bitmap? decoded = null;
        try
        {
            decoded = ImageOrientation.DecodeScaled(codec, target, maximumPixels);
            budgeted?.CheckRead();
            token.ThrowIfCancellationRequested();
            Bitmap? leased = MediaTileThumbnails.Cache.Keep(cacheKey, decoded);
            decoded = null;
            return leased;
        }
        finally
        {
            decoded?.Dispose();
        }
    }

    private static async Task<PreviewResult> LoadVideoPosterPreviewAsync(
        LegacyTrashEntry entry,
        string payloadPath,
        string shaLower,
        string? posterCacheDirectory,
        Func<Stream, string?, CancellationToken, Task<byte[]?>>? customVideoDecoder,
        CancellationToken token)
    {
        LegacyTrashFileEvidence evidence = entry.Snapshot.Evidence;
        bool verified;
        await using (FileStream? stream = OpenRegularPayload(payloadPath, out bool missing))
        {
            if (stream == null)
                return missing ? MissingOrUnavailable(entry, SavedMediaKind.Video) : new PreviewResult(PreviewStatus.VideoUnavailable);
            if (evidence.Length > Config.MediaDecoderOptions.Current.VideoBytes)
                return new PreviewResult(PreviewStatus.VideoUnavailable);
            verified = await VerifyPayloadStreamAsync(payloadPath, stream, evidence, token).ConfigureAwait(false);
        }
        if (!verified) return new PreviewResult(PreviewStatus.VideoUnavailable);

        string posterKey = $"{shaLower}:{evidence.Length}@poster{PreviewPosterDecodeWidth}x{PreviewPosterDecodeHeight}";
        if (MediaTileThumbnails.Cache.TryAcquire(posterKey) is { } warm)
            return new PreviewResult(PreviewStatus.VideoPoster, warm);

        string assetId = entry.Id.ToString("N");
        if (!string.IsNullOrWhiteSpace(posterCacheDirectory))
        {
            byte[]? storedPng = await TryReadCachedPosterPngAsync(posterCacheDirectory, shaLower, token).ConfigureAwait(false);
            if (storedPng != null)
            {
                Bitmap? fromDisk = await DecodeAndCachePosterPngAsync(storedPng, assetId, posterKey, token).ConfigureAwait(false);
                if (fromDisk != null) return new PreviewResult(PreviewStatus.VideoPoster, fromDisk);
            }
        }

        return await DecodeVideoPosterColdAsync(entry, payloadPath, posterKey, assetId, customVideoDecoder, token).ConfigureAwait(false);
    }

    private static async Task<byte[]?> TryReadCachedPosterPngAsync(string posterCacheDirectory, string shaLower, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            string directory = Path.GetFullPath(posterCacheDirectory);
            string path = Path.Combine(directory, shaLower + ".png");
            await using FileStream stream = RegularProfileFile.OpenRead(path, lockSharedOnUnix: false);
            long length = stream.Length;
            if (length is <= 0 or > VideoPosterCache.MaximumPngBytes) return null;
            byte[] bytes = GC.AllocateUninitializedArray<byte>(checked((int)length));
            int offset = 0;
            while (offset < bytes.Length)
            {
                int read = await stream.ReadAsync(bytes.AsMemory(offset), token).ConfigureAwait(false);
                if (read == 0) return null;
                offset += read;
            }
            RegularProfileFile.CountLocalDiskRead(offset);
            return VideoPosterCache.ValidStored(bytes) ? bytes : null;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static async Task<Bitmap?> DecodeAndCachePosterPngAsync(byte[] png, string assetId, string posterKey, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using IDisposable? input = await VideoPosterCache.ReservePreviewInputAsync(prioritized: true, speculative: false, token)
            .ConfigureAwait(false);
        if (input == null) return null;
        if (MediaTileThumbnails.Cache.TryAcquire(posterKey) is { } hit) return hit;

        Bitmap? decoded = await VideoPosterCache.DecodeBitmapAsync(
            png, assetId, PreviewPosterDecodeWidth, PreviewPosterDecodeHeight, token).ConfigureAwait(false);
        if (decoded == null) return null;
        try
        {
            token.ThrowIfCancellationRequested();
            Bitmap? leased = MediaTileThumbnails.Cache.Keep(posterKey, decoded);
            decoded = null;
            return leased;
        }
        finally
        {
            decoded?.Dispose();
        }
    }

    private static async Task<PreviewResult> DecodeVideoPosterColdAsync(
        LegacyTrashEntry entry,
        string payloadPath,
        string posterKey,
        string assetId,
        Func<Stream, string?, CancellationToken, Task<byte[]?>>? customVideoDecoder,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!await VideoPosterCache.Admission.TryEnterAsync(token).ConfigureAwait(false))
            return new PreviewResult(PreviewStatus.VideoUnavailable);

        // LoadPreviewCoreAsync already runs off the UI thread. Keep this request alive until
        // the decoder has joined native teardown and released its verified input stream.
        long durationMs = 0;
        try
        {
            using CancellationTokenSource bounded = CancellationTokenSource.CreateLinkedTokenSource(token);
            bounded.CancelAfter(TimeSpan.FromSeconds(12));
            await VideoPosterCache.NativeDecodeGate.WaitAsync(bounded.Token).ConfigureAwait(false);
            byte[]? png;
            try
            {
                bounded.Token.ThrowIfCancellationRequested();
                if (MediaTileThumbnails.Cache.TryAcquire(posterKey) is { } warm)
                    return new PreviewResult(PreviewStatus.VideoPoster, warm);

#pragma warning disable CA2000 // Ownership transfers to VideoPosterDecoder.DecodeAsync once it returns a Task; finally disposes otherwise.
                FileStream? video = OpenRegularPayload(payloadPath, out bool missing);
#pragma warning restore CA2000
                if (video == null)
                    return missing ? MissingOrUnavailable(entry, SavedMediaKind.Video) : new PreviewResult(PreviewStatus.VideoUnavailable);

                try
                {
                    if (!await VerifyPayloadStreamAsync(payloadPath, video, entry.Snapshot.Evidence, bounded.Token).ConfigureAwait(false))
                        return new PreviewResult(PreviewStatus.VideoUnavailable);

                    if (customVideoDecoder != null)
                    {
                        png = await customVideoDecoder(video, entry.Snapshot.Original.Name, bounded.Token).ConfigureAwait(false);
                    }
                    else
                    {
                        Task<byte[]> decoding = VideoPosterDecoder.DecodeAsync(video, entry.Snapshot.Original.Name,
                            diagnostics: null, bounded.Token,
                            durationObserved: length => Interlocked.Exchange(ref durationMs, length));
                        video = null;
                        png = await decoding.ConfigureAwait(false);
                    }
                }
                finally
                {
                    if (video != null) await video.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                VideoPosterCache.NativeDecodeGate.Release();
            }

            if (png == null || !VideoPosterCache.Valid(png))
                return new PreviewResult(PreviewStatus.VideoUnavailable);

            Bitmap? bitmap = await DecodeAndCachePosterPngAsync(png, assetId, posterKey, bounded.Token).ConfigureAwait(false);
            if (bitmap == null) return new PreviewResult(PreviewStatus.VideoUnavailable);
            long observed = Interlocked.Read(ref durationMs);
            return new PreviewResult(PreviewStatus.VideoPoster, bitmap, observed > 0 ? TimeSpan.FromMilliseconds(observed) : null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Debug(error, "Could not decode local video poster for legacy trash preview.");
            return new PreviewResult(PreviewStatus.VideoUnavailable);
        }
        finally { VideoPosterCache.Admission.Exit(); }
    }
}
