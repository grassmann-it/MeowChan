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
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Storage;

namespace MeowChan.Desktop;

internal sealed partial class ArchiveCleanupDialog
{
    private readonly StackPanel _reviewControls = new() { Spacing = 8 };
    private readonly WrapPanel _fileControls = new() { ItemSpacing = 8, LineSpacing = 4 };
    private readonly ListBox _reviewFiles = new() { MinHeight = 100 };
    private readonly TextBlock _moveSummary = new() { TextWrapping = TextWrapping.Wrap, Classes = { "section-title" } };
    private readonly Button _move = new() { Classes = { "primary" } };
    private readonly Button _showInTrash = new(), _selectFiles = new(), _clearFiles = new();
    private readonly CheckBox _includeProtected = new();
    private readonly HashSet<ArchiveCleanupTrashFile> _chosenFiles = new();
    private ArchiveCleanupTrashFile[] _fileReview = [];
    private readonly DesktopSessionHost? _trashHost;
    private readonly Func<Task>? _releaseReaders;
    private ArchiveCleanupTrashInventory? _trashInventory;
    private bool ReviewingFiles => _inspectingSelection && _trashHost != null;

    private void BeginFileReview()
    {
        _fileReview = _selection.SelectedRows.SelectMany(row => _trashInventory!.Files[row.Id]).ToArray();
        _includeProtected.IsChecked = false;
        SelectReviewFiles(select: true);
        AutomationProperties.SetName(_reviewFiles, _selectedHeading.Text);
        AutomationProperties.SetLiveSetting(_moveSummary, AutomationLiveSetting.Polite);
    }

    private bool CanChooseFile(ArchiveCleanupTrashFile file) => file.Protections.Count == 0 || _includeProtected.IsChecked == true;

    private void SelectReviewFiles(bool select)
    {
        _chosenFiles.Clear();
        if (select) _chosenFiles.UnionWith(_fileReview.Where(CanChooseFile));
        RenderReviewFiles();
    }

    private void ToggleProtectedFiles()
    {
        if (_includeProtected.IsChecked == true) _chosenFiles.UnionWith(_fileReview.Where(file => file.Protections.Count != 0));
        else _chosenFiles.RemoveWhere(file => file.Protections.Count != 0);
        RenderReviewFiles();
    }

    private void RenderReviewFiles()
    {
        _reviewFiles.ItemsSource = null;
        _reviewFiles.ItemTemplate = new FuncDataTemplate<ArchiveCleanupTrashFile>((file, _) =>
        {
            if (file == null) return new TextBlock();
            var name = new TextBlock { Text = Path.GetFileName(file.Path), TextWrapping = TextWrapping.Wrap };
            var detail = new TextBlock
            {
                Text = ArchiveCleanupText.Identity(file.Occurrence.Thread) + " · " + SizeText.Format(file.Length)
                    + (file.Protections.Count == 0 ? "" : " · " + string.Join(" · ", file.Protections.Select(ArchiveCleanupText.Reason))),
                TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" }
            };
            var check = new CheckBox
            {
                Name = "ArchiveCleanupChooseFile", IsEnabled = CanChooseFile(file), IsChecked = _chosenFiles.Contains(file),
                Content = new StackPanel { Children = { name, detail } }, HorizontalAlignment = HorizontalAlignment.Stretch
            };
            AutomationProperties.SetName(check, name.Text + " · " + detail.Text);
            check.IsCheckedChanged += (_, _) =>
            {
                if (check.IsChecked == true && CanChooseFile(file)) _chosenFiles.Add(file);
                else _chosenFiles.Remove(file);
                UpdateMoveActions();
            };
            return check;
        });
        _reviewFiles.ItemsSource = _fileReview;
        UpdateMoveActions();
    }

    private void UpdateMoveActions()
    {
        bool ready = ReviewingFiles && !_busy && _selection.CanChoose;
        _move.IsVisible = ReviewingFiles && !_busy;
        _move.IsEnabled = ready && _chosenFiles.Count > 0;
        _includeProtected.IsVisible = _fileReview.Any(file => file.Protections.Count != 0);
        _includeProtected.IsEnabled = ready;
        _selectFiles.IsEnabled = ready && _fileReview.Any(file => CanChooseFile(file) && !_chosenFiles.Contains(file));
        _clearFiles.IsEnabled = ready && _chosenFiles.Count > 0;
        _moveSummary.IsVisible = ReviewingFiles;
        if (ReviewingFiles)
            _moveSummary.Text = Texts.T("archive.cleanup.trash.selection", _chosenFiles.Count,
                SizeText.Format(_chosenFiles.Sum(file => file.Length)));
    }

