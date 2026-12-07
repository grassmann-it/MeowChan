using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class TaggingPage
{
    private TagSuggestionAvailability? _suggestionAvailability;
    private Window? _suggestionsDialog;

    private async Task AttachSuggestionAvailabilityAsync()
    {
        if (_suggestionAvailability != null || _queueWork.Ended) return;
        try
        {
            TagSuggestionAvailability index = await _host.LoadTagSuggestionAvailabilityAsync(_lifetime.Token);
            if (_queueWork.Ended || _suggestionAvailability != null) return;
            _suggestionAvailability = index;
            index.Changed += OnSuggestionAvailabilityChanged;
            UpdateSuggestionButton();
        }
        catch (OperationCanceledException) when (_queueWork.Ended) { }
        catch (InvalidOperationException) { } // Session not ready or busy; retry on the next activation.
    }

    private void OnSuggestionAvailabilityChanged() => Dispatcher.UIThread.Post(() =>
    {
        if (!_queueWork.Ended) UpdateSuggestionButton();
    });

    private void UpdateSuggestionButton()
    {
        bool visible = SelectedCount == 1 && Lead?.Item is { } item && HasSuggestions(item);
        if (!visible && _selSuggestions.IsFocused) ActiveList.Focus();
        _selSuggestions.IsVisible = visible;
    }

    // Model suggestions (including a predicted rating) describe the medium: none for a row outside the content boundary.
    private bool HasSuggestions(TagQueueItem item) =>
        _suggestionAvailability?.Contains(item.Sha256, item.Length, _host.Config.TagSuggestionConfidencePercent) == true
        && TaggingItemAllowedForDisplay(item);

    private bool SuggestionRowAllowed(TagQueueItem item) =>
        RowForPanel(item.Key) is { } row ? RowsAllowed([row]) : _host.ReadLocalMediaBoundary().Allows(item.ToLibraryEntry());

    private async Task ShowTagSuggestionsAsync(TagQueueItem item)
    {
        if (_suggestionsDialog is not null || !IsSuggestionTargetCurrent(item) || !HasSuggestions(item)
            || TopLevel.GetTopLevel(this) is not Window owner) return;
        MediaLibraryEntry entry = EntryOf(item);
        MediaTagSubject? subject = MediaTagSubjects.Of(entry);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(BoundaryToken());
        CancellationToken token = lifetime.Token;
        (long Revision, int ThresholdPercent, IReadOnlyList<StoredTagSuggestion> Rows, Guid? Undo) review;
        try { review = await _host.LoadTagSuggestionsAsync(item.Sha256, item.Length, token, subject); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or TagSuggestionStoreException)
        {
            if (IsSuggestionTargetCurrent(item)) ShowStatus(Texts.T("tagging.page.suggestions.unavailable"));
            return;
        }
        if (_suggestionsDialog is not null || token.IsCancellationRequested || !IsSuggestionTargetCurrent(item) || _suggestionAvailability?.Revision != review.Revision
            || _host.Config.TagSuggestionConfidencePercent != review.ThresholdPercent
            || !SuggestionRowAllowed(item)) return;

        bool CurrentForWrite() => !token.IsCancellationRequested && _host.ReadLocalMediaBoundary().Allows(entry);
        async Task<TagReviewResult?> Accept(Window dialog, StoredTagSuggestion[] rows, long revision)
        {
            if (subject is null || !IsSuggestionTargetCurrent(item) || !CurrentForWrite()) return null;
            var snapshot = _host.GetPublishedPrivateTagSnapshot().Snapshot
                ?? throw new PrivateTagStoreException(PrivateTagStoreError.TargetUnavailable);
            var inputs = rows.Select(row => new TagRuleInput(row.Name, subject, new TagRuleOrigin.Model(row, revision))).ToArray();
            var preview = await _host.PreviewTagPromotionAsync(inputs, snapshot.Revision, CurrentForWrite, token);
            if (!dialog.IsVisible || !IsSuggestionTargetCurrent(item) || !CurrentForWrite()
                || !await TagPromotionDialog.ConfirmAsync(dialog, preview, snapshot, mapped =>
                {
                    var presentation = PresentSuggestion(((TagRuleOrigin.Model)mapped.Input.Origin).Suggestion);
                    return (presentation.Origin, presentation.Name + " · " + presentation.Details);
                }, token) || !IsSuggestionTargetCurrent(item)) return null;
            return await _host.AcceptTagPromotionAsync(preview, entry, CurrentForWrite, token);
        }
        var actions = subject is null ? null : new ReviewActions(review.Revision, review.ThresholdPercent, review.Undo,
            Accept, (row, revision) => _host.RejectTagReviewAsync(row, revision, CurrentForWrite, token),
            (undo, revision) => _host.UndoTagReviewAsync(undo, revision, CurrentForWrite, token), token);
        if (CreateSuggestionsDialog(item.Name, review.Rows, actions) is not { } dialog) return;
        dialog.Closed += (_, _) => lifetime.Cancel();
        Control? origin = owner.FocusManager?.GetFocusedElement() as Control;
        _suggestionsDialog = dialog;
        try { await dialog.ShowDialog(owner); }
        finally { if (ReferenceEquals(_suggestionsDialog, dialog)) _suggestionsDialog = null; }
        if (IsSuggestionTargetCurrent(item) && (origin is not { IsEffectivelyVisible: true, IsEffectivelyEnabled: true }
            || !origin.Focus())) ActiveList.Focus();
    }

    private bool IsSuggestionTargetCurrent(TagQueueItem item) => !_queueWork.Ended && IsEffectivelyVisible && SelectedCount == 1
        && Lead?.Item is { } current && current.Key == item.Key && current.Sha256 == item.Sha256 && current.Length == item.Length;

    internal static Window? CreateSuggestionsDialog(string mediaName, IReadOnlyList<StoredTagSuggestion> suggestions)
        => CreateSuggestionsDialog(mediaName, suggestions, null);

    private sealed record ReviewActions(long Revision, int Threshold, Guid? Undo,
        Func<Window, StoredTagSuggestion[], long, Task<TagReviewResult?>> Accept,
        Func<StoredTagSuggestion, long, Task<TagReviewResult>> Reject, Func<Guid, long, Task<TagReviewResult>> Revert,
        CancellationToken Token);

    private static Window? CreateSuggestionsDialog(string mediaName, IReadOnlyList<StoredTagSuggestion> suggestions, ReviewActions? actions)
    {
        if (suggestions.Count == 0) return null;
        string title = Texts.T("tagging.page.suggestions.title");
        Window dialog = DialogWindow.Create(title, DialogSize.M, modal: true);
        TextBlock medium = DialogSections.Subtitle(mediaName);
        SuggestionPresentation[] rows = suggestions.Select(PresentSuggestion).ToArray();
        ListBox body = new()
        {
            Name = "TaggingModelSuggestions",
            SelectionMode = actions is null ? SelectionMode.Single : SelectionMode.Multiple | SelectionMode.Toggle,
            ItemsSource = rows,
            ItemTemplate = new FuncDataTemplate<SuggestionPresentation>((row, _) => row is null ? null : SuggestionRow(row))
        };
        body.ContainerPrepared += (_, e) => AutomationProperties.SetName(e.Container, rows[e.Index].AccessibleName);
        ScrollViewer.SetHorizontalScrollBarVisibility(body, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(body, title);
        Button close = new() { Content = Texts.T("action.close"), Classes = { "subtle" } };
        close.Click += (_, _) => dialog.Close();
        Control footer = DialogFooter.Build(close);
        if (actions is not null)
        {
            long revision = actions.Revision;
            Guid? undoId = actions.Undo;
            bool busy = false;
            TextBlock status = new() { TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
            Button preview = new() { Name = "PreviewModelTagPromotion", Content = Texts.T("tags.promotion.preview"), Classes = { "primary" } };
            Button reject = new() { Name = "RejectModelTagSuggestion", Content = Texts.T("tags.promotion.reject") };
            Button undo = new() { Name = "UndoModelTagReview", Content = Texts.T("tags.promotion.undo") };
            IconButtons.WithText(reject, "x");
            IconButtons.WithText(undo, "corner-up-left");
            ToolTip.SetShowOnDisabled(preview, true);
            ToolTip.SetShowOnDisabled(reject, true);
            ToolTip.SetShowOnDisabled(undo, true);
            StoredTagSuggestion[] Selected() => body.SelectedItems?.OfType<SuggestionPresentation>()
                .Select(row => row.Source).ToArray() ?? [];
            void Update()
            {
                var selected = Selected();
                bool pending = selected.Length > 0 && selected.All(row => row.State == TagSuggestionState.Pending);
                preview.IsEnabled = !busy && pending;
                reject.IsEnabled = !busy && pending && selected.Length == 1;
                undo.IsEnabled = !busy && undoId is not null;
            }
            async Task Run(Func<Task<TagReviewResult?>> command)
            {
                if (busy || actions.Token.IsCancellationRequested) return;
                busy = true;
                status.Text = null;
                Update();
                try
                {
                    if (await command() is not { } result || actions.Token.IsCancellationRequested || !dialog.IsVisible) return;
                    var first = suggestions[0];
                    revision = result.Snapshot.Revision;
                    undoId = result.Operation.Kind == TagReviewKind.Undo ? null : result.Operation.OperationId;
                    rows = result.Snapshot.ReviewFor(first.MediaSha256, first.MediaLength, actions.Threshold / 100.0)
                        .Select(PresentSuggestion).ToArray();
                    body.ItemsSource = rows;
                }
                catch (OperationCanceledException) when (actions.Token.IsCancellationRequested) { }
                catch (Exception error) when (error is not OutOfMemoryException)
                { if (!actions.Token.IsCancellationRequested) status.Text = Texts.T(TagPromotionDialog.Error(error)); }
                finally { busy = false; Update(); }
            }
            preview.Click += async (_, _) =>
            {
                var selected = Selected();
                if (selected.DistinctBy(row => row.TagKey).Count() != selected.Length)
                { status.Text = Texts.T("tags.promotion.alternatives"); return; }
                await Run(() => actions.Accept(dialog, selected, revision));
            };
            reject.Click += async (_, _) =>
            {
                if (Selected() is [var row]) await Run(async () => await actions.Reject(row, revision));
            };
            undo.Click += async (_, _) =>
            {
                if (undoId is { } id) await Run(async () => await actions.Revert(id, revision));
            };
            body.SelectionChanged += (_, _) => Update();
            Update();
            footer = DialogFooter.Build(preview, [close], status, statusAbove: true, leading: [reject, undo]);
        }
        DialogWindow.Frame(dialog, DialogFrame.Build(medium, DialogFrame.Body(body), footer, fillBody: true), modal: true);
        DialogEscape.Attach(dialog, close: () => dialog.Close());
        dialog.Opened += (_, _) => body.Focus();
        return dialog;
    }

    private sealed record SuggestionPresentation(string Name, string Details, string Origin, StoredTagSuggestion Source)
    {
        internal string AccessibleName => string.Join(Environment.NewLine, Name, Details, Origin);
    }

    private static SuggestionPresentation PresentSuggestion(StoredTagSuggestion row)
    {
        TagSuggestionProvenance source = row.Provenance;
        string categoryKey = "booru.tagCategory." + row.Category;
        string category = row.Category == "Rating" ? Texts.T("tagging.page.suggestions.contentRating")
            : Texts.T(BuiltInCatalog.English.ContainsKey(categoryKey) ? categoryKey : "booru.tagCategory.Unknown");
        string details = string.Join(" · ", category, row.Confidence.ToString("P1", Texts.Culture),
            Texts.T("tagging.page.suggestions.state." + row.State));
        string origin = Texts.T("tagging.page.suggestions.origin", source.ModelId, source.ModelRevision,
            source.PluginId, source.PluginVersion, source.TaggerKey);
        return new(row.Name, details, origin, row);
    }

    // Three distinct tiers per row (D0): the tag in its category colour and semi-bold, the meta line (category · confidence ·
    // state) small with tabular figures, the model provenance quiet in caption size.
    private static StackPanel SuggestionRow(SuggestionPresentation row) => new()
        {
            Spacing = WorkspaceMetrics.Space4,
            Margin = new Thickness(WorkspaceMetrics.Space4),
            Children =
            {
                TagName(row),
                new TextBlock { Text = row.Details, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta", "tnum" } },
                new TextBlock { Text = row.Origin, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } }.CaptionText()
            }
        };

    private static TextBlock TagName(SuggestionPresentation row)
    {
        TextBlock name = new() { Text = row.Name, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeight.SemiBold };
        name[!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.TagCategory." + CategoryToken(row.Source.Category));
        return name;
    }

    // Artist, Copyright, Character and Meta carry their own colour; everything else (Rating, Unknown) reads as General.
    private static string CategoryToken(string category) =>
        category is "Artist" or "Copyright" or "Character" or "Meta" ? category : "General";
}
