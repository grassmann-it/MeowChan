using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public sealed partial class MediaPage
{
    private (CancellationTokenSource Cancellation, bool IncludesBooru)? _contactSheet;
    private int? _contactSheetMaxTiles;
    internal Func<int>? ContactSheetMaxTilesSource { get; set; }
    internal int ContactSheetMaxTiles
    {
        get => Math.Clamp(_contactSheetMaxTiles ?? ContactSheetMaxTilesSource?.Invoke() ?? Config.ContactSheetMaxTilesDefault,
            Config.ContactSheetMaxTilesMinimum, Config.ContactSheetMaxTilesMaximum);
        set
        {
            _contactSheetMaxTiles = Math.Clamp(value, Config.ContactSheetMaxTilesMinimum, Config.ContactSheetMaxTilesMaximum);
            UpdateSelectionBar();
        }
    }
    private Window? ContactSheetSaveOwner => TopLevel.GetTopLevel(this) is Window { StorageProvider.CanSave: true } owner ? owner : null;

    private void RevokeContactSheetForContentBoundary()
    {
        if (_contactSheet is { IncludesBooru: true } sheet) sheet.Cancellation.Cancel();
    }

    internal async Task ExportContactSheetAsync()
    {
        if (!_selContactSheet.IsEnabled) return;
        if (ContactSheetSaveOwner is not { } owner)
        {
            UpdateSelectionBar();
            ShowSelectionNote(Texts.T("media.selection.contactSheet.noSavePicker"));
            return;
        }

        int maxTiles = ContactSheetMaxTiles;
        MediaLibraryTile[] tiles = SelectedTiles.ToArray();
        if (tiles.Length < 1 || tiles.Length > maxTiles) return;
        Control? origin = owner.FocusManager?.GetFocusedElement() as Control;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime);
        // The preview admission checks every occurrence, even when the representative is local.
        bool includesBooru = tiles.Any(tile => BooruMediaIdentity.IsBooruThread(tile.Entry.Thread)
            || tile.Occurrences.Any(entry => BooruMediaIdentity.IsBooruThread(entry.Thread)));
        _contactSheet = (cancellation, includesBooru);
        _selectionBusy = true;
        UpdateSelectionBar();
        try
        {
            await ShowContactSheetDialogAsync(owner, tiles, maxTiles, cancellation);
        }
        finally
        {
            _contactSheet = null;
            _selectionBusy = false;
            if (!_lifetime.IsCancellationRequested)
            {
                UpdateSelectionBar();
                if (origin != null && !OwnedWindowOpen()) RestoreMediaMenuActionFocus(origin, () => !OwnedWindowOpen());
            }
        }
    }

    private async Task<(RenderTargetBitmap? Bitmap, int Missing)> RenderContactSheetAsync(
        MediaLibraryTile[] tiles, bool includeNames, int maxTiles, CancellationToken token, Action<int, int>? progress = null)
    {
        Bitmap?[] previews = new Bitmap?[tiles.Length];
        string?[]? names = includeNames ? new string?[tiles.Length] : null;
        int missing = 0;
        try
        {
            for (int i = 0; i < tiles.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                progress?.Invoke(i + 1, tiles.Length);
                MediaLibraryTile tile = tiles[i];
                if (BooruPreviewTreatmentForTile(tile) == BooruPreviewTreatment.Show)
                {
                    (Bitmap? preview, string? name) = await Task.Run(
                        () => LoadContactSheetTileAsync(tile, includeNames, token), token);
                    previews[i] = preview;
                    if (names != null) names[i] = name;
                }
                if (previews[i] == null) missing++;
            }
            token.ThrowIfCancellationRequested();
            return (missing == tiles.Length ? null : MediaContactSheet.Render(previews, names, Texts.Culture, maxTiles), missing);
        }
        finally
        {
            foreach (Bitmap? preview in previews)
                if (preview != null) MediaTileThumbnails.Release(preview);
        }
    }

    private async Task<(Bitmap? Preview, string? Name)> LoadContactSheetTileAsync(
        MediaLibraryTile tile, bool includeName, CancellationToken token)
    {
        if (AllowsThumbnail(tile, waitForProfile: true) != true) return (null, null);
        string? name = includeName ? MediaContactSheet.FileName(tile.Entry.Name) : null;
        if (tile.Entry.Presence != MediaLibraryPresence.Present || tile.Entry.Kind is not (SavedMediaKind.Image or SavedMediaKind.Video))
            return (null, name);
        try
        {
            // Use the representative for both the caption and preview of a grouped tile.
            MediaLibraryTile single = tile with { Occurrences = [tile.Entry] };
            Bitmap? preview = await MediaTileThumbnails.LoadAsync(single, OpenManifestAsync, PosterCacheDirectory, token).ConfigureAwait(false);
            return (preview, name);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (null, name);
        }
    }

    internal static string FormatContactSheetProgress(int current, int total) =>
        $"{Texts.T("media.selection.contactSheet.preparing")} ({current.ToString("N0", Texts.Culture)} / {total.ToString("N0", Texts.Culture)})";

    private async Task ShowContactSheetDialogAsync(Window owner, MediaLibraryTile[] tiles, int maxTiles, CancellationTokenSource cancellation)
    {
        Window dialog = DialogWindow.Create(Texts.T("media.selection.contactSheet.title"), DialogSize.S, modal: true, heightToContent: true);
        AutomationProperties.SetAutomationId(dialog, "MediaContactSheetOptions");
        TextBlock count = new()
        {
            Name = "MediaContactSheetCount",
            Text = MediaLibraryCatalog.SelectionCount(tiles.Length),
            Classes = { "workspace-meta" },
            TextWrapping = Avalonia.Media.TextWrapping.Wrap
        };
        AutomationProperties.SetAutomationId(count, count.Name);
        CheckBox names = new() { Content = Texts.T("media.selection.contactSheet.names") };
        AutomationProperties.SetAutomationId(names, "MediaContactSheetNames");
        StackPanel body = new()
        {
            Spacing = WorkspaceMetrics.Space8,
            Children = { count, names }
        };
        TextBlock status = new() { Classes = { "tnum" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        Button cancel = new() { Content = Texts.T("action.cancel") };
        Button choose = new() { Content = Texts.T("media.selection.contactSheet.choose"), Classes = { "primary" }, IsDefault = true };
        DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(body), DialogFooter.Build(choose, [cancel], status, statusAbove: true)), modal: true);

        Task operation = Task.CompletedTask;
        string? saved = null;
        bool closed = false;
        CancellationToken token = cancellation.Token;
        choose.Click += (_, _) =>
        {
            if (operation.IsCompleted && !token.IsCancellationRequested)
                operation = OpenActions.RunAsync(SaveAsync, "media.selection.contactSheet.save");
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => names.Focus();
        dialog.Closed += (_, _) =>
        {
            closed = true;
            if (saved == null) cancellation.Cancel();
        };
        // Escape never closes while the picker, the rendering or the saving runs; Cancel (which cancels the work) stays the way out.
        DialogEscape.Attach(dialog, isBusy: () => !operation.IsCompleted);
        using var dismiss = token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (!closed) dialog.Close();
        }));

        await dialog.ShowDialog(owner);
        await operation;
        if (!_lifetime.IsCancellationRequested && saved != null) ShowSelectionNote(saved);

        void Report(string? message)
        {
            status.Text = message;
            status.IsVisible = message != null;
        }

        async Task SaveAsync()
        {
            names.IsEnabled = choose.IsEnabled = false;
            Report(null);
            try
            {
                bool includeNames = names.IsChecked == true;
                using IStorageFile? destination = await dialog.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                {
                    Title = Texts.T("media.selection.contactSheet.save"),
                    SuggestedFileName = MediaContactSheet.SuggestedFileName(DateTimeOffset.Now),
                    DefaultExtension = "png",
                    FileTypeChoices = [new FilePickerFileType("PNG") { Patterns = ["*.png"] }]
                });
                token.ThrowIfCancellationRequested();
                if (destination == null) return;
                string path = destination.TryGetLocalPath() ?? throw new IOException("Missing local destination.");
                if (!Path.IsPathFullyQualified(path) || !string.Equals(Path.GetExtension(path), ".png", StringComparison.OrdinalIgnoreCase))
                    throw new IOException("The destination is not a local PNG file name.");
                Report(Texts.T("media.selection.contactSheet.preparing"));
                var (rendered, missing) = await RenderContactSheetAsync(tiles, includeNames, maxTiles, token,
                    (current, total) => { if (!closed) Report(FormatContactSheetProgress(current, total)); });
                using RenderTargetBitmap? bitmap = rendered;
                if (bitmap == null)
                {
                    Report(Texts.T("media.selection.contactSheet.empty"));
                    return;
                }
                string? publishedPath = await Task.Run(() => MediaContactSheet.TrySaveUnique(bitmap, path, token), token);
                if (publishedPath == null)
                {
                    Report(Texts.T("media.selection.contactSheet.existing"));
                    return;
                }
                saved = missing == 0 ? Texts.T("media.selection.contactSheet.saved")
                    : Texts.T("media.selection.contactSheet.skipped", missing);
                if (!closed) dialog.Close();
            }
            catch (OperationCanceledException) { }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
                or InvalidOperationException or NotSupportedException or ArgumentException)
            {
                Serilog.Log.Warning("Could not save the media contact sheet ({FailureType}).", error.GetType().Name);
                if (!closed) Report(Texts.T("media.selection.contactSheet.failed"));
            }
            finally
            {
                if (!closed) names.IsEnabled = choose.IsEnabled = true;
            }
        }
    }
}
