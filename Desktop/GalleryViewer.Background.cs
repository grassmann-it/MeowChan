using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Gallery;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

internal sealed partial class GalleryViewer
{
    private const string BackgroundCommandId = "gallery.background";
    private const string FlipCommandId = "gallery.flip-horizontal";

    private readonly CascadingMenu _backgroundPicker = new();
    private readonly Border _themeBackdrop = new()
    {
        IsHitTestVisible = false,
        IsVisible = false,
        [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Elevation.E0")
    };
    private readonly ToggleButton _flipHorizontal = new();
    private string _galleryBackground = Config.GalleryBackgroundTheme;
    private bool _viewportBackgroundProvided;

    internal event Action<string>? BackgroundChanged;

    internal void SetViewportBackgroundResource(string key)
    {
        _viewportBackgroundProvided = true;
        _viewport[!BackgroundProperty] = new DynamicResourceExtension(key);
        UpdatePictureBackground();
    }

    internal void ConfigureBackground(string? mode)
    {
        _galleryBackground = Config.NormalizeGalleryBackground(mode);
        RefreshBackgroundChoices();
        UpdatePictureBackground();
    }

    private void InitializeAppearanceMenu()
    {
        AddOverflowItem(_flipHorizontal, FlipCommandId, check: true, keepOpen: true,
            label: () => CommandCatalog.Label(FlipCommandId));
        _flipHorizontal.Click += (_, _) => FlipView();

        _overflowPanel.Children.Add(_backgroundPicker);
        AutomationProperties.SetAutomationId(_backgroundPicker, BackgroundCommandId);
        _backgroundPicker.ChoiceSelected += ChangeBackground;
        _backgroundPicker.SubmenuStateChanged += open => { if (!open) RememberPlaybackMenuClose(); };
        ActualThemeVariantChanged += (_, _) => UpdatePictureBackground();
        Theming.ThemeRuntime.FollowApplied(this, UpdatePictureBackground);
        RefreshAppearanceMenuText();
    }

    private void RefreshAppearanceMenuText()
    {
        _backgroundPicker.Present(CommandCatalog.Label(BackgroundCommandId), CommandCatalog.Get(BackgroundCommandId).Icon);
        SetHelp(_backgroundPicker, BackgroundCommandId, "gallery.background.help");
        SetHelp(_flipHorizontal, FlipCommandId, "gallery.flipHorizontal.help");
        RefreshBackgroundChoices();
    }

    private void RefreshBackgroundChoices() => _backgroundPicker.SetChoices(Config.GalleryBackgroundModes
        .Select(value => Texts.T("gallery.background." + value.ToLowerInvariant())).ToArray(), BackgroundIndex());

    private static void SetHelp(Control control, string commandId, string helpKey)
    {
        string tip = CommandBindings.Tooltip(commandId) + "\n" + Texts.T(helpKey);
        ToolTip.SetTip(control, tip);
        AutomationProperties.SetHelpText(control, tip);
    }

    private int BackgroundIndex() => Config.GalleryBackgroundModes
        .TakeWhile(mode => mode != _galleryBackground).Count();

    private bool CanChooseBackground => !_viewportBackgroundProvided && !_mediaFailed
        && _entry?.Kind is SavedMediaKind.Image or SavedMediaKind.Unknown;

    private void ChangeBackground(int index)
    {
        string mode = Config.GalleryBackgroundModes[index];
        if (!CanChooseBackground || mode == _galleryBackground) return;
        ConfigureBackground(mode);
        BackgroundChanged?.Invoke(mode);
    }

    private void CycleBackground() => ChangeBackground((BackgroundIndex() + 1) % Config.GalleryBackgroundModes.Count);

    private void UpdatePictureBackground()
    {
        _backgroundPicker.IsEnabled = CanChooseBackground;
        if (_viewportBackgroundProvided)
        {
            _themeBackdrop.IsVisible = false;
            return;
        }
        string visible = CanChooseBackground ? _galleryBackground : Config.GalleryBackgroundBlack;
        _themeBackdrop.IsVisible = visible == Config.GalleryBackgroundTheme;
        string? resourceKey = visible switch
        {
            Config.GalleryBackgroundWhite => "Workspace.GalleryBackground.White",
            Config.GalleryBackgroundCheckerboard => "Workspace.GalleryBackground.Checkerboard",
            _ => null
        };
        _viewport.Background = resourceKey is not null
            && ((this.TryFindResource(resourceKey, ActualThemeVariant, out object? resource)
                || Application.Current?.TryGetResource(resourceKey, ActualThemeVariant, out resource) == true))
            && resource is IBrush backdrop
            ? backdrop
            : LetterboxBrush;
    }
}
