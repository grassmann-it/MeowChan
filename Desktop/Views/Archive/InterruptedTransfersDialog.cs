using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>
/// Shown during startup when native imports or merges stopped before their commit (crash, power loss,
/// full disk). Nothing of them was published. Discarding opens a separate confirmation section naming
/// count and size with focus on Cancel; Keep, Escape or closing leaves everything as it is, and
/// startup then stops with the recovery error.
/// </summary>
internal sealed class InterruptedTransfersDialog : Window
{
    private readonly IReadOnlyList<InterruptedNativeMediaOperation> _operations;
    private readonly TextBlock _explanation = new() { Name = "InterruptedTransfersExplanation", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Border _confirmPanel = new() { Name = "InterruptedTransfersConfirmPanel", Classes = { "workspace-section" }, IsVisible = false };
    private readonly TextBlock _confirmText = new() { Name = "InterruptedTransfersConfirmText", TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly Button _cancelConfirm = new() { Name = "InterruptedTransfersCancelConfirm" };
    private readonly Button _confirmDiscard = new() { Name = "InterruptedTransfersConfirmDiscard", Classes = { "danger" } };
    private readonly StackPanel _rows = new() { Name = "InterruptedTransfersRows", Spacing = 8 };
    private readonly Button _discard = new() { Name = "InterruptedTransfersDiscard" };
    private readonly Button _keep = new() { Name = "InterruptedTransfersKeep" };
    private readonly TaskCompletionSource<bool> _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _confirming;
    private bool _closed;

    internal InterruptedTransfersDialog(IReadOnlyList<InterruptedNativeMediaOperation> operations)
    {
        _operations = operations ?? throw new ArgumentNullException(nameof(operations));
        Name = "InterruptedTransfersDialog";
        // Modals plan MD2: a modal form-step dialog; the title stands in the title bar only.
        DialogWindow.Configure(this, DialogSize.M, modal: true);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        _explanation.Classes.Add("workspace-meta");
        AutomationProperties.SetLiveSetting(_confirmText, AutomationLiveSetting.Polite);
        _discard.Click += (_, _) => OnDiscard();
        _cancelConfirm.Click += (_, _) => OnCancelConfirm();
        _confirmDiscard.Click += (_, _) => OnConfirmDiscard();
        _keep.Click += (_, _) => Close();
        // Separate confirmation section in the body, away from the footer's Discard button: a double-click
        // or double-Enter at Discard never confirms, and focus lands on Cancel first.
        WrapPanel confirmActions = new() { Classes = { "workspace-toolbar" } };
        confirmActions.Children.Add(_cancelConfirm);
        confirmActions.Children.Add(_confirmDiscard);
        StackPanel confirmContent = new() { Spacing = 8 };
        confirmContent.Children.Add(_confirmText);
        confirmContent.Children.Add(confirmActions);
        _confirmPanel.Child = confirmContent;
        // Header: what is at stake; body: separate confirmation section (when armed) and interrupted operations;
        // footer: Discard, then Keep (the safe way out) right-most.
        StackPanel header = new() { Spacing = 12 };
        header.Children.Add(_explanation);
        StackPanel body = new() { Spacing = 12, Margin = new Thickness(16, 0, 16, 16) };
        body.Children.Add(_confirmPanel);
        body.Children.Add(_rows);
        DialogWindow.Frame(this, DialogFrame.Build(header, body, DialogFooter.Build(_keep, new Control[] { _discard })), modal: true);
        Opened += (_, _) => _keep.Focus();
        Closed += (_, _) => { _closed = true; Texts.Changed -= OnLanguageChanged; _decision.TrySetResult(false); };
        // Escape first withdraws the separate confirmation, then closes like Keep.
        DialogEscape.Attach(this, () =>
        {
            if (!_confirming) return false;
            OnCancelConfirm();
            return true;
        });
        Texts.Changed += OnLanguageChanged;
        Render();
    }

    /// <summary>True only after confirming via the separate confirmation button; false for Keep, Escape or closing.</summary>
    internal Task<bool> Decision => _decision.Task;

    private void OnLanguageChanged(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
    {
        if (!_closed) Render();
    });

    private void OnDiscard()
    {
        if (_confirming) return;
        _confirming = true;
        Render();
        if (_confirmPanel.FindAncestorOfType<ScrollViewer>() is { } scroll)
            scroll.Offset = new Vector(scroll.Offset.X, 0);
        _confirmPanel.BringIntoView();
        _cancelConfirm.Focus();
    }

    private void OnCancelConfirm()
    {
        if (!_confirming) return;
        _confirming = false;
        Render();
        _keep.Focus();
    }

    private void OnConfirmDiscard()
    {
        if (!_confirming) return;
        _decision.TrySetResult(true);
        Close();
    }

    private void Render()
    {
        Title = Texts.T("transfer.interrupted.title");
        _explanation.Text = Texts.T("transfer.interrupted.explanation");
        string confirmation = Texts.T("transfer.interrupted.confirmWithSize",
            _operations.Count, SizeText.Format(_operations.Sum(operation => operation.CandidateBytes)));
        _discard.IsEnabled = !_confirming;
        _confirmPanel.IsVisible = _confirming;
        _confirmText.Text = _confirming ? confirmation : string.Empty;
        _cancelConfirm.IsEnabled = _confirming;
        _confirmDiscard.IsEnabled = _confirming;
        _discard.Content = Texts.T("transfer.interrupted.discard");
        _keep.Content = Texts.T("transfer.interrupted.keep");
        _cancelConfirm.Content = Texts.T("action.cancel");
        _confirmDiscard.Content = confirmation;
        // Accessible names follow the visible button words; the polite confirmation text keeps its own text.
        AutomationProperties.SetName(_discard, (string)_discard.Content);
        AutomationProperties.SetName(_keep, (string)_keep.Content);
        AutomationProperties.SetName(_cancelConfirm, (string)_cancelConfirm.Content);
        AutomationProperties.SetName(_confirmDiscard, (string)_confirmDiscard.Content);
        AutomationProperties.SetName(_rows, Texts.T("transfer.interrupted.list"));
        _rows.Children.Clear();
        foreach (InterruptedNativeMediaOperation operation in _operations)
        {
            string resource = operation.Resource.Source + "/" + operation.Resource.Board + "/" + operation.Resource.Thread;
            string at = TimestampText.Detail(operation.ImportedAtUtc);
            TextBlock row = new()
            {
                TextWrapping = Avalonia.Media.TextWrapping.Wrap,
                Text = Texts.T(operation.Merge ? "transfer.interrupted.row.mergeWithSize" : "transfer.interrupted.row.importWithSize",
                     resource, at, SizeText.Format(operation.CandidateBytes))
            };
            // Each entry is named by its own line (what, where, when, how much), never by the list.
            AutomationProperties.SetName(row, row.Text);
            _rows.Children.Add(row);
        }
    }
}
