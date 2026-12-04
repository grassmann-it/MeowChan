using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    private const string CompareAction = "media.selection.compare";
    private const string CompareIcon = "columns";
    private readonly Button _selCompare = new() { Name = "MediaSelectionCompare" };
    private (MediaComparisonDialog Dialog, bool IncludesBooru)? _comparison;

    internal Func<IReadOnlyList<MediaLibraryEntry>, CancellationToken, Task<IReadOnlyList<GalleryEntry>>>? ResolveComparisonAsync { get; set; }

    internal Func<long>? ReadComparisonContentGeneration { get; set; }

    private void RevokeSelectionComparisonForContentBoundary()
    {
        if (_comparison is { } comparison && comparison.IncludesBooru && comparison.Dialog.IsVisible)
            comparison.Dialog.Close();
    }

    private void WireSelectionCompare()
    {
        CommandBindings.EnsureIconBeforeText(_selCompare, CompareIcon);
        ToolTip.SetShowOnDisabled(_selCompare, true);
        AutomationProperties.SetAutomationId(_selCompare, _selCompare.Name);
        _selCompare.Click += (_, _) => OpenActions.Start(() => OpenSelectionComparisonAsync(), CompareAction);
    }

    private void LocalizeSelectionCompare()
    {
        string label = Texts.T(CompareAction);
        _selCompare.Content = label;
        AutomationProperties.SetName(_selCompare, label);
    }

    private void UpdateSelectionCompare(int count, bool ready, string? reason)
    {
        bool images = count == 2 && SelectedTiles is { Count: 2 } pair && pair.All(tile => CanCompare(tile.Entry));
        SetAction(_selCompare, ready && images && ResolveComparisonAsync != null,
            reason ?? (images ? null : Texts.T("media.compare.needsImages")), ResolveComparisonAsync != null, CompareAction);
    }

    private static bool CanCompare(MediaLibraryEntry entry) =>
        entry.Presence == MediaLibraryPresence.Present && entry.Kind == SavedMediaKind.Image && entry.Directory != null;

    private async Task OpenSelectionComparisonAsync(Control? origin = null)
    {
        if (!_selCompare.IsEnabled || _comparison != null || _grid.Selection.Count != 2
            || ResolveComparisonAsync is not { } resolve || TopLevel.GetTopLevel(this) is not Window owner) return;
        MediaLibraryEntry[] selected = SelectedTiles.Select(tile => tile.Entry).ToArray();
        if (selected.Length != 2 || !selected.All(CanCompare)) return;

        bool includesBooru = selected.Any(entry => BooruMediaIdentity.IsBooruThread(entry.Thread));
        Func<long>? generation = includesBooru ? ReadComparisonContentGeneration : null;
        long? admittedGeneration = generation?.Invoke();
        bool Current() => !_lifetime.IsCancellationRequested && generation?.Invoke() == admittedGeneration;
        using MediaComparisonDialog dialog = new(selected, token => resolve(selected, token), Current);
        _comparison = (dialog, includesBooru);
        try
        {
            _ = PausePanelVideo();
            using CancellationTokenRegistration end = _lifetime.Register(() =>
                Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); }));
            await DialogWindow.ShowActiveDialogAsync<object?>(dialog, owner);
        }
        finally
        {
            _comparison = null;
            if (!_lifetime.IsCancellationRequested && IsEffectivelyVisible && !OwnedWindowOpen())
            {
                if (origin != null)
                    RestoreMediaMenuActionFocus(origin, () => !OwnedWindowOpen());
                else if ((!_selCompare.IsEffectivelyVisible || !_selCompare.Focus())
                    && (!_selMore.IsEffectivelyVisible || !_selMore.Focus()))
                    FocusGrid();
            }
        }
    }
}
