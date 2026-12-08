using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

// The tagging queue in the shell: "Add to tagging queue" from the gallery, and the walk-through that opens the gallery over the
// open entries of the queue, starting where the last walk stopped, in the tagging mode (PT3: decision strip, tag panel, one undo).
// Nothing here assigns a tag, favorite or rating by itself.
public partial class MainWindow
{
    /// <summary>How many open entries one walk opens at once (the setting <c>TagQueueWalkWindow</c>); the next walk continues behind them.</summary>
    internal int TagQueueWalkWindow => TaggingSettings.WalkWindow(_config);

    private System.IDisposable? _tagQueueRegistration;
    private bool _tagQueueOpening;

    private bool CanOpenTagQueue => !_isClosing && !_tagQueueOpening && _session.State == DesktopSessionState.Ready && !_largeReaderOpen && _gallery == null;

    // Review of 15.11.2026, item 13: the header menu no longer has a "Go through the tagging queue" entry (the Media page, the Tagging page
    // and the shortcut open it); the command stays registered below.
    private void InitializeTagQueue() => Closed += (_, _) => _tagQueueRegistration?.Dispose();

    private void RegisterTagQueueCommands() =>
        _tagQueueRegistration = _shortcutRouter!.Register(new CommandRegistration("media.queue.open", this,
            () => !_isClosing && !_largeReaderOpen && _gallery == null, () => CanOpenTagQueue, () => OpenActions.Start(() => OpenTagQueueGalleryAsync(), "media.queue.open")));

    private async Task AddGalleryEntryToTagQueueAsync(GalleryEntry entry)
    {
        if (_isClosing) return;
        (string message, int added, bool needsAttention) = await TagQueueActions.AddGalleryAsync(_session, [entry]);
        if (_isClosing) return;
        NotificationType type = needsAttention ? NotificationType.Warning : added > 0 ? NotificationType.Success : NotificationType.Information;
        ShowNotification(Texts.T("queue.title"), message, type, operation: "media.queue.add");
    }

    /// <summary>
    /// Opens the gallery over the open entries of the queue, beginning at the entry "continue" resumes from. An entry whose file is gone
    /// is not shown but stays in the queue. When nothing can be walked a sentence says why.
    /// </summary>
    internal Task OpenTagQueueGalleryAsync(string? groupId = null, bool ungrouped = false) =>
        OpenTagQueueGalleryAsync(new TaggingWalkScope(groupId, ungrouped),
            _selectedPage == WorkspacePage.Media ? CaptureMediaPageMenuGuard() : null);

    private Task OpenFocusTaggingWalkAsync(TaggingWalkScope scope)
    {
        if (_taggingPage is not { } page) return Task.CompletedTask;
        int visit = _taggingPageVisit;
        int scopeRevision = page.FocusWalkScopeRevision;
        bool IsCurrent() => _selectedPage == WorkspacePage.Tagging && visit == _taggingPageVisit && !_isClosing && !_largeReaderOpen;
        bool CanOpen() => IsCurrent() && scopeRevision == page.FocusWalkScopeRevision;
        return OpenTagQueueGalleryAsync(scope, CanOpen, page.CaptureFocusWalkReturn(() => IsCurrent() && _gallery == null));
    }

