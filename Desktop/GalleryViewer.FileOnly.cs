using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;

namespace MeowChan.Desktop;

// A saved file the gallery has no viewer for (a PDF, an archive, a Flash file) is not a dead end: the plate that says so
// carries the two ways forward, the system's default program and the file's folder. Both go through the shell, which
// owns the launcher; the viewer only reports the request for the exact file shown.
internal sealed partial class GalleryViewer
{
    private Border _fileOnlyPlate = null!;
    private TextBlock _fileOnlyText = null!;
    private Button _openExternalButton = null!;
    private Button _fileOnlyFolderButton = null!;
    private Button _retryMediaButton = null!;
    private TextBlock _retryMediaLabel = null!;
    private bool _errorPlateShown;
    private string _errorPlateReason = string.Empty;

    internal event Action<GalleryEntry>? OpenExternalRequested;
    internal event Action<GalleryEntry>? CopyPathRequested;
    internal event Action? RetryMediaRequested;

    internal bool FileOnlyShown => _fileOnlyPlate.IsVisible;
    internal string FileOnlyTextValue => _fileOnlyText.Text ?? string.Empty;
    internal Button OpenExternalButton => _openExternalButton;
    internal Button FileOnlyFolderButton => _fileOnlyFolderButton;
    internal Button RetryMediaButton => _retryMediaButton;

    private void InitializeFileOnlyPlate()
    {
        _fileOnlyText = new TextBlock
        {
            Name = "GalleryFileOnlyText", TextWrapping = Avalonia.Media.TextWrapping.Wrap,
            [!TextBlock.ForegroundProperty] = new DynamicResourceExtension("Workspace.Text")
        };
        _openExternalButton = CommandBindings.CreateButton("media.open-external",
            () => { if (_entry != null) OpenExternalRequested?.Invoke(_entry); }, CanOpenExternal, iconWithLabel: true);
        _openExternalButton.Name = "GalleryOpenExternal";
        _fileOnlyFolderButton = CommandBindings.CreateButton("media.show-in-folder",
            () => { if (_entry != null) ShowInFolderRequested?.Invoke(_entry); }, () => _entry != null && ShowInFolderRequested != null, iconWithLabel: true);
        _fileOnlyFolderButton.Name = "GalleryFileOnlyFolder";
        _retryMediaLabel = new TextBlock { Text = Texts.T("media.filter.retry"), VerticalAlignment = VerticalAlignment.Center };
        StackPanel retryContent = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        retryContent.Children.Add(CommandBindings.NamedIcon("refresh-cw", 16));
        retryContent.Children.Add(_retryMediaLabel);
        _retryMediaButton = new Button { Name = "GalleryRetryMedia", Content = retryContent, IsVisible = false };
        _retryMediaButton.Click += (_, _) => RetryCurrentMedia();
        StackPanel buttons = new() { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center };
        buttons.Children.Add(_openExternalButton);
        buttons.Children.Add(_fileOnlyFolderButton);
        buttons.Children.Add(_retryMediaButton);
        StackPanel content = new() { Spacing = 8 };
        content.Children.Add(_fileOnlyText);
        content.Children.Add(buttons);
        _fileOnlyPlate = new Border
        {
            Name = "GalleryFileOnly", Classes = { "workspace-media-caption" }, Child = content, IsVisible = false,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 650
        };
        _viewport.Children.Add(_fileOnlyPlate);
    }

    private bool CanOpenExternal() => _entry != null && OpenExternalRequested != null
        && MediaFileActions.CanOpenWithDefaultProgram(_entry.Asset.Path);

    private void ShowFileOnlyPlate(GalleryEntry entry)
    {
        _errorPlateShown = false;
        _status.Text = string.Empty;
        _status.IsVisible = false;
        _retryMediaButton.IsVisible = false;
        RefreshFileOnlyText(entry);
        _fileOnlyPlate.IsVisible = true;
    }

    private void HideFileOnlyPlate()
    {
        if (_fileOnlyPlate != null) _fileOnlyPlate.IsVisible = false;
        _errorPlateShown = false;
    }

    private void ShowErrorPlate(GalleryEntry entry, string reason)
    {
        _errorPlateShown = true;
        _errorPlateReason = reason;
        _status.Text = string.Empty;
        _status.IsVisible = false;
        _fileOnlyText.Text = reason;
        _retryMediaButton.IsVisible = true;
        RefreshErrorButtons();
        _fileOnlyPlate.IsVisible = true;
    }

    private void RefreshErrorPlateText()
    {
        _fileOnlyText.Text = _errorPlateReason;
        RefreshErrorButtons();
    }

    private void RefreshErrorButtons()
    {
        CommandBindings.Refresh(_openExternalButton);
        CommandBindings.Refresh(_fileOnlyFolderButton);
        _retryMediaLabel.Text = Texts.T("media.filter.retry");
        _retryMediaButton.IsEnabled = _entry != null && !_navigationPending;
    }

    private void RetryCurrentMedia()
    {
        if (_entry is not { } entry || _navigationPending) return;
        if (RetryMediaRequested is { } retry) { retry(); return; }
        if (!_sessionCancellation.IsCancellationRequested) _ = ShowMediaAsync(entry, _sessionCancellation);
    }

    private void RefreshFileOnlyText()
    {
        if (_entry == null || !_fileOnlyPlate.IsVisible) return;
        if (_errorPlateShown) RefreshErrorPlateText();
        else RefreshFileOnlyText(_entry);
    }

    private void RefreshFileOnlyText(GalleryEntry entry)
    {
        string text = MediaFileActions.FileOnlyText(entry);
        // A type that could run as a program is only ever shown in its folder, and the plate says so in words.
        if (!MediaFileActions.CanOpenWithDefaultProgram(entry.Asset.Path)) text += Environment.NewLine + Texts.T("gallery.fileOnly.blocked");
        _fileOnlyText.Text = text;
        CommandBindings.Refresh(_openExternalButton);
        CommandBindings.Refresh(_fileOnlyFolderButton);
    }

    internal static string SafeMediaFailureReason(Exception error) =>
        IsKnownLocalizedDecoderFailure(error.Message) ? error.Message : UserFacingError.Describe(error);

    private static string SafeMediaUnavailableReason(string diagnosis) =>
        string.IsNullOrWhiteSpace(diagnosis) ? Texts.T("gallery.mediaUnavailable")
        : IsKnownLocalizedDecoderFailure(diagnosis) || IsUserFacingCause(diagnosis) ? diagnosis
        : Texts.T("gallery.mediaUnavailable");

    private static bool IsUserFacingCause(string message) =>
        string.Equals(message, Texts.T("error.cause.access"), StringComparison.Ordinal)
        || string.Equals(message, Texts.T("error.cause.io"), StringComparison.Ordinal)
        || string.Equals(message, Texts.T("error.cause.other"), StringComparison.Ordinal);

    private static bool IsKnownLocalizedDecoderFailure(string? message) =>
        message != null && (
            string.Equals(message, Texts.T("archive.tooLarge"), StringComparison.Ordinal)
            || string.Equals(message, Texts.T("gallery.image.error.fileLimit"), StringComparison.Ordinal)
            || string.Equals(message, Texts.T("gallery.image.error.pixelLimit"), StringComparison.Ordinal)
            || string.Equals(message, Texts.T("gallery.image.error.unsupported"), StringComparison.Ordinal));
}
