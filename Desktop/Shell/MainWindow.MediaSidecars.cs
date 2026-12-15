using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Gallery;
using MeowChan.Interop.Sidecars;
using MeowChan.Tags;

namespace MeowChan;

public partial class MainWindow
{
    private bool _mediaSidecarDialogOpen;

    private async Task OpenGallerySidecarImportAsync(GalleryEntry entry)
    {
        if (_mediaSidecarDialogOpen) return;
        _mediaSidecarDialogOpen = true;
        try { await ShowGallerySidecarImportAsync(entry); }
        finally { _mediaSidecarDialogOpen = false; }
    }

    private async Task ShowGallerySidecarImportAsync(GalleryEntry entry)
    {
        if (_gallery is not { } gallery || entry.Asset.Variant != "original" || entry.Post is not { } post ||
            MediaTagSubjects.Of(entry) is not MediaTagSubject.Bound target) return;
        long generation = GalleryContentGeneration();
        bool Current() => !_isClosing && !_gallerySuspended && ReferenceEquals(_gallery, gallery) &&
            gallery.CurrentEntry is { } current && current.EntryKey == entry.EntryKey
            && MediaTagSubjects.Of(current) == target && generation == GalleryContentGeneration();
        if (!Current()) return;
        if (!await Task.Run(() => _session.AllowsMediaSidecar(entry.Key.Thread)))
        {
            if (Current()) ShowNotification(Texts.T("notification.error"), Texts.T("media.sidecar.targetChanged"),
                Avalonia.Controls.Notifications.NotificationType.Warning, operation: "media.sidecar");
            return;
        }
        if (!Current()) return;

        Control? origin = FocusManager?.GetFocusedElement() as Control;
        FavoriteAssetKey key = FavoriteAssetKey.From(entry.Key.Thread, entry.Asset);
        Window dialog = DialogWindow.Create(Texts.T("media.sidecar.title"), DialogSize.M, modal: true, maximize: false);
        using var lifetime = new CancellationTokenSource();
        CancellationToken token = lifetime.Token;
        Button browse = new() { Content = Texts.T("media.sidecar.browse"), Name = "MediaSidecarBrowse" };
        Button tags = new() { Content = Texts.T("media.sidecar.applyTags"), Name = "MediaSidecarApplyTags", Classes = { "primary" } };
        Button ratings = new() { Content = Texts.T("media.sidecar.applyRatings"), Name = "MediaSidecarApplyRatings" };
        Button close = new() { Content = Texts.T("action.close"), Name = "MediaSidecarClose" };
        CheckBox stars = new() { Name = "MediaSidecarRating" };
        CheckBox color = new() { Name = "MediaSidecarColor" };
        TextBlock picked = Wrap("", "MediaSidecarPicked");
        TextBlock mapping = Wrap("", "MediaSidecarTagMapping");
        TextBlock losses = Wrap("", "MediaSidecarLosses");
        TextBlock tagPreview = Wrap("", "MediaSidecarTagPreview");
        TextBlock status = Wrap("", "MediaSidecarStatus");
        TextBlock error = Wrap("", "MediaSidecarError");
        MediaSidecarCommitStatus commits = new();
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        status.Classes.Add("workspace-meta");
        // R15 cards: the target and how to pick a file; what the file contains (tag mapping, tags, rating and color choices); and the
        // data-loss notes as a warning card. Cards without content stay hidden until a file is read (RefreshCards).
        TextBlock targetLine = Wrap(Texts.T("media.sidecar.target", Path.GetFileName(entry.Asset.OriginalFileName ?? entry.Asset.Path),
            entry.Key.Thread, post.PostId, target.Target.Reference.RevisionKey), "MediaSidecarTarget");
        targetLine.Classes.Add("workspace-meta");
        TextBlock pairing = Wrap(Texts.T("media.sidecar.pairing"));
        pairing.Classes.Add("workspace-help");
        picked.Classes.Add("workspace-meta"); tagPreview.Classes.Add("workspace-meta");
        Control sourceCard = DialogSections.Section(null, new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { targetLine, pairing, browse, picked } });
        Control previewCard = DialogSections.Section(null, new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { mapping, tagPreview, stars, color } });
        Control lossesCard = DialogSections.WarningCard(losses);
        void RefreshCards()
        {
            picked.IsVisible = picked.Text?.Length > 0;
            tagPreview.IsVisible = tagPreview.Text?.Length > 0;
            previewCard.IsVisible = mapping.Text?.Length > 0 || tagPreview.IsVisible || stars.IsVisible || color.IsVisible;
            lossesCard.IsVisible = losses.Text?.Length > 0;
        }
        StackPanel body = new() { Spacing = WorkspaceMetrics.Space12, Children = { sourceCard, previewCard, lossesCard } };

        // Apply tags is the primary action; applying ratings is the second, managing one at the left edge (rule 2.1).
        DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(body), DialogFooter.Build(tags, new Control[] { close }, status,
            statusAbove: true, leading: new Control[] { ratings }), DialogFrame.ErrorStrip(error)), modal: true);
        dialog.Opened += (_, _) => browse.Focus();
        dialog.Closed += (_, _) => lifetime.Cancel();
        close.Click += (_, _) => dialog.Close();

        MediaSidecarImport? preview = null;
        MediaSidecarTagChanges? tagPlan = null;
        (int? Rating, string? Color)? ratingPlan = null;
        bool busy = false, applying = false, revoked = false, refocusBrowse = false;
        void RestoreBrowseFocus()
        {
            if (refocusBrowse && !busy && dialog.IsActive && browse.Focus())
                refocusBrowse = false;
        }
        dialog.Activated += (_, _) => Dispatcher.UIThread.Post(RestoreBrowseFocus, DispatcherPriority.Input);
        dialog.Closing += (_, e) => { if (applying && !revoked && !_isClosing) e.Cancel = true; };

        // Escape never closes while a file is read or a change is written; Close is disabled while writing.
        DialogEscape.Attach(dialog, isBusy: () => busy);

        void UpdateActions()
        {
            RefreshCards();
            browse.IsEnabled = !busy;
            close.IsEnabled = !applying;
            tags.IsEnabled = !busy && tagPlan is { Tags.Count: > 0 };
            ratings.IsEnabled = !busy && ratingPlan.HasValue && (stars.IsChecked == true || color.IsChecked == true);
            stars.IsEnabled = color.IsEnabled = !busy;
        }

        void ClearPreview()
        {
            preview = null;
            tagPlan = null;
            ratingPlan = null;
            mapping.Text = losses.Text = tagPreview.Text = string.Empty;
            stars.IsVisible = color.IsVisible = false;
            stars.IsChecked = color.IsChecked = false;
        }

        async Task RunAsync(Func<Task> action, string errorKey, bool writes = false)
        {
            if (busy) return;
            if (writes) error.Text = string.Empty;
            if (!Current()) { ClearPreview(); UpdateActions(); error.Text = Texts.T("media.sidecar.targetChanged"); return; }
            busy = true;
            applying = writes;
            UpdateActions();
            try { await action(); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (PrivateTagStoreException ex) when (ex.Error == PrivateTagStoreError.StaleRevision)
            { ClearPreview(); error.Text = Texts.T("media.sidecar.conflict"); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
                InvalidOperationException or PrivateTagStoreException)
            { if (!token.IsCancellationRequested) error.Text = Texts.T(errorKey); }
            finally
            {
                applying = busy = false;
                if (!token.IsCancellationRequested)
                {
                    UpdateActions();
                    if (writes) close.Focus();
                    else Dispatcher.UIThread.Post(RestoreBrowseFocus, DispatcherPriority.Input);
                }
            }
        }

        browse.Click += async (_, _) => await RunAsync(async () =>
        {
            if (!dialog.StorageProvider.CanOpen) { error.Text = Texts.T("settings.pickerUnavailable"); return; }
            refocusBrowse = true;
            IReadOnlyList<IStorageFile> files = await dialog.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Texts.T("media.sidecar.browse"), AllowMultiple = false,
                FileTypeFilter = [new FilePickerFileType(Texts.T("media.sidecar.formats")) { Patterns = ["*.json", "*.xmp"] }]
            });
            try
            {
                if (token.IsCancellationRequested || files.Count != 1) return;
                ClearPreview();
                picked.Text = error.Text = string.Empty;
                string? localPath = files[0].TryGetLocalPath();
                commits.SelectPair(localPath);
                status.Text = commits.Summary;
                if (localPath is not { } path)
                { error.Text = Texts.T("settings.pickerLocalOnly"); return; }
                try { await Task.Run(() => _session.VerifySidecarTargetAsync(entry, target, token), token); }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                {
                    if (!token.IsCancellationRequested) error.Text = Texts.T("media.sidecar.targetChanged");
                    return;
                }
                if (!Current()) { error.Text = Texts.T("media.sidecar.targetChanged"); return; }
                var loaded = await Task.Run(async () =>
                {
                    MediaSidecarImport sidecar = await MediaSidecarImport.ReadAsync(path, token).ConfigureAwait(false);
                    PrivateTagStoreSnapshot? tagsSnapshot = sidecar.Tags.Count > 0 ? _session.GetPrivateTagSnapshot().Snapshot : null;
                    var tagsForTarget = tagsSnapshot == null ? null : sidecar.PlanTags(tagsSnapshot, target);
                    (int? Rating, string? Color)? ratingsForTarget = null;
                    if (MediaSidecarImport.IsWritable(sidecar.RatingState) || MediaSidecarImport.IsWritable(sidecar.ColorState))
                    {
                        try { ratingsForTarget = _session.ReadSidecarRating(key); }
                        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
                    }
                    return (sidecar, tagsForTarget, ratingsForTarget);
                }, token);
                if (token.IsCancellationRequested) return;
                if (!Current()) { error.Text = Texts.T("media.sidecar.targetChanged"); return; }
                (preview, tagPlan, ratingPlan) = loaded;
                picked.Text = Texts.T("media.sidecar.selected", Path.GetFileName(path), preview.IsXmp ? "digiKam XMP" : "Hydrus JSON");
                mapping.Text = tagPlan is { } tagChanges
                    ? Texts.T("media.sidecar.tagsSummary", tagChanges.Tags.Count, tagChanges.AlreadyAssigned,
                        tagChanges.Repeated, tagChanges.Invalid, tagChanges.Aliases)
                    : Texts.T(preview.TagNoticeKey);
                tagPreview.Text = tagPlan == null ? "" : string.Join(Environment.NewLine, tagPlan.Tags);
                List<string> notes = new();
                if (preview.Tags.Count > 0) notes.Add(Texts.T("media.sidecar.tagOriginLoss"));
                if (preview.IsXmp) notes.Add(Texts.T("media.sidecar.ratingTarget"));
                if (preview.PickRejected) notes.Add(Texts.T("media.sidecar.rejectedPickLabel"));
                if (preview.UnsupportedMetadata) notes.Add(Texts.T("media.sidecar.unknownXmp"));
                if (preview.RatingState is DigiKamXmpFieldState.Rejected or DigiKamXmpFieldState.Unsupported)
                    notes.Add(Texts.T(preview.RatingState == DigiKamXmpFieldState.Rejected ? "media.sidecar.rejectedRating" : "media.sidecar.unsupportedRating"));
                if (preview.ColorState == DigiKamXmpFieldState.Unsupported) notes.Add(Texts.T("media.sidecar.unsupportedColor"));
                if (ratingPlan is { } old)
                {
                    stars.IsVisible = MediaSidecarImport.IsWritable(preview.RatingState) && old.Rating != preview.Rating;
                    stars.Content = Wrap(Texts.T("media.sidecar.ratingChange", RatingText(old.Rating), RatingText(preview.Rating)));
                    color.IsVisible = MediaSidecarImport.IsWritable(preview.ColorState) && old.Color != preview.Color;
                    color.Content = Wrap(Texts.T("media.sidecar.colorChange", ColorText(old.Color), ColorText(preview.Color)));
                    if (!stars.IsVisible && !color.IsVisible) notes.Add(Texts.T("media.sidecar.noRatingChanges"));
                }
                else if (MediaSidecarImport.IsWritable(preview.RatingState) || MediaSidecarImport.IsWritable(preview.ColorState))
                    notes.Add(Texts.T("media.sidecar.ratingsUnavailable"));
                losses.Text = string.Join(Environment.NewLine, notes);
            }
            finally { foreach (IStorageFile file in files) file.Dispose(); }
        }, "media.sidecar.readFailed");

        tags.Click += async (_, _) => await RunAsync(async () =>
        {
            if (tagPlan is not { Tags.Count: > 0 } plan) return;
            await _session.ImportSidecarTagsAsync(entry, target, plan.Tags, plan.Revision, token);
            tagPlan = null;
            if (token.IsCancellationRequested) return;
            mapping.Text = Texts.T("media.sidecar.tagsSaved", plan.Tags.Count);
            tagPreview.Text = string.Empty;
            commits.TagsSaved = mapping.Text;
            status.Text = commits.Summary;
        }, "media.sidecar.tagsFailed", writes: true);

        ratings.Click += async (_, _) => await RunAsync(async () =>
        {
            if (preview == null || ratingPlan is not { } old) return;
            var changes = preview.SelectChanges(old, stars.IsChecked == true, color.IsChecked == true);
            if (!await _session.ImportSidecarRatingsAsync(entry, target, old, changes, token))
            { ClearPreview(); error.Text = Texts.T("media.sidecar.conflict"); return; }
            if (!token.IsCancellationRequested)
            {
                commits.RatingsSaved = Texts.T("media.sidecar.ratingsSaved");
                status.Text = commits.Summary;
            }
            if (_isClosing) return;
            _archivePage?.RefreshMediaRatings();
            RefreshGalleryRating();
            RefreshMediaPageUserData();
            if (token.IsCancellationRequested) return;
            // Keep the other reviewable field available if the user imported only one.
            ratingPlan = changes;
            stars.IsVisible &= old.Rating == changes.Rating;
            color.IsVisible &= old.Color == changes.Color;
            stars.IsChecked = color.IsChecked = false;
        }, "media.sidecar.ratingsFailed", writes: true);
        stars.IsCheckedChanged += (_, _) => UpdateActions();
        color.IsCheckedChanged += (_, _) => UpdateActions();

        ClearPreview();
        UpdateActions();
        void RevokePreview() => Dispatcher.UIThread.Post(() =>
        {
            revoked = true;
            if (dialog.IsVisible) dialog.Close();
        }, DispatcherPriority.Send);
        var content = _session.LocalMediaContent;
        var catalog = _session.LocalMediaCatalog;
        bool booru = BooruMediaIdentity.IsBooruThread(entry.Key.Thread);
        if (booru)
        {
            content.Changed += RevokePreview;
            content.PreviewPresentationChanged += RevokePreview;
            if (catalog != null) catalog.LocalRatingChanged += RevokePreview;
        }
        try { await dialog.ShowDialog(this); }
        finally
        {
            if (booru)
            {
                content.Changed -= RevokePreview;
                content.PreviewPresentationChanged -= RevokePreview;
                if (catalog != null) catalog.LocalRatingChanged -= RevokePreview;
            }
        }
        if (Current()) gallery.FocusReturnTarget(origin, "media.sidecar.import").Focus();
    }

    private static TextBlock Wrap(string text, string? name = null) =>
        new() { Text = text, Name = name, TextWrapping = TextWrapping.Wrap };

    private static string RatingText(int? value) =>
        value?.ToString(Texts.Culture) ?? Texts.T("media.sidecar.empty");
    private static string ColorText(string? value) =>
        value == null ? Texts.T("media.sidecar.empty") : Texts.T("command.media.label." + value);
}
