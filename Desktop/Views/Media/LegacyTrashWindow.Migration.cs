using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Favorites;

namespace MeowChan.Desktop;

internal sealed partial class LegacyTrashWindow
{
    internal sealed record MigrationActions(
        Func<CancellationToken, Task<IReadOnlyList<FavoriteAssetKey>>> Read,
        Func<FavoriteAssetKey, CancellationToken, Task> Remove,
        Func<FavoriteAssetKey, CancellationToken, Task<LegacyTrashPreview>> Prepare,
        Func<LegacyTrashPreview, FavoriteAssetKey, CancellationToken, Task> Park);

    private readonly ListBox _pending = new() { Name = "MediaTrashPending", MaxHeight = 140 };
    private readonly Expander _migrationPanel = new() { IsVisible = false };
    private readonly Button _keepPending = Button("MediaTrashKeepPending", "mediaTrash.keepOriginal");
    private readonly Button _parkPending = Button("MediaTrashParkPending", "existingMediaTrash.action");

    private Control BuildMigrationPanel()
    {
        string title = Texts.T("mediaTrash.pending");
        _migrationPanel.Header = title;
        AutomationProperties.SetName(_pending, title);
        _pending.ItemTemplate = new FuncDataTemplate<FavoriteAssetKey>((key, _) => key == null ? null : new TextBlock
        {
            Text = Texts.T("mediaTrash.pendingRow", key.MediaIdentifier, key.Thread.Source, key.Thread.Board, key.Thread.Thread)
                + " · " + key.Variant + " · " + key.Sha256[..12],
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        _pending.SelectionChanged += (_, _) => UpdateMigrationActions();
        _keepPending.Click += (_, _) => OpenActions.Start(() => RunAsync(KeepPendingAsync), "media-trash.keep-original");
        _parkPending.Click += (_, _) => OpenActions.Start(() => RunAsync(ParkPendingAsync), "media-trash.move-pending");
        _migrationPanel.Content = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space8,
            Children =
            {
                Line(text: Texts.T("mediaTrash.pendingHint")), _pending,
                new WrapPanel { ItemSpacing = WorkspaceMetrics.Space8, Children = { _keepPending, _parkPending } }
            }
        };
        return _migrationPanel;
    }

    private void SetPending(IReadOnlyList<FavoriteAssetKey> pending)
    {
        var selected = _pending.SelectedItem as FavoriteAssetKey;
        _pending.ItemsSource = pending;
        _pending.SelectedItem = selected != null && pending.Contains(selected) ? selected : pending.FirstOrDefault();
        if (!_migrationPanel.IsVisible && pending.Count > 0) _migrationPanel.IsExpanded = true;
        _migrationPanel.IsVisible = pending.Count > 0;
        UpdateMigrationActions();
    }

    private void UpdateMigrationActions()
    {
        _pending.IsEnabled = !_busy;
        _keepPending.IsEnabled = _parkPending.IsEnabled = !_busy && _pending.SelectedItem is FavoriteAssetKey;
    }

    private Task KeepPendingAsync(CancellationToken token) =>
        _pending.SelectedItem is FavoriteAssetKey key && _actions.Migration is { } migration
            ? MutateAndRefreshAsync(ct => migration.Remove(key, ct), token) : Task.CompletedTask;

    private async Task ParkPendingAsync(CancellationToken token)
    {
        if (_pending.SelectedItem is not FavoriteAssetKey key || _actions.Migration is not { } migration) return;
        long revision = _boundaryRevision;
        LegacyTrashPreview preview = await migration.Prepare(key, token);
        if (revision != _boundaryRevision) return;
        if (preview.Selection.IsShared)
        {
            SetMessage(_error, Texts.T("mediaTrash.shared"));
            return;
        }
        var body = Line(text: Texts.T("existingMediaTrash.previewWithSize", preview.Snapshot.OriginalPath,
            SizeText.Format(preview.Snapshot.Evidence.Length), preview.Snapshot.Root,
            string.Join("\n", preview.Selection.References), preview.Snapshot.Evidence.Sha256));
        if (await ConfirmAsync("MediaTrashMigration", "existingMediaTrash.action", "existingMediaTrash.action", body, danger: false)
            && revision == _boundaryRevision)
            await MutateAndRefreshAsync(ct => migration.Park(preview, key, ct), token);
    }
}