    private async Task MoveToTrashAsync()
    {
        if (!_move.IsEnabled || _trashHost == null || _trashInventory == null) return;
        var inventory = _trashInventory;
        var files = _fileReview.Where(_chosenFiles.Contains).ToArray();
        var operation = BeginOperation();
        CancellationToken token = operation.Token;
        bool attemptedMove = false;
        try
        {
            _status.Text = Texts.T("archive.cleanup.status.checking");
            var warnings = await _trashHost.ReadArchiveCleanupTrashWarningsAsync(files, token);
            token.ThrowIfCancellationRequested();
            _status.Text = "";
            if (warnings.Count != 0)
            {
                var prompt = DialogPrompt.Build(Title!, Texts.T("mediaTrash.moveReview", files.Length, SizeText.Format(files.Sum(file => file.Length))),
                    Texts.T("media.managed.park"), Texts.T("action.cancel"), danger: true,
                    automationId: "ArchiveCleanupTrashConfirm", detail: string.Join(Environment.NewLine, warnings.Select(warning => warning.LocalizedMessage)),
                    order: DialogButtonOrder.PrimaryRight);
                using var close = token.Register(() => Dispatcher.UIThread.Post(() =>
                {
                    if (prompt.Window.IsVisible) prompt.Window.Close();
                }));
                if (!await prompt.Window.ShowDialog<bool>(this)) return;
            }

            token.ThrowIfCancellationRequested();
            if (_releaseReaders != null) await _releaseReaders();
            token.ThrowIfCancellationRequested();
            attemptedMove = true;
            _status.Text = Texts.T("archive.cleanup.trash.progress", 1, files.Length);
            var progress = new Progress<int>(index =>
            {
                if (ReferenceEquals(_operation, operation) && !token.IsCancellationRequested)
                    _status.Text = Texts.T("archive.cleanup.trash.progress", index + 1, files.Length);
            });
            var result = await _trashHost.MoveArchiveCleanupToTrashAsync(inventory, files, _openThreads(), warnings, _includeProtected.IsChecked == true, progress, token);
            if (MoveResult is { } previous)
                MoveResult = result with { Moved = previous.Moved.Concat(result.Moved).ToArray(),
                    AffectedThreads = previous.AffectedThreads.Concat(result.AffectedThreads).Distinct().ToArray() };
            else MoveResult = result;
            _status.Text = Texts.T(result.Canceled ? "archive.cleanup.trash.canceled" : "archive.cleanup.trash.result",
                result.Moved.Count, files.Length);
            if (result.Errors.Count != 0) ReportMoveError(result.Errors[0], files.Length - result.Moved.Count);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            _status.Text = Texts.T("archive.cleanup.trash.canceled", 0, files.Length);
        }
        catch (Exception error) when (DesktopSessionHost.IsMediaTrashError(error))
        {
            _status.Text = "";
            ReportMoveError(error, files.Length);
        }
        finally
        {
            if (attemptedMove)
            {
                _inspectingSelection = false;
                _selection.Invalidate();
                RenderRows();
            }
            EndOperation(operation);
            if (!_closed && attemptedMove) FocusAfterLayout(_showInTrash.IsVisible ? _showInTrash : _refresh, _statusHost);
        }
    }

    private void ReportMoveError(Exception error, int remaining)
    {
        string reason = error switch
        {
            LegacyTrashRefusal refusal => refusal.LocalizedMessage,
            MediaTrashCapacityException => Texts.T("mediaTrash.capacity"),
            _ when DesktopSessionHost.IsMediaTrashFileBusy(error) => Texts.T("mediaTrash.fileBusy"),
            _ => UserFacingError.Report(error, "Moving archive files to trash")
        };
        SetError(Texts.T("archive.cleanup.trash.failed", remaining), reason);
    }
}