    private async Task OpenTagQueueGalleryAsync(TaggingWalkScope scope, Func<bool>? isCurrent = null, Action? returnToQueue = null)
    {
        if (!CanOpenTagQueue || isCurrent?.Invoke() == false) return;
        _tagQueueOpening = true;
        try
        {
            TagQueueSnapshot queue;
            try { queue = _session.VisibleTagQueue(await _session.LoadTagQueueAsync()); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                if (!_isClosing && isCurrent?.Invoke() != false)
                    ShowNotification(Texts.T("queue.title"), TagQueueActions.DescribeFailure(error), NotificationType.Warning, operation: "media.queue.open");
                return;
            }
            if (_isClosing || _gallery != null || isCurrent?.Invoke() == false) return;
            TagQueueGroup? group = scope.GroupId == null ? null : queue.Group(scope.GroupId);
            // A standalone queue action can outlive its group. A walk marked on the page must keep its captured scope.
            if (group == null && scope is { GroupId: not null, Start: null, Filter: null }) scope = scope with { GroupId = null };
            string? groupId = scope.GroupId;
            bool ungrouped = scope.Ungrouped;
            TagQueueItem[] walk = scope.OpenEntries(queue).Take(TagQueueWalkWindow).ToArray();
            if (walk.Length == 0)
            {
                bool empty = !queue.Items.Any(scope.Includes);
                string reason = returnToQueue != null ? "tagging.page.start.noVisibleOpen" : empty ? "queue.empty" : "queue.allDone";
                ShowNotification(Texts.T("queue.title"), Texts.T(reason), NotificationType.Information, operation: "media.queue.open");
                return;
            }
            MediaLibraryEntry[] indexed = walk.Select(item => item.ToLibraryEntry()).ToArray();
            IReadOnlyList<GalleryEntry> entries = await MediaLibraryGallery.ResolveAsync(indexed, _session.OpenArchiveReaderAsync,
                _session.OpenMediaManifestAsync, readBooruCatalog: _session.ReadBooruCatalog, readImportCatalog: _session.ReadManualImportCatalog);
            if (_isClosing || _gallery != null || isCurrent?.Invoke() == false) return;
            GalleryEntry? first = entries.FirstOrDefault(entry => MatchesSavedTaggingEntry(indexed[0], entry));
            if (first == null && !scope.RequireStart) first = entries.FirstOrDefault();
            if (first == null)
            {
                ShowNotification(Texts.T("queue.title"), Texts.T("queue.unavailable"), NotificationType.Warning, operation: "media.queue.open");
                return;
            }
            if (scope.RequireStart)
                await OpenTaggingWalkAsync(queue, walk, entries, first.EntryKey, group?.Name, groupId, ungrouped,
                    isCurrent, returnToQueue, startAtFirstAllowed: false);
            else
                await OpenTaggingWalkAsync(queue, walk, entries, first.EntryKey, group?.Name, groupId, ungrouped, isCurrent, returnToQueue);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (!_isClosing && isCurrent?.Invoke() != false)
                ShowNotification(Texts.T("queue.title"), Texts.T("media.galleryFailed"), NotificationType.Warning, operation: "media.queue.open");
        }
        finally { _tagQueueOpening = false; }
    }

    private static bool MatchesSavedTaggingEntry(MediaLibraryEntry saved, GalleryEntry resolved)
    {
        // A queued Booru original can predate its local tag slot. Its resolver verifies the catalog link and manifest asset.
        if (saved.LocalSlot == null && saved.BooruIdentity != null && resolved.LocalTagEligible)
            saved = saved with { LocalSlot = resolved.Asset.RequestedFileName };
        // Older queue files also omit the attachment binding revision.
        if (saved.AttachmentRevisionKey == null && resolved.AttachmentResolution?.Binding is { } binding)
            saved = saved with { AttachmentRevisionKey = binding.Reference.RevisionKey };
        return MediaMenuIdentity.Matches(saved, resolved);
    }

    // ---- the tagging mode (PT3) --------------------------------------------------------------------------------------

    // The walk of the open gallery, or null when the gallery shows anything else.
    private TaggingWalk? _galleryTagging;
    private Action? _galleryFocusWalkReturn;
    // G1: the walk of a gallery the person switched to View: kept (with its undo steps) so Tag continues it on the same list.
    private TaggingWalk? _galleryTaggingParked;
    // The list the walk was started over; Tag resumes only while the gallery still shows exactly this list.
    private IReadOnlyList<GalleryEntry>? _galleryTaggingList;
    private QuickTagStamp? _galleryWalkStamp;
    private string? _galleryWalkGroupId;

    /// <summary>The walk of the open gallery (tests and smokes); null outside the tagging mode.</summary>
    internal TaggingWalk? GalleryTagging => _galleryTagging;

    /// <summary>
    /// Opens the gallery in the tagging mode over <paramref name="resolved"/>, the resolved media of the queue entries <paramref name="walk"/>
    /// in the same order (the menu's walk-through, and the smoke over its own fixture). The walk pairs every shown medium with its queue
    /// entry; the open ones the resolver could not find stay open in the queue and are counted in the first status line.
    /// </summary>
    internal async Task OpenTaggingWalkAsync(TagQueueSnapshot queue, IReadOnlyList<TagQueueItem> walk, IReadOnlyList<GalleryEntry> resolved,
        GalleryEntryKey start, string? groupName = null, string? groupId = null, bool ungrouped = false,
        Func<bool>? isCurrent = null, Action? returnToQueue = null, bool startAtFirstAllowed = true)
    {
        IReadOnlyList<GalleryEntry>? entries = await OpenMediaGalleryAsync(resolved, start,
            stillRequested: () => !_isClosing && _gallery == null && isCurrent?.Invoke() != false, startAtFirstAllowed: startAtFirstAllowed);
        if (entries == null) return;
        (IReadOnlyList<TaggingWalkItem> items, int unavailable) = TaggingWalk.Pair(walk, entries);
        // TG1 source seam: new HostTaggingQueueWriter(_session), TaggingSettings.UndoDepth(_config))
        TaggingWalk tagging = new(items, unavailable, queue, new HostTaggingQueueWriter(_session), TaggingSettings.UndoDepth(_config), groupId, ungrouped, groupName);
        SetGalleryWalkStamp(queue, groupId);
        _galleryFocusWalkReturn = returnToQueue;
        // Opening the queue shows Tags while keeping the gallery's shortcut focus.
        StartGalleryTagging(tagging, entries, focusTagField: false);
        if (returnToQueue != null && _galleryTagging == tagging && _taggingPage is { } page && _gallery is { } viewer)
            SuspendTaggingPageInput(page, viewer);
    }

