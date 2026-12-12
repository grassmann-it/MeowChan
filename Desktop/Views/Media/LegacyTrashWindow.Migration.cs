using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

internal sealed partial class LegacyTrashWindow
{
    internal sealed record MigrationActions(
        Func<CancellationToken, Task<IReadOnlyList<FavoriteAssetKey>>> Read,
        Func<FavoriteAssetKey, CancellationToken, Task> Remove,
        Func<FavoriteAssetKey, CancellationToken, Task<LegacyTrashPreview>> Prepare,
        Func<LegacyTrashPreview, FavoriteAssetKey, CancellationToken, Task> Park,
        Func<LegacyTrashPreview, CancellationToken, Task<IReadOnlyList<TrashProfileWarning>>>? ReadWarnings = null);

    private readonly ListBox _pending = CreateList();
    private readonly Button _switchList = Button("MediaTrashSwitchList", "legacyTrash.title");
    private readonly TextBlock _pendingHint = Line(text: Texts.T("mediaTrash.pendingHint"));
    private readonly Button _keepPending = IconButtons.WithText(Button("MediaTrashKeepPending", "mediaTrash.keepOriginal"), "check");
    private readonly Button _parkPending = IconButtons.WithText(Button("MediaTrashParkPending", "existingMediaTrash.action"), "trash-2");
    private bool _showPending;

    private void InitializeMigrationList()
    {
        _pending.Name = "MediaTrashPending";
        AutomationProperties.SetAutomationId(_pending, "MediaTrashPending");
        _pending.ItemTemplate = new FuncDataTemplate<FavoriteAssetKey>((key, _) => key == null ? null : Line(text:
            BooruMediaIdentity.TryGetPostKey(key.Thread, out var post)
                ? Texts.T("mediaTrash.pendingBooru", post.PostId)
                : Texts.T("mediaTrash.pendingOrigin", string.Join(" / ", key.Thread.Source, key.Thread.Board, key.Thread.Thread))));
        _pending.SelectionChanged += (_, _) => RenderSelection();
        _switchList.Click += (_, _) =>
        {
            if (_busy || !_loaded) return;
            _showPending = !_showPending;
            RenderSelection();
            FocusEntries();
        };
        _keepPending.Click += (_, _) => OpenActions.Start(() => RunAsync(KeepPendingAsync), "media-trash.keep-original");
        _parkPending.Click += (_, _) => OpenActions.Start(() => RunAsync(ParkPendingAsync), "media-trash.move-pending");
    }

    private void SetPending(IReadOnlyList<FavoriteAssetKey> pending)
    {
        var selected = _pending.SelectedItem as FavoriteAssetKey;
        _pending.ItemsSource = pending;
        _pending.SelectedItem = selected != null && pending.Contains(selected) ? selected : pending.FirstOrDefault();
    }

    private void UpdateMigrationActions()
    {
        string title = Texts.T("mediaTrash.pendingCount", _pending.ItemCount);
        AutomationProperties.SetName(_pending, title);
        _switchList.Content = _showPending ? Texts.T("legacyTrash.title") : title;
        _switchList.IsVisible = _showPending || _pending.ItemCount > 0;
        _switchList.IsEnabled = !_busy && _loaded;
        _pending.IsEnabled = !_busy;
        _keepPending.IsVisible = _parkPending.IsVisible = _showPending && _pending.SelectedItem != null;
        _keepPending.IsEnabled = _parkPending.IsEnabled = !_busy && _loaded && _keepPending.IsVisible;
    }

    private Task KeepPendingAsync(CancellationToken token) =>
        _showPending && _pending.SelectedItem is FavoriteAssetKey key && _actions.Migration is { } migration
            ? MutateAndRefreshAsync(ct => migration.Remove(key, ct), token) : Task.CompletedTask;

    private async Task ParkPendingAsync(CancellationToken token)
    {
        if (!_showPending || _pending.SelectedItem is not FavoriteAssetKey key || _actions.Migration is not { } migration) return;
        long revision = _boundaryRevision;
        LegacyTrashPreview preview = await ReadWithStatusAsync("mediaTrash.checkingEntry", ct => migration.Prepare(key, ct), token);
        if (revision != _boundaryRevision) return;
        if (preview.Selection.IsShared)
        {
            SetMessage(_error, Texts.T("mediaTrash.shared"));
            return;
        }
        var warnings = migration.ReadWarnings is { } read
            ? await read(preview, token) : [];
        if (revision != _boundaryRevision) return;
        string detail = string.Join(Environment.NewLine, warnings.Select(warning => warning.LocalizedMessage)
            .Prepend(Texts.T("mediaTrash.pendingParkHint")));
        var prompt = DialogPrompt.Build(Texts.T("existingMediaTrash.action"),
            Texts.T("mediaTrash.pendingPark", preview.Snapshot.Original.Name, SizeText.Format(preview.Snapshot.Evidence.Length)),
            Texts.T("existingMediaTrash.action"), Texts.T("action.cancel"), danger: false, automationId: "MediaTrashMigrationConfirm",
            detail: detail);
        if (await ShowConfirmationAsync<bool>(prompt.Window) && revision == _boundaryRevision)
            await MutateAndRefreshAsync(ct => migration.Park(preview, key, ct), token);
    }
}
