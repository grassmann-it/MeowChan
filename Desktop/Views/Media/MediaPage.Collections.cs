using System;
using System.IO;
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
    private const string CollectionsWorkViewId = "media.toolbar.collections";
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
        string label = Texts.T("media.collections.title");
        _collections.Content = label;
        CommandBindings.EnsureIconBeforeText(_collections, "layers");
        AutomationProperties.SetAutomationId(_collections, _collections.Name);
        AutomationProperties.SetName(_collections, label);
        ToolTip.SetTip(_collections, label);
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
            refusal = Texts.T(HasField(MediaFilterField.Threads) ? "media.collections.threadSet" : "media.collections.invalidFilter");
        }
        _collectionsDialogOpen = true;
        try
        {
            var dialog = new MediaCollectionsDialog(store, capture, refusal, _lifetime);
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

    internal MediaCollectionDefinition CaptureCollection() => MediaCollectionDefinition.Capture(FilterTerms,
        _tagMode.SelectedIndex == 1 ? ArchiveTagMatch.Any : ArchiveTagMatch.All);

    internal void ApplyCollection(MediaCollectionDefinition collection)
    {
        if (_lifetime.IsCancellationRequested) return;
        MediaFilterTerm[] terms = collection.FilterTerms();
        string text = terms.FirstOrDefault(term => term.Field == MediaFilterField.Name)?.Value ?? string.Empty;
        string? scope = terms.FirstOrDefault(term => term.Field == MediaFilterField.In)?.Value;
        ResourceId? thread = terms.FirstOrDefault(term => term.Field == MediaFilterField.Thread)?.Resource;
        _localizing = true;
        try
        {
            _nameFilter.SetTextSilently(text);
            _textScope = scope is null ? MediaTextFields.All : MediaFilterTerm.TextFieldsOf(scope)!.Value;
            _tagMode.SelectedIndex = collection.TagMatch == ArchiveTagMatch.Any ? 1 : 0;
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
