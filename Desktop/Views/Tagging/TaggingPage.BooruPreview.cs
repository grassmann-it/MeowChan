using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class TaggingPage
{
    private LocalBooruPreviewPolicy? _booruPreviewPolicy;
    private long _booruPreviewRevision, _booruPreviewAppliedRevision;
    private LocalPreviewPolicy? _localPreviewPolicy;
    private IDisposable? _localPreviewAttachment;
    private bool _localPreviewConfigured;

    private void AttachLocalPreviewPrivacy()
    {
        if (_queueWork.Ended || _localPreviewAttachment is not null || TopLevel.GetTopLevel(this) is not MainWindow window) return;
        LocalPreviewScope scope = window.LocalMediaPreviewPrivacy;
        _localPreviewPolicy = scope.For(LocalPreviewArea.Tagging);
        _localPreviewAttachment = _localPreviewPolicy.AttachTo(this);
        scope.Changed += RefreshLocalPreviewPrivacy;
        RefreshLocalPreviewPrivacy();
    }

    private void DetachLocalPreviewPrivacy()
    {
        if (_localPreviewPolicy is not { } policy) return;
        policy.Scope.Changed -= RefreshLocalPreviewPrivacy;
        _localPreviewPolicy = null;
        _localPreviewAttachment?.Dispose();
        _localPreviewAttachment = null;
        _localPreviewConfigured = false;
    }

    private bool HasLocalPreviewSessionItem => _localPreviewPolicy?.Scope.IsConfigured(LocalPreviewArea.Tagging) == true;

    private void AddLocalPreviewSessionItem(ContextMenuBuilder menu)
    {
        if (!HasLocalPreviewSessionItem || _localPreviewPolicy is not { } policy) return;
        menu.Check("mediaPrivacy.session", Texts.T("mediaPrivacy.session"), policy.IsActive,
            () => policy.Scope.ToggleSession(policy.Area));
    }

    private void RefreshLocalPreviewPrivacy()
    {
        if (_queueWork.Ended) return;
        bool configured = HasLocalPreviewSessionItem;
        if (!configured && !_localPreviewConfigured) return;
        _localPreviewConfigured = configured;
        SyncOpenHeaderMenu();
        UpdateSelectionBar();
        foreach (TaggingThumbnail preview in this.GetVisualDescendants().OfType<TaggingThumbnail>())
            preview.RefreshLocalPreviewPrivacy();
    }

    private void AttachBooruPreviewPolicy()
    {
        _booruPreviewPolicy = _host.CreateLocalBooruPreviewPolicy();
        _thumbnails.PreviewTreatment = TaggingPreviewTreatment;
        _host.LocalMediaContent.PreviewPresentationChanged += OnBooruPreviewChanged;
        if (_host.LocalMediaCatalog is { } catalog) catalog.LocalRatingChanged += OnBooruPreviewChanged;
    }

    private void DetachBooruPreviewPolicy()
    {
        _host.LocalMediaContent.PreviewPresentationChanged -= OnBooruPreviewChanged;
        if (_host.LocalMediaCatalog is { } catalog) catalog.LocalRatingChanged -= OnBooruPreviewChanged;
    }

    private BooruPreviewTreatment TaggingPreviewTreatment(TagQueueItem item)
    {
        if (item.BooruPost == null)
            return BooruMediaIdentity.IsBooruThread(item.Thread) ? BooruPreviewTreatment.Hide : BooruPreviewTreatment.Show;
        return TaggingPreviewTreatment(item.ToLibraryEntry());
    }

    private BooruPreviewTreatment TaggingPreviewTreatment(MediaLibraryEntry entry)
    {
        if (entry.BooruIdentity is not { } identity)
            return entry.BooruPostId != null || BooruMediaIdentity.IsBooruThread(entry.Thread)
                ? BooruPreviewTreatment.Hide : BooruPreviewTreatment.Show;
        if (Volatile.Read(ref _booruPreviewRevision) != Volatile.Read(ref _booruPreviewAppliedRevision))
            return BooruPreviewTreatment.Hide;
        return Volatile.Read(ref _booruPreviewPolicy)?.For(identity, publishedOnly: true) ?? BooruPreviewTreatment.Hide;
    }

    private void OnBooruPreviewChanged()
    {
        long revision = Interlocked.Increment(ref _booruPreviewRevision);
        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply, DispatcherPriority.Send);

        void Apply()
        {
            if (_queueWork.Ended || revision != Volatile.Read(ref _booruPreviewRevision)) return;
            LocalBooruPreviewPolicy policy = _host.CreateLocalBooruPreviewPolicy();
            Volatile.Write(ref _booruPreviewPolicy, policy);
            Volatile.Write(ref _booruPreviewAppliedRevision, revision);
            // Popovers, dialogs, menus and the suggestion list were opened under the old boundary. They show names, tags
            // and model suggestions and can write; none of them may outlive a change that can block their medium.
            CloseBoundarySurfaces();
            OpenActions.Start(() => RefreshTaggingBoundaryAsync(policy), "tagging.queue.content");
        }
    }

    private async Task RefreshTaggingBoundaryAsync(LocalBooruPreviewPolicy policy)
    {
        TagQueueKey? panelKey = _panelWanted?.Key;
        TagQueueKey[] selected = SelectedKeys();
        TagQueueKey? lead = Lead?.Key;
        long inputRevision = _focusWalkInputRevision;
        // Retire the current provider preview before replacing the projected rows.
        RefreshTaggingPreviewPresentation();
        Task<bool> projection = _queueWork.RefreshContentAsync();
        Render(keepScroll: true);
        if (!await projection || _queueWork.Ended || !ReferenceEquals(policy, _booruPreviewPolicy)) return;
        bool restore = inputRevision == _focusWalkInputRevision;
        Render(restore ? selected : null, lead, keepScroll: true);
        if (restore && IsPanelShown && RowForPanel(panelKey) is { } row) SetPanelTarget(row);
        UpdateSuggestionButton();
        PrepareTaggingPreviews();
    }

    private LocalBooruPreviewPolicy? _preparingTaggingPolicy;

    private void PrepareTaggingPreviews()
    {
        if (_booruPreviewPolicy is not { } policy || ReferenceEquals(policy, _preparingTaggingPolicy)
            || !Queue.Items.Any(item => item.BooruPost != null || BooruMediaIdentity.IsBooruThread(item.Thread))) return;
        _preparingTaggingPolicy = policy;
        OpenActions.Start(async () =>
        {
            await policy.PrepareAsync();
            if (_queueWork.Ended || !ReferenceEquals(policy, _booruPreviewPolicy)) return;
            _preparingTaggingPolicy = null;
            RefreshTaggingPreviewPresentation();
            UpdateSelectionBar();
        }, "tagging.preview.prepare");
    }

    private bool TaggingItemAllowedForDisplay(TagQueueItem item)
    {
        MediaLibraryEntry entry = item.ToLibraryEntry();
        if (entry.BooruPostId == null && !BooruMediaIdentity.IsBooruThread(entry.Thread)) return true;
        return Volatile.Read(ref _booruPreviewRevision) == Volatile.Read(ref _booruPreviewAppliedRevision)
            && entry.BooruIdentity is { } identity && _booruPreviewPolicy?.PublishedPost(identity) != null;
    }

    private void RefreshTaggingPreviewPresentation()
    {
        _thumbnails.RefreshPreviewPresentation();
        if (_panelRow is not { } row || !IsPanelShown) return;
        MediaLibraryEntry entry = EntryOf(row.Item);
        if (entry.BooruPostId == null && !BooruMediaIdentity.IsBooruThread(entry.Thread)) return;
        _panelMediaKey = null; // Retire the existing decode and any in-flight offer even if the post did not change.
        SetPanelTarget(RowForPanel(row.Key));
    }

    private void CloseBoundarySurfaces()
    {
        _tagPopover?.Close(QuickTagPopoverCloseReason.Stale);
        _tagDialog?.CloseForLifetime();
        _boundaryLifetime?.Cancel();
        _panelPictureMenu?.Close();
        ActiveMenuHost?.Close();
        _selectionMenuHost?.Close();
        _suggestionsDialog?.Close();
        _taggingPanel?.InvalidateTagEditor();
    }

    // Cancelled on every boundary change: the performer editor and other surfaces bound to it close with it.
    private CancellationTokenSource? _boundaryLifetime;

    private CancellationToken BoundaryToken()
    {
        if (_boundaryLifetime is not { IsCancellationRequested: false } current)
        {
            _boundaryLifetime?.Dispose();
            _boundaryLifetime = current = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        }
        return current.Token;
    }
}
