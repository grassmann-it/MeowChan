using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Import;
using MeowChan.Lifecycle;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly PageHeader _mediaTitleBar = new() { Name = "MediaTitleBar", Classes = { PageHeader.ToolbarHeaderClass } };
    private readonly Grid _mediaTitleQuery = new() { Name = "MediaTitleQuery", ColumnDefinitions = new("*,Auto") };
    private readonly TrimTipTextBlock _mediaHeaderContext = new()
    {
        Name = "MediaHeaderContext", Classes = { "workspace-meta", "tnum" }, VerticalAlignment = VerticalAlignment.Center, IsVisible = false
    };
    private readonly StackPanel _mediaHeaderActions = new()
    {
        Name = "MediaHeaderActions", Orientation = Orientation.Horizontal, Spacing = ToolbarGap, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly Button _managedImages = new()
    {
        Name = "MediaManagedImages", IsVisible = false,
        VerticalAlignment = VerticalAlignment.Center
    };
    private Func<Task>? _openManagedImages;
    private readonly Button _managedMatches = new() { Name = "MediaManagedMatches", Classes = { "link" }, IsVisible = false };
    private IReadOnlyList<MediaLibraryEntry>? _managedSourceEntries;
    private IReadOnlySet<Guid>? _managedMatchingIds;
    private int _managedSourceRead;
    internal Func<CancellationToken, Task<IReadOnlyList<ManagedMediaEntry>>>? ReadManagedSource { get; set; }
    internal Func<IReadOnlySet<Guid>, Task>? OpenManagedMatches { get; set; }
    private Func<GalleryEntry, Func<bool>, CancellationToken, Task>? _copyManagedImage;

    private Button BuildManagedMatchesLink()
    {
        AutomationProperties.SetAutomationId(_managedMatches, _managedMatches.Name);
        _managedMatches.Click += (_, _) =>
        {
            if (_available && !_presentPending && !_nameFilter.IsQueryPending && !_lifetime.IsCancellationRequested
                && _managedMatchingIds is { Count: > 0 } ids && OpenManagedMatches is { } open)
                OpenActions.Start(() => open(ids), "media.managed.open");
        };
        return _managedMatches;
    }

    internal async Task RefreshManagedSourceAsync()
    {
        if (await ReadManagedSourceAsync(_lifetime)) Present(keepView: true);
    }

    private async Task<bool> ReadManagedSourceAsync(CancellationToken token)
    {
        if (ReadManagedSource is not { } read || token.IsCancellationRequested) return false;
        int revision = ++_managedSourceRead;
        IReadOnlyList<MediaLibraryEntry>? entries;
        IReadOnlyList<MediaLibraryEntry>? before = _managedSourceEntries;
        try
        {
            entries = await Task.Run(async () =>
            {
                IReadOnlyList<ManagedMediaEntry> images = await read(token).ConfigureAwait(false);
                MediaLibraryEntry[] projected = images.Select(ManagedImageProjection.Of).ToArray();
                return before != null && before.SequenceEqual(projected) ? before : projected;
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return false; }
        catch (Exception error) when (ManagedMediaDialog.IsOperationFailure(error)) { entries = null; }
        if (token.IsCancellationRequested || revision != _managedSourceRead || ReferenceEquals(entries, before)) return false;
        _managedSourceEntries = entries;
        _optionsFor = null;
        return true;
    }

    private static IReadOnlySet<Guid>? ManagedMatches(PresentInputs input, MediaLibraryFilter filter,
        MediaSourceTagIndex? sourceTags, CancellationToken token)
    {
        if (input.ManagedSource is not { Count: > 0 } entries || input.ResolveAlbum != null
            || input.CollectionMembers != null) return null;
        IReadOnlyList<MediaLibraryEntry> passing = MediaLibraryFilterEngine.Evaluate(entries, filter, input.UserData, input.Audio, token).Passing;
        if (input.PageTerms is { } pageTerms)
            passing = pageTerms.Apply(passing, input.Queue, sourceTags, input.UserData, token);
        return passing.Where(entry => input.OrientationMatches?.Matches(entry, token) != false)
            .Select(entry => entry.ManagedImageId!.Value).ToHashSet();
    }

    private void UpdateManagedMatchesLink()
    {
        _managedMatches.IsVisible = OpenManagedMatches != null && !_presentPending && !_filterFailed
            && _managedMatchingIds is { Count: > 0 };
        _managedMatches.IsEnabled = _available;
        if (!_managedMatches.IsVisible) return;
        if (_managedMatches.Parent == null)
            _headerBody.Children.Insert(_headerBody.Children.IndexOf(_filterRetry) + 1, BuildManagedMatchesLink());
        string label = Texts.T("media.filter.sourceKind.count", Texts.T("media.managed.open"), _managedMatchingIds!.Count);
        _managedMatches.Content = label;
        AutomationProperties.SetName(_managedMatches, label);
    }

    private Control BuildMediaTitleBar()
    {
        PageHeader.SetRole(_mediaHeaderContext, PageHeaderRole.Context);
        PageHeader.SetRole(_mediaHeaderActions, PageHeaderRole.Actions);
        BuildMediaTrashHeader();
        foreach (Button tool in PageHeaderTools())
        {
            StyleToolbarButton(tool);
            _mediaHeaderActions.Children.Add(tool);
        }
        StyleToolbarButton(_more);
        PageHeader.SetRole(_more, PageHeaderRole.More);
        // The page-action part of the one header row: the count, placed actions with Layout, and the page menu at its end.
        _mediaTitleBar.Children.AddRange([_mediaHeaderContext, _mediaHeaderActions, _more]);
        _mediaHeaderContext.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextBlock.TextProperty) ScheduleHeaderFit();
        };
        AutomationProperties.SetAutomationId(_managedImages, _managedImages.Name);
        _managedImages.Click += (_, _) =>
        {
            if (_available && !_lifetime.IsCancellationRequested && _openManagedImages is { } open)
                OpenActions.Start(open, "media.managed.open");
        };
        return _mediaTitleBar;
    }

    private void UpdateMediaHeaderContext()
    {
        int selected = _grid.Selection.Count;
        _mediaHeaderContext.IsVisible = selected == 0 && !_statusContext.IsVisible && _snapshot != null
            && (_shown.Count > 0 || _filterActive && !_filterFailed && _managedMatchingIds is not { Count: > 0 });
        _mediaHeaderContext.Text = !_mediaHeaderContext.IsVisible ? null
            : _filterActive && !_filterFailed ? CountPhrases.MediaFilterSummary(_shown.Count, _unfiltered)
            : Texts.Count("media.count.media", _shown.Count);
    }

    internal void AttachManagedImages(Func<Task> open, Func<GalleryEntry, Func<bool>, CancellationToken, Task> copy)
    {
        _openManagedImages = open;
        _copyManagedImage = copy;
        _managedImages.IsEnabled = _available;
        RefreshWorkView();
    }

    private void LocalizeManagedImages()
    {
        LocalizeMediaTrash();
        string name = Texts.T("media.managed.open") + "…";
        _managedImages.Content = name;
        // An entry of the page menu beside the recycle bin and the media folders; "image" already means "Open in gallery" (rule 2.3).
        CommandBindings.EnsureIconBeforeText(_managedImages, "folder");
        IconButtons.Record(_managedImages, "folder");
        AutomationProperties.SetName(_managedImages, name);
        ToolTip.SetTip(_managedImages, name);
    }

    private void AddOwnedMediaMenuItems(List<Control> items, MediaMenuSession session, MediaLibraryEntry entry,
        bool several, Func<Func<Task>, Task> run)
    {
        if (several) return;
        if (_copyManagedImage is not { } copy || !CanCopyManagedImage(entry)) return;

        MenuItem item = MediaMenuBuilder.ContextItem(session, "media.managed.copy", () => RunOwnedMediaMenuActionAsync(session, async token =>
        {
            GalleryEntry? original = await ResolvePanelEntryAsync(entry, token);
            if (!session.IsCurrent) return;
            if (original is null)
            {
                ShowSelectionNote(Texts.T("archive.notSaved"));
                return;
            }
            await copy(original, () => session.IsCurrent, token);
        }), () => _available, run, MediaMenuReasons.Unavailable, MenuIcon("import.open"));
        AutomationProperties.SetAutomationId(item, "MediaCopyToManagedImages");
        items.Add(item);
    }

    private async Task RunOwnedMediaMenuActionAsync(MediaMenuSession session, Func<CancellationToken, Task> action,
        bool cancelOnSelectionChange = false)
    {
        if (!session.IsCurrent) return;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        session.Invalidated += cancellation.Cancel;
        if (cancelOnSelectionChange) TrashSelectionChanged += cancellation.Cancel;
        try { await action(cancellation.Token); }
        finally
        {
            session.Invalidated -= cancellation.Cancel;
            if (cancelOnSelectionChange) TrashSelectionChanged -= cancellation.Cancel;
        }
    }

    internal static bool CanCopyManagedImage(MediaLibraryEntry entry) => entry is
    {
        ImportItemId: { } id, FolderItemId: null, Directory: not null, AssetId: not null, Sha256: not null, Length: > 0,
        Kind: SavedMediaKind.Image, Presence: MediaLibraryPresence.Present
    } && ManualImportIdentity.IsImportThread(entry.Thread) && ManualImportIdentity.TryParseId(id, out _);
}
