using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan;

public sealed partial class MediaPage
{
    private readonly Button _savedFilters = new() { Name = "MediaSavedFilters", IsVisible = false,
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left };
    private DesktopSessionHost? _savedFilterHost;

    internal void AttachSavedFilters(DesktopSessionHost host)
    {
        _savedFilterHost = host;
        _savedFilters.IsVisible = true;
        _savedFilters.Click += async (_, _) => await OpenSavedFiltersAsync();
    }

    private async Task OpenSavedFiltersAsync()
    {
        if (_savedFilterHost is not { } host || _lifetime.IsCancellationRequested || !_savedFilters.IsEnabled
            || TopLevel.GetTopLevel(this) is not Window owner || owner.OwnedWindows.Any(window => window.IsVisible)) return;
        _savedFilters.IsEnabled = false;
        try
        {
            var terms = FilterTerms;
            string query = SavedFilterQuery(terms, _scopedAlbum is not null, _collectionMembers is not null);
            bool anyTags = _tagMode.SelectedIndex == 1;
            SavedFilterSnapshot snapshot = await Task.Run(host.GetSavedFilters, _lifetime);
            if (_lifetime.IsCancellationRequested || !IsEffectivelyVisible) return;
            SavedFilterDialog dialog = new(snapshot, query.Length == 0 ? null
                : (name, token) => host.SaveMediaFilterAsync(name, query, anyTags, token),
                host.DeleteMediaFilterAsync, TryApplySavedFilter, _lifetime);
            using CancellationTokenRegistration close = _lifetime.Register(() => Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); }));
            await dialog.ShowDialog(owner);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            if (!_lifetime.IsCancellationRequested) ShowFilterError(Texts.T("media.savedFilters.loadFailed"));
        }
        finally { _savedFilters.IsEnabled = true; }
    }

    // An album or a set of checked media is a fixed set of media that a filter text cannot carry: saving would silently widen it.
    internal static string SavedFilterQuery(IReadOnlyList<MediaFilterTerm> terms, bool scopedAlbum, bool checkedMedia) =>
        !scopedAlbum && !checkedMedia && terms.All(term => MediaFilterTerm.HasQueryText(term.Field))
            ? MediaFilterQuery.Serialize(terms) : string.Empty;

    internal bool TryApplySavedFilter(SavedFilter filter)
    {
        if (_lifetime.IsCancellationRequested) return false;
        var vocabulary = QueryVocabulary(out _, localized: false, useSourceKinds: filter.UsesSourceKinds);
        var parsed = MediaFilterQuery.Parse(filter.QueryText, vocabulary);
        // Existing filters retain all their terms after a setting is lowered. Validate the complete filter against the core ceiling.
        var applied = MediaFilterQuery.Apply([], parsed, (_, _) => null);
        if (applied.Kept.Count != 0) return false;
        var terms = applied.Remainder.Length == 0 ? applied.Terms
            : applied.Terms.Append(MediaFilterTerm.Name(applied.Remainder)).ToArray();
        ArchiveTagMatch tagMatch = filter.AnyTags ? ArchiveTagMatch.Any : ArchiveTagMatch.All;
        try { _ = MediaFilterTerms.ToFilter(terms, tagMatch); }
        catch (ArgumentException) { return false; }
        ApplyFilterTerms(terms, tagMatch);
        return true;
    }
}