    private void SuspendTaggingPageInput(TaggingPage page, GalleryViewer viewer)
    {
        // The covered page stays in the visual tree. Keep it out of focus traversal until the gallery is hidden.
        ContentControl host = GalleryHost;
        bool wasEnabled = page.IsEnabled;
        host.PropertyChanged += OnHostChanged;
        Apply();

        void Apply() => page.SetCurrentValue(IsEnabledProperty, wasEnabled && (!ReferenceEquals(host.Content, viewer) || !host.IsVisible));

        void OnHostChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
        {
            if (!ReferenceEquals(host.Content, viewer))
            {
                host.PropertyChanged -= OnHostChanged;
                Apply();
            }
            else if (e.Property == IsVisibleProperty) Apply();
        }
    }

    // Starts the mode on the gallery that now shows exactly the walk's list; otherwise (closed meanwhile, another list) the walk ends unused.
    private void StartGalleryTagging(TaggingWalk walk, IReadOnlyList<GalleryEntry> entries, bool focusTagField = true)
    {
        if (_isClosing || _gallery == null || _galleryEntries.Count != entries.Count
            || !_galleryEntries.Select(entry => entry.EntryKey).SequenceEqual(entries.Select(entry => entry.EntryKey)))
        {
            walk.Dispose();
            return;
        }
        EndGalleryTagging(persist: false);
        _galleryTagging = walk;
        _galleryTaggingList = entries;
        _gallery.SetTaggingAvailable(true); // the switch's Tag half can come back to this walk after View
        _gallery.StartTaggingMode(walk, _galleryTagPanelOwner ??= new GalleryTagPanelOwner(this), _galleryFocusWalkReturn != null, focusTagField);
        UpdateGalleryPosition();
        if (!focusTagField && !_gallery.IsKeyboardFocusWithin) _gallery.FocusGallerySurface();
    }

    /// <summary>
    /// G1: the gallery's mode switch ("View | Tag", Shift+T). On a walk of the tagging queue View ends the tagging mode on the same list and
    /// keeps the walk (its undo steps and the resume point, which moves to the shown medium as on close); Tag continues that walk. In every
    /// other gallery Tag opens the tag panel alone on the shown medium: its tags, favourite and rating apply there directly, and nothing is
    /// added to the tagging queue.
    /// </summary>
    private void SwitchGalleryTagging(bool tag)
    {
        if (_isClosing || _gallery == null) return;
        if (!tag)
        {
            if (_galleryTagging is not { } walk) { _gallery.EndFreeTagMode(); return; }
            PersistTaggingResume(walk);
            _galleryTagging = null;
            _gallery.EndTaggingMode();
            _galleryTaggingParked = walk;
            UpdateGalleryPosition();
            return;
        }
        if (_galleryTagging != null) return;
        if (_galleryTaggingParked is not { } parked || _galleryTaggingList is not { } list)
        {
            _gallery.StartFreeTagMode(_galleryTagPanelOwner ??= new GalleryTagPanelOwner(this));
            return;
        }
        _galleryTaggingParked = null;
        StartGalleryTagging(parked, list); // disposes the walk and leaves View when the list changed meanwhile
        if (_galleryTagging == null) _gallery?.SetTaggingAvailable(false);
    }

