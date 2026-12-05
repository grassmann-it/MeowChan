using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan;

public partial class MainWindow
{
    private bool _existingMediaTrashOpen;

    internal async Task TrashExistingMediaAsync(MediaLibraryEntry occurrence, Func<bool> isCurrent, CancellationToken token = default)
    {
        bool Current() => !_isClosing && !token.IsCancellationRequested && isCurrent();
        if (_existingMediaTrashOpen || !Current() || !LegacyTrashSelection.CanOffer(occurrence)) return;
        _existingMediaTrashOpen = true;
        string title = Texts.T("existingMediaTrash.action");
        try
        {
            var preview = await _session.PrepareLegacyTrashAsync(occurrence, token);
            if (!Current()) return;
            string details = Texts.T("existingMediaTrash.previewWithSize", preview.Snapshot.OriginalPath, SizeText.Format(preview.Snapshot.Evidence.Length),
                preview.Snapshot.Root, string.Join("\n", preview.Selection.References), preview.Snapshot.Evidence.Sha256);
            if (preview.Selection.IsShared)
            {
                var notice = DialogPrompt.BuildNotice(title, Texts.T("existingMediaTrash.shared") + "\n\n" + details,
                    Texts.T("action.close"), "ExistingMediaTrashShared", selectable: true);
                await notice.ShowDialog(this);
                return;
            }
            var prompt = DialogPrompt.Build(title, details, title, Texts.T("action.cancel"), danger: true, automationId: "ExistingMediaTrashConfirm");
            using CancellationTokenRegistration close = token.Register(() => Dispatcher.UIThread.Post(() =>
            {
                if (prompt.Window.IsVisible) prompt.Window.Close(false);
            }));
            if (!await prompt.Window.ShowDialog<bool>(this) || !Current()) return;
            await _session.ParkLegacyTrashAsync(preview, token);
            if (_mediaPage != null) await _mediaPage.RebuildAsync();
            if (!_isClosing) ShowNotification(title, Texts.T("existingMediaTrash.parked"), NotificationType.Success);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or InvalidOperationException or NotSupportedException or Microsoft.Data.Sqlite.SqliteException)
        {
            if (Current()) ShowNotification(title, Texts.T("existingMediaTrash.failed", error.Message), NotificationType.Warning);
        }
        finally { _existingMediaTrashOpen = false; }
    }
}
