using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly Button _collections = new() { Name = "MediaCollections", IsVisible = false };
    private MediaCollectionStore? _collectionStore;
    private bool _collectionsDialogOpen;

    internal bool CollectionsMovedUnderMore => !_collectionsFit || !_headerBody.IsVisible;

    internal void AttachCollections(MediaCollectionStore store)
    {
        _collectionStore = store;
        RefreshWorkView();
    }

    private void LocalizeCollections()
    {
        string label = Texts.T("media.collections.title") + "…";
        _collections.Content = label;
        CommandBindings.EnsureIconBeforeText(_collections, "layers");
        AutomationProperties.SetAutomationId(_collections, _collections.Name);
        AutomationProperties.SetName(_collections, label);
    }

    private void RequestCollections()
    {
        _more.Flyout?.Hide();
        OpenActions.Start(OpenCollectionsAsync, "media.collections.open");
    }

    private async Task OpenCollectionsAsync()
    {
        if (_lifetime.IsCancellationRequested || _collectionsDialogOpen || _collectionStore is not { } store
            || TopLevel.GetTopLevel(this) is not Window owner) return;
        MediaCollectionDefinition? capture;
        string? refusal = null;
        try { capture = CaptureCollection(); }
        catch (Exception error) when (error is InvalidDataException or ArgumentException)
        {
            capture = null;
            refusal = Texts.T(_scopedAlbum is not null ? "media.albums.collectionScope" : HasField(MediaFilterField.Threads) ? "media.collections.threadSet" : "media.collections.invalidFilter");
        }
        _collectionsDialogOpen = true;
        try
        {
            var dialog = new MediaCollectionsDialog(store, capture, refusal, _lifetime, DescribeCollection);
            using CancellationTokenRegistration end = _lifetime.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (dialog.IsVisible) dialog.Close();
            }));
            MediaCollectionDefinition? apply = await DialogWindow.ShowActiveDialogAsync<MediaCollectionDefinition?>(dialog, owner);
            if (_lifetime.IsCancellationRequested) return;
            if (apply is not null)
            {
                ApplyCollection(apply);
                FocusGrid();
            }
            else if ((!_collections.IsEffectivelyVisible || !_collections.Focus()) && _more.IsEffectivelyVisible)
                _more.Focus();
        }
        finally { _collectionsDialogOpen = false; }
    }

    internal MediaCollectionDefinition CaptureCollection()
    {
        if (_scopedAlbum is not null) throw new InvalidDataException("A saved media collection cannot include a fixed album.");
        return MediaCollectionDefinition.Capture(FilterTerms,
            _tagMode.SelectedIndex == 1 ? ArchiveTagMatch.Any : ArchiveTagMatch.All);
    }

    internal string DescribeCollection(MediaCollectionDefinition collection)
    {
        MediaFilterTerm[] terms = collection.FilterTerms();
        if (terms.Length == 0) return Texts.T("media.collections.noFilters");
        string? scopeValue = terms.FirstOrDefault(term => term.Field == MediaFilterField.In)?.Value;
        MediaTextFields scope = MediaFilterTerm.TextFieldsOf(scopeValue) ?? MediaTextFields.All;
        List<string> lines = [];
        bool hasSearch = terms.Any(term => term.Field == MediaFilterField.Name);
        foreach (MediaFilterTerm term in MediaFilterTermSet.Ordered(terms))
        {
            string? label = term.Field switch
            {
                MediaFilterField.Name when scope != MediaTextFields.All =>
                    Texts.T("media.filter.nameChipScoped", term.Value.Trim(), TextScopeNames(scope)),
                MediaFilterField.Name => Texts.T("media.filter.nameChip", term.Value.Trim()),
                MediaFilterField.In when !hasSearch => Texts.T("search.scope.name",
                    scope == MediaTextFields.All ? Texts.T("search.scope.media") : TextScopeNames(scope)),
                MediaFilterField.Thread when !BooruMediaIdentity.TryGetPostKey(term.Resource, out _) =>
                    Texts.T("media.filter.threadChip", $"{term.Resource?.Source} /{term.Resource?.Board}/ #{term.Value}"),
                _ => TermLabel(term)?.Label
            };
            if (label is not null) lines.Add(label);
        }
        if (terms.Count(term => term.Field == MediaFilterField.Tag && !term.Exclude) > 1)
            lines.Add(Texts.T(collection.TagMatch == ArchiveTagMatch.Any ? "tags.filter.matchAny" : "tags.filter.matchAll"));
        return lines.Count == 0 ? Texts.T("media.collections.noFilters") : string.Join(Environment.NewLine, lines);
    }

    internal void ApplyCollection(MediaCollectionDefinition collection)
    {
        if (_lifetime.IsCancellationRequested) return;
        ApplyFilterTerms(collection.FilterTerms(), collection.TagMatch);
    }

    private void ApplyFilterTerms(IReadOnlyList<MediaFilterTerm> terms, ArchiveTagMatch tagMatch)
    {
        SetAlbumScope(null);
        string text = terms.FirstOrDefault(term => term.Field == MediaFilterField.Name)?.Value ?? string.Empty;
        string? scope = terms.FirstOrDefault(term => term.Field == MediaFilterField.In)?.Value;
        ResourceId? thread = terms.FirstOrDefault(term => term.Field == MediaFilterField.Thread)?.Resource;
        _localizing = true;
        try
        {
            _nameFilter.SetTextSilently(text);
            _textScope = scope is null ? MediaTextFields.All : MediaFilterTerm.TextFieldsOf(scope)!.Value;
            _tagMode.SelectedIndex = tagMatch == ArchiveTagMatch.Any ? 1 : 0;
            _terms.Clear();
            _terms.AddRange(terms.Where(term => term.Field is not (MediaFilterField.Name or MediaFilterField.In)));
            _threadTitle = thread is null ? null : _snapshot?.Entries.FirstOrDefault(entry => entry.Thread == thread)?.ThreadTitle
                ?? "#" + thread.Thread;
            SyncFilterControls();
        }
        finally { _localizing = false; }
        ClearQueryHint();
        RenderTagOptions();
        FilterEdited();
    }
}
