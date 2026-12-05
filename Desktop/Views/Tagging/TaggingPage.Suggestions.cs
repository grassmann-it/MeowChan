using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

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
        && SuggestionRowAllowed(item);

    private bool SuggestionRowAllowed(TagQueueItem item) =>
        RowForPanel(item.Key) is { } row ? RowsAllowed([row]) : _host.ReadLocalMediaBoundary().Allows(item.ToLibraryEntry());

    private async Task ShowTagSuggestionsAsync(TagQueueItem item)
    {
        if (!IsSuggestionTargetCurrent(item) || !HasSuggestions(item) || TopLevel.GetTopLevel(this) is not Window owner) return;
        (long Revision, int ThresholdPercent, IReadOnlyList<StoredTagSuggestion> Rows) review;
        try { review = await _host.LoadTagSuggestionsAsync(item.Sha256, item.Length, _lifetime.Token); }
        catch (OperationCanceledException) when (_queueWork.Ended) { return; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or TagSuggestionStoreException)
        {
            if (IsSuggestionTargetCurrent(item)) ShowStatus(Texts.T("tagging.page.suggestions.unavailable"));
            return;
        }
        if (!IsSuggestionTargetCurrent(item) || _suggestionAvailability?.Revision != review.Revision
            || _host.Config.TagSuggestionConfidencePercent != review.ThresholdPercent
            || !SuggestionRowAllowed(item)
            || CreateSuggestionsDialog(item.Name, review.Rows) is not { } dialog) return;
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
    {
        if (suggestions.Count == 0) return null;
        string title = Texts.T("tagging.page.suggestions.title");
        Window dialog = DialogWindow.Create(title, DialogSize.M, modal: true);
        TextBlock medium = new() { Text = mediaName, TextWrapping = TextWrapping.Wrap };
        SuggestionPresentation[] rows = suggestions.Select(PresentSuggestion).ToArray();
        ListBox body = new()
        {
            Name = "TaggingModelSuggestions",
            ItemsSource = rows,
            ItemTemplate = new FuncDataTemplate<SuggestionPresentation>((row, _) => row is null ? null : SuggestionRow(row))
        };
        body.ContainerPrepared += (_, e) => AutomationProperties.SetName(e.Container, rows[e.Index].AccessibleName);
        ScrollViewer.SetHorizontalScrollBarVisibility(body, Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(body, title);
        body.Margin = new Thickness(WorkspaceMetrics.SectionInset, 0, WorkspaceMetrics.SectionInset, WorkspaceMetrics.SectionInset);
        Button close = new() { Content = Texts.T("action.close") };
        close.Click += (_, _) => dialog.Close();
        DialogWindow.Frame(dialog, DialogFrame.Build(medium, body, DialogFooter.Build(close), fillBody: true), modal: true);
        DialogEscape.Attach(dialog, close: () => dialog.Close());
        dialog.Opened += (_, _) => body.Focus();
        return dialog;
    }

    private sealed record SuggestionPresentation(string Name, string Details, string Origin)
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
        return new(row.Name, details, origin);
    }

    private static StackPanel SuggestionRow(SuggestionPresentation row) => new()
        {
            Children =
            {
                new TextBlock { Text = row.Name, TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = row.Details, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } },
                new TextBlock { Text = row.Origin, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } }
            }
        };
}