    /// <summary>
    /// Ends the mode with its gallery. The resume point moves to the shown medium when it is still open, so "Walk through tagging queue"
    /// continues there after a restart; a decided medium needs no move (the next walk starts at the next open entry anyway).
    /// Returns the queue entry of the medium that was shown last (open or decided), or null outside the mode: the way back to the
    /// Tagging page marks that row (QW6).
    /// </summary>
    private TagQueueKey? EndGalleryTagging(bool persist)
    {
        // A walk parked by the mode switch (View) ends with its gallery like the running one.
        TaggingWalk? walk = _galleryTagging ?? _galleryTaggingParked;
        bool running = _galleryTagging != null;
        _galleryTaggingParked = null;
        _galleryTaggingList = null;
        if (walk == null) return null;
        _galleryTagging = null;
        TagQueueKey? lastShown = ShownTaggingKey(walk);
        if (running) _gallery?.EndTaggingMode();
        _gallery?.SetTaggingAvailable(false);
        walk.Dispose();
        ClearGalleryWalkStamp();
        if (persist) PersistTaggingResume(walk);
        return lastShown;
    }

    private void SetGalleryWalkStamp(TagQueueSnapshot queue, string? groupId)
    {
        ClearGalleryWalkStamp();
        if (groupId == null || queue.Group(groupId) is not { } group) return;
        _galleryWalkGroupId = group.Id;
        _galleryWalkStamp = new QuickTagStamp(group.Stamp, TaggingSettings.StampOptions(_config).StampSize);
        _galleryWalkStamp.Changed += OnGalleryWalkStampChanged;
    }

    private async void OnGalleryWalkStampChanged()
    {
        if (_galleryWalkStamp == null || _galleryWalkGroupId == null || _isClosing) return;
        try { await _session.SetTagQueueGroupStampAsync(_galleryWalkGroupId, _galleryWalkStamp.ToNames()); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        { if (!_isClosing) Serilog.Log.Warning(error, "Could not save the tagging group stamp."); }
    }

    private void ClearGalleryWalkStamp()
    {
        if (_galleryWalkStamp != null) _galleryWalkStamp.Changed -= OnGalleryWalkStampChanged;
        _galleryWalkStamp = null;
        _galleryWalkGroupId = null;
    }

    internal QuickTagStamp ActiveGalleryStamp => _galleryTagging != null && _galleryWalkStamp is { } stamp ? stamp : QuickTagStampSet;

    // The queue entry of the medium shown now, or null when it is not part of the walk.
    private TagQueueKey? ShownTaggingKey(TaggingWalk walk)
    {
        GalleryEntry? shown = _galleryIndex >= 0 && _galleryIndex < _galleryEntries.Count ? _galleryEntries[_galleryIndex] : null;
        int index = shown == null ? -1 : walk.IndexOf(shown.EntryKey);
        return index < 0 ? null : walk.Items[index].Key;
    }

    // The resume point moves to the shown medium when it is still open, so the next walk continues there.
    private void PersistTaggingResume(TaggingWalk walk)
    {
        GalleryEntry? shown = _galleryIndex >= 0 && _galleryIndex < _galleryEntries.Count ? _galleryEntries[_galleryIndex] : null;
        int index = shown == null ? -1 : walk.IndexOf(shown.EntryKey);
        if (_isClosing || index < 0 || walk.StateOf(index) != TagQueueState.Open) return;
        int position = walk.Snapshot.IndexOf(walk.Items[index].Key);
        if (position < 0 || position == walk.Snapshot.Cursor) return;
        _ = PersistTagQueueCursorAsync(walk.Items[index].Key);
    }

    /// <summary>
    /// QW6: the way back of a gallery that was opened over the Tagging page ("Back to Tagging page", Esc): the page is the shown one
    /// again (it still is unless the person navigated away meanwhile) with the row of the medium shown last selected and in view.
    /// </summary>
    private void ReturnToTaggingPage(TagQueueKey? lastShown)
    {
        if (_isClosing || _gallery != null) return;
        if (_selectedPage != WorkspacePage.Tagging && !ShowTaggingPage()) return;
        if (_taggingPage == null) return;
        if (lastShown is { } key) _taggingPage.SelectKey(key);
        else _taggingPage.FocusContent();
    }

    private async Task PersistTagQueueCursorAsync(TagQueueKey key)
    {
        try { await _session.SetTagQueueOpenCursorAsync(key, item => _session.AllowsLocalMediaThread(item.Thread)); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The resume point is a convenience: the next walk then starts at the first open entry after the old one.
            if (!_isClosing) ShowNotification(Texts.T("queue.title"), TagQueueActions.DescribeFailure(error), NotificationType.Warning, operation: "media.queue.cursor");
        }
    }

    private GalleryTagPanelPosition? TaggingPosition(GalleryEntry entry) =>
        _galleryTagging is { } walk && walk.QueuePosition(walk.IndexOf(entry.EntryKey)) is { } position
            ? new(position.Number, position.Count, More: false, Queue: true) : null;
}
