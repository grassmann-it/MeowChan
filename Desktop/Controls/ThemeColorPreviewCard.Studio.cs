using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// TS-40: the samples of the studio beside the colour card: a button with focus ring, a table with a selected row, a dialog, a reader post
/// and an overlay. Drawn from the palette and the <see cref="ThemeStudioDimensions"/> of the draft (not from what the window shows), with
/// the same role radii as the real controls, capped at half the element height.
/// The card never touches window frames: it is content only. It takes no input.
/// </summary>
internal sealed partial class ThemeColorPreviewCard
{
    private static ShapeTokens BuiltInShape => DesignTokenCatalog.BuiltIn(ThemeTokenTheme.Dark).Shape;
    internal static double RadiusSmall => BuiltInShape.MicroDip;
    internal static double RadiusControl => BuiltInShape.ControlDip;
    internal static double RadiusCard => BuiltInShape.CardDip;
    internal static double RadiusPopup => BuiltInShape.OverlayDip;
    internal const double RowCompact = 28, RowNormal = 32, RowComfortable = 40;
    internal static double BaseFontSize => DesignTokenCatalog.BuiltIn(ThemeTokenTheme.Dark).Typography.Body.SizeDip;

    private readonly Border _focusButton = new() { Name = "ThemeColorPreviewFocus", Padding = new Thickness(12, 4), BorderThickness = new Thickness(2) };
    private readonly TextBlock _focusText = new();
    private readonly Border _table = new() { Name = "ThemeColorPreviewTable", BorderThickness = new Thickness(1) };
    private readonly Border[] _rows = [new() { Name = "ThemeColorPreviewTableHeader" }, new() { Name = "ThemeColorPreviewTableRowSelected" }, new() { Name = "ThemeColorPreviewTableRow" }];
    private readonly Border _selectionBar = new() { Name = "ThemeColorPreviewSelectionBar", Width = DesignTokenBounds.SelectionBarWidthDip, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly TextBlock[] _rowTexts = [new(), new(), new()];
    private readonly Border _dialog = new() { Name = "ThemeColorPreviewDialog", BorderThickness = new Thickness(1), Padding = new Thickness(12) };
    private readonly TextBlock _dialogTitle = new(), _dialogBody = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _dialogPrimary = new() { Padding = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4) };
    private readonly Border _dialogSecondary = new() { Padding = new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4), BorderThickness = new Thickness(1) };
    private readonly TextBlock _dialogPrimaryText = new(), _dialogSecondaryText = new();
    private readonly Border _post = new() { Name = "ThemeColorPreviewReaderPost", BorderThickness = new Thickness(1), Padding = new Thickness(WorkspaceMetrics.Space12) };
    private readonly TextBlock _postAuthor = new(), _postText = new() { TextWrapping = TextWrapping.Wrap }, _postQuote = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Border _overlayScrim = new() { Name = "ThemeColorPreviewOverlay", Padding = new Thickness(WorkspaceMetrics.Space12) };
    private readonly Border _toast = new() { Name = "ThemeColorPreviewToast", BorderThickness = new Thickness(1), Padding = new Thickness(WorkspaceMetrics.Space12, WorkspaceMetrics.Space8) };
    private readonly TextBlock _toastText = new();
    private readonly TextBlock _samplesTitle = new() { Name = "ThemeColorPreviewSamplesTitle" };
    private ThemeStudioDimensions _dimensions = ThemeStudioDimensions.Default;

    internal Border FocusButton => _focusButton;
    internal TextBlock FocusText => _focusText;
    internal Border Table => _table;
    internal IReadOnlyList<Border> TableRows => _rows;
    internal Border Dialog => _dialog;
    internal Border ReaderPost => _post;
    internal Border Overlay => _overlayScrim;
    internal Border Toast => _toast;
    internal ThemeStudioDimensions Dimensions => _dimensions;

    private void BuildStudioSamples(StackPanel stack)
    {
        _focusButton.Child = _focusText;
        Grid table = new() { RowDefinitions = new RowDefinitions("Auto,Auto,Auto") };
        for (int row = 0; row < _rows.Length; row++)
        {
            _rows[row].Child = _rowTexts[row];
            _rowTexts[row].Margin = new Thickness(8, 0); _rowTexts[row].VerticalAlignment = VerticalAlignment.Center;
            Grid.SetRow(_rows[row], row); table.Children.Add(_rows[row]);
        }
        Grid.SetRow(_selectionBar, 1); table.Children.Add(_selectionBar);
        _table.Child = table; _table.ClipToBounds = true;
        _dialogPrimary.Child = _dialogPrimaryText; _dialogSecondary.Child = _dialogSecondaryText;
        _dialog.Child = new StackPanel
        {
            Spacing = WorkspaceMetrics.Space8,
            Children =
            {
                _dialogTitle, _dialogBody,
                new WrapPanel { ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _dialogSecondary, _dialogPrimary } }
            }
        };
        _post.Child = new StackPanel { Spacing = 4, Children = { _postAuthor, _postQuote, _postText } };
        _toast.Child = _toastText; _toast.HorizontalAlignment = HorizontalAlignment.Center;
        _overlayScrim.Child = _toast;
        stack.Children.Add(_samplesTitle);
        stack.Children.Add(_focusButton);
        stack.Children.Add(_dialog);
        stack.Children.Add(_table);
        stack.Children.Add(_post);
        stack.Children.Add(_overlayScrim);
        _focusButton.HorizontalAlignment = HorizontalAlignment.Left;
        ShowDimensions(_dimensions);
    }

    /// <summary>Shapes and sizes the samples with the draft's dimensions: radii, row height, text size, depth and the reader scheme.</summary>
    internal void ShowDimensions(ThemeStudioDimensions dimensions)
    {
        ArgumentNullException.ThrowIfNull(dimensions);
        _dimensions = dimensions.Normalized();
        double shape = (_dimensions.ShapePercent ?? ThemeStudioDimensions.ShapeDefault) / 100d;
        double row = Math.Max(ThemeStudioMetrics.MinimumHitTarget, RowFor(_dimensions));
        double font = BaseFontSize * _dimensions.UiTextPercent / 100d;
        // Role radius, never above half of the element's height; scale 0 is exactly square.
        CornerRadius Radius(double role, double height) => new(Math.Min(role * shape, height / 2));
        _focusButton.CornerRadius = Radius(RadiusControl, row);
        _focusButton.MinHeight = row;
        _button.CornerRadius = Radius(RadiusControl, row);
        _errorSurface.CornerRadius = Radius(RadiusControl, row);
        _card.CornerRadius = Radius(RadiusCard, 120);
        CornerRadius = Radius(RadiusCard, 400);
        _table.CornerRadius = Radius(RadiusCard, row * 3);
        _selectionBar.CornerRadius = Radius(RadiusSmall, row);
        _dialog.CornerRadius = Radius(RadiusPopup, 120);
        _dialogPrimary.CornerRadius = _dialogSecondary.CornerRadius = Radius(RadiusControl, row);
        _post.CornerRadius = Radius(RadiusCard, 100);
        _toast.CornerRadius = Radius(RadiusPopup, row);
        _overlayScrim.CornerRadius = Radius(RadiusCard, 100);
        foreach (Border cell in _rows) cell.Height = row;
        foreach (TextBlock text in _rowTexts) text.FontSize = font;
        foreach (TextBlock text in new[] { _focusText, _dialogTitle, _dialogBody, _dialogPrimaryText, _dialogSecondaryText, _postAuthor, _postText, _postQuote, _toastText })
            text.FontSize = font;
        _dialogTitle.FontWeight = FontWeight.SemiBold;
        _postAuthor.FontWeight = FontWeight.SemiBold;
        if (_palette != null) PaintStudioSamples(_palette);
        else ApplyStudioShadows(ThemeTokenTheme.Dark);
    }

    /// <summary>The row height of a density: preset (28 / 32 / 40) times the factor.</summary>
    internal static double RowFor(ThemeStudioDimensions dimensions)
    {
        double preset = dimensions.Density switch { DensityPreset.Compact => RowCompact, DensityPreset.Comfortable => RowComfortable, _ => RowNormal };
        return preset * (dimensions.DensityPercent ?? ThemeStudioDimensions.DensityDefault) / 100d;
    }

    private void ApplyStudioShadows(ThemeTokenTheme theme)
    {
        ElevationProfile profile = _dimensions.OverlayDepth switch { 0 => ElevationProfile.Flat, 1 => ElevationProfile.Subtle, _ => ElevationProfile.Standard };
        BoxShadows shadow = DesignTokenCatalog.BuiltIn(theme).Elevation.E4ShadowSpec.Resolve(profile);
        _dialog.BoxShadow = shadow;
        _toast.BoxShadow = shadow;
    }

    private void PaintStudioSamples(ThemePalette palette)
    {
        IReadOnlyDictionary<string, Color> colors = palette.Colors;
        IBrush Brush(string key) => new SolidColorBrush(colors[key]);
        _samplesTitle.Foreground = Brush("Workspace.Muted");
        _focusButton.Background = Brush("Workspace.Panel");
        _focusButton.BorderBrush = Brush("Workspace.Accent"); // the focus ring is the accent at 2 DIP
        _focusText.Foreground = Brush("Workspace.Text");
        _table.Background = Brush("Workspace.Panel");
        _table.BorderBrush = Brush("Workspace.CardEdge");
        _rows[0].Background = Brush("Workspace.Raised");
        _rows[1].Background = Brush("Workspace.AccentSurface");
        _rows[2].Background = Brush("Workspace.Panel");
        _selectionBar.Background = Brush("Workspace.Accent");
        _rowTexts[0].Foreground = Brush("Workspace.Muted");
        _rowTexts[1].Foreground = Brush("Workspace.Text");
        _rowTexts[2].Foreground = Brush("Workspace.Text");
        _dialog.Background = Brush("Workspace.Overlay");
        _dialog.BorderBrush = Brush("Workspace.Border");
        ApplyStudioShadows(palette.Theme);
        _dialogTitle.Foreground = Brush("Workspace.Text");
        _dialogBody.Foreground = Brush("Workspace.Muted");
        _dialogPrimary.Background = Brush("Workspace.Accent");
        _dialogPrimaryText.Foreground = Brush("Workspace.OnAccent");
        _dialogSecondary.BorderBrush = Brush("Workspace.ControlBorder");
        _dialogSecondaryText.Foreground = Brush("Workspace.Text");
        _overlayScrim.Background = Brush("Workspace.Scrim");
        _toast.Background = Brush("Workspace.Overlay");
        _toast.BorderBrush = Brush("Workspace.Border");
        _toastText.Foreground = Brush("Workspace.Text");
        // The reader post follows the chosen reader scheme; "App theme" uses the theme's own colours.
        if (ReaderPalette.Find(_dimensions.ReaderScheme) is { } reader)
        {
            _post.Background = new SolidColorBrush(ThemeCustomization.ParseHex(reader.Card));
            _post.BorderBrush = new SolidColorBrush(ThemeCustomization.ParseHex(reader.Edge));
            _postAuthor.Foreground = new SolidColorBrush(ThemeCustomization.ParseHex(reader.Author));
            _postText.Foreground = new SolidColorBrush(ThemeCustomization.ParseHex(reader.Text));
            _postQuote.Foreground = new SolidColorBrush(ThemeCustomization.ParseHex(reader.Greentext));
        }
        else
        {
            _post.Background = Brush("Workspace.Card");
            _post.BorderBrush = Brush("Workspace.CardEdge");
            _postAuthor.Foreground = Brush("Workspace.Accent");
            _postText.Foreground = Brush("Workspace.Text");
            _postQuote.Foreground = Brush("Workspace.ReaderGreentext");
        }
    }

    private void ApplyStudioTexts()
    {
        _samplesTitle.Text = Texts.T("theme.studio.samples");
        _focusText.Text = Texts.T("theme.studio.sample.focus");
        _rowTexts[0].Text = Texts.T("theme.studio.sample.header");
        _rowTexts[1].Text = Texts.T("theme.studio.sample.selected");
        _rowTexts[2].Text = Texts.T("theme.studio.sample.row");
        _dialogTitle.Text = Texts.T("theme.studio.sample.dialogTitle");
        _dialogBody.Text = Texts.T("theme.colors.preview.muted");
        _dialogPrimaryText.Text = Texts.T("theme.colors.preview.button");
        _dialogSecondaryText.Text = Texts.T("action.cancel");
        _postAuthor.Text = Texts.T("theme.studio.sample.author");
        _postQuote.Text = Texts.T("theme.studio.sample.quote");
        _postText.Text = Texts.T("theme.colors.preview.text");
        _toastText.Text = Texts.T("theme.studio.sample.toast");
    }
}

/// <summary>Sizes of the studio samples that are not tied to one control.</summary>
internal static class ThemeStudioMetrics
{
    /// <summary>The smallest hit area of any row or button, whatever the density (design tokens: 28 DIP).</summary>
    internal const double MinimumHitTarget = DesignTokenBounds.MinimumHitTargetDip;
}
