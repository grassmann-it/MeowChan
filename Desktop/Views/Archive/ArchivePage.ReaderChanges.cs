using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Media;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class ArchivePage
{
    private bool CanReviewReaderChanges => ThreadMenuReady && MayRefreshReaderNow
        && _thread != null && _readerChangesBaseline?.Summary.Id == _thread.Summary.Id;
    private bool _readerChangesOpen;
    private Window? _readerChangesDialog;

    private async Task ReviewReaderChangesAsync()
    {
        if (!CanReviewReaderChanges || _readerChangesOpen || _thread is not { } current
            || _readerChangesBaseline is not { } baseline || TopLevel.GetTopLevel(ArchiveReaderPane) is not Window owner)
            return;

        _readerChangesOpen = true;
        try
        {
            int request = _contentRequest;
            var changes = await Task.Run(() => ReaderThreadChanges.Compare(baseline, current, _lifetime.Token), _lifetime.Token);
            if (_ended || request != _contentRequest || !ReferenceEquals(current, _thread) || !CanReviewReaderChanges)
                return;

            string title = Texts.T("reader.changes.dialog");
            Window dialog = DialogWindow.Create(title, DialogSize.M, modal: true);
            dialog.Name = "ReaderChangesDialog";
            ListBox list = new()
            {
                Name = "ReaderChangesList",
                ItemsSource = changes.OrderByDescending(row => row.New).ToArray(),
                SelectedIndex = changes.Count == 0 ? -1 : 0,
                IsVisible = changes.Count > 0,
                MinHeight = 180,
                ItemTemplate = new FuncDataTemplate<ReaderPostChange>((change, _) =>
                    new TextBlock { Text = change is null ? "" : ReaderChangeLabel(change), TextWrapping = TextWrapping.Wrap })
            };
            AutomationProperties.SetName(list, title);
            // No changes: the calm empty state stands where the list would be (rule 2.6).
            WorkspaceEmptyState status = WorkspaceEmptyState.Create("ReaderChangesEmpty", Texts.T("reader.changes.empty"));
            status.IsVisible = changes.Count == 0;
            Grid body = new() { Children = { list, status } };
            Button close = new() { Content = Texts.T("action.close") };
            Button jump = new() { Classes = { "primary" }, Content = Texts.T("reader.changes.jump"), IsVisible = changes.Count > 0, IsEnabled = list.SelectedIndex >= 0 };
            list.SelectionChanged += (_, _) => jump.IsEnabled = list.SelectedItem is ReaderPostChange;
            void Open()
            {
                if (list.SelectedItem is ReaderPostChange row) dialog.Close(row.PostId);
            }
            ListRowActions.OnActivate(list, Open);
            jump.Click += (_, _) => Open();
            close.Click += (_, _) => dialog.Close();
            DialogEscape.Attach(dialog, close: () => dialog.Close());
            dialog.Opened += (_, _) => { if (!list.IsVisible) close.Focus(); else list.Focus(); };
            DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(body), DialogFooter.Build(jump, new Control[] { close }), fillBody: true), modal: true);
            _readerChangesDialog = dialog;
            RefreshMediaSidebarToggle();
            string? target = await dialog.ShowDialog<string?>(owner);
            _readerChangesDialog = null;
            RefreshMediaSidebarToggle();
            if (!_ended && request == _contentRequest && ReferenceEquals(current, _thread) && target != null)
            {
                bool Current() => !_ended && request == _contentRequest && ReferenceEquals(current, _thread);
                await RevealPostAsync(target, Current);
                if (Current() && Projection?.PositionOf(target) >= 0)
                    await FocusPostAsync(target, null, stillRequested: Current);
            }
        }
        catch (System.OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (System.Exception error) when (error is not System.OutOfMemoryException)
        {
            if (!_ended && ReferenceEquals(current, _thread)) Message(Texts.T("reader.updateFailed", error.Message), true);
        }
        finally
        {
            _readerChangesOpen = false;
            _readerChangesDialog = null;
            RefreshMediaSidebarToggle();
        }
    }

    private static string ReaderChangeLabel(ReaderPostChange change) => Texts.T(change.New ? "reader.changes.new" : change.Text switch
    {
        ReaderChangedText.Subject => "reader.changes.subject",
        ReaderChangedText.Body => "reader.changes.body",
        _ => "reader.changes.subjectAndBody"
    }, change.PostId);
}
