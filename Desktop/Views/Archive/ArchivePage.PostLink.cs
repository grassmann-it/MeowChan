using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Serilog;

namespace MeowChan;

public partial class ArchivePage
{
    internal Func<Control, ResourceId, bool>? OpenPostLinkReader { get; set; }

    private bool CanOpenPostLink => !_ended && !_largeReader && !_busy && CanRead
        && !IsReaderDialogOpen && _openReader != null && OpenPostLinkReader != null;

    private void OnArchivePostLinkClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control origin && CanOpenPostLink && TopLevel.GetTopLevel(this) is Window owner)
            OpenActions.Start(() => OpenArchivePostLinkAsync(owner,
                ReferenceEquals(origin, ArchivePostLinkOpen) ? ArchivePageActionOrigin(ArchivePostLinkOpen) : origin), "archive.post-link");
    }

    private async Task OpenArchivePostLinkAsync(Window owner, Control origin)
    {
        if (!CanOpenPostLink || _openReader is not { } openReader) return;
        int contentRequest = _contentRequest;
        using CancellationTokenSource operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CancellationToken token = operation.Token;
        Window dialog = DialogWindow.Create(Texts.T("archive.postLink.open"), DialogSize.S, modal: true, heightToContent: true);
        TextBox input = new() { Name = "ArchivePostLinkInput", MaxLength = 4096 };
        TextBlock hint = new() { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-help" } };
        TextBlock error = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
        Button open = new() { Name = "ArchivePostLinkConfirm", Classes = { "primary" } };
        Button cancel = new() { Classes = { "subtle" } };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        // A visible label above the one field (the placeholder alone vanishes while typing); the hint stands below the input.
        StackPanel field = DialogSections.Field(Texts.T("archive.postLink.field"), input);
        TextBlock fieldLabel = (TextBlock)field.Children[0];
        field.Children.Add(hint);
        string? errorKey = null;
        bool reading = false;

        void Localize()
        {
            dialog.Title = Texts.T("archive.postLink.open");
            input.PlaceholderText = Texts.T("archive.postLink.field");
            AutomationProperties.SetName(input, input.PlaceholderText);
            fieldLabel.Text = input.PlaceholderText;
            hint.Text = Texts.T("archive.postLink.hint");
            open.Content = Texts.T("archive.postLink.confirm");
            cancel.Content = Texts.T("action.cancel");
            error.IsVisible = errorKey != null;
            error.Text = errorKey == null ? null : Texts.T(errorKey);
        }
        void Error(string key)
        {
            errorKey = key;
            Localize();
        }
        async Task SubmitAsync()
        {
            if (reading || token.IsCancellationRequested) return;
            if (!ArchivedPostLink.TryParse(input.Text, out ArchivePostId? target))
            {
                Error("archive.postLink.invalid");
                input.Focus();
                return;
            }

            reading = true;
            open.IsEnabled = false;
            input.IsReadOnly = true;
            errorKey = null;
            Localize();
            try
            {
                ArchivedThreadView? view;
                await using (ArchiveReader reader = await openReader(token))
                    view = await reader.ReadThreadAsync(target.Thread, token);
                if (token.IsCancellationRequested) return;
                if (view == null) Error("archive.quoteMissingThread");
                else if (view.FindPostIndex(target.PostId) < 0) Error("archive.quoteMissingPost");
                else dialog.Close((view, target.PostId));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception)
            {
                Log.Warning(exception, "Could not read the archive for a local post link");
                if (!token.IsCancellationRequested) Error("archive.postLink.failed");
            }
            finally
            {
                if (!token.IsCancellationRequested)
                {
                    reading = false;
                    input.IsReadOnly = false;
                    open.IsEnabled = true;
                    if (dialog.IsVisible) input.Focus();
                }
            }
        }

        open.Click += (_, _) => OpenActions.Start(SubmitAsync, "archive.post-link.lookup");
        cancel.Click += (_, _) => dialog.Close();
        input.KeyDown += (_, args) =>
        {
            if (args.Key != Key.Enter) return;
            args.Handled = true;
            OpenActions.Start(SubmitAsync, "archive.post-link.lookup");
        };
        dialog.Opened += (_, _) => input.Focus();
        // A running lookup keeps the dialog open; the title bar and Cancel still end it (the lookup is cancelled with the dialog).
        DialogEscape.Attach(dialog, isBusy: () => reading);
        DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(field), DialogFooter.Build(open, new[] { cancel }),
            DialogFrame.ErrorStrip(error)), modal: true);
        Localize();
        void OnLanguageChanged(object? sender, EventArgs e) => Localize();
        Texts.Changed += OnLanguageChanged;
        (ArchivedThreadView View, string PostId)? result;
        try { result = await DialogWindow.ShowActiveDialogAsync<(ArchivedThreadView View, string PostId)?>(dialog, owner); }
        finally
        {
            Texts.Changed -= OnLanguageChanged;
            operation.Cancel();
        }
        if (!CanOpenPostLink || contentRequest != _contentRequest || !IsEffectivelyVisible) return;
        if (result is not { } found)
        {
            if (origin.IsEffectivelyVisible) origin.Focus();
            return;
        }
        if (OpenPostLinkReader?.Invoke(origin, found.View.Summary.Id) != true)
        {
            Message(Texts.T("archive.postLink.readerUnavailable"), true);
            return;
        }
        await ShowExactArchivedPostAsync(found.View, found.PostId, _lifetime.Token);
    }
}
