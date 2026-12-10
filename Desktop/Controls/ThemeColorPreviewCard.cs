using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// TH3: the live preview of the colour dialog. A small page (background), a panel on it with text, muted text, an accent button, a chip,
/// the favorite star and an error line, all painted from the <see cref="ThemePalette"/> the draft would give, not from the colours
/// the window shows now, so the Light preview is Light even while the app is Dark. Drawn with the same palette keys as the real
/// controls (Background, Card, CardEdge, Text, Muted, Accent, OnAccent, ChipFill, ChipBorder, Favorite, Error, ErrorSurface). It takes
/// no input; the accessible name is the title, and the sample lines are read as the text they are.
/// </summary>
internal sealed partial class ThemeColorPreviewCard : Border
{
    private readonly TextBlock _title = new() { Name = "ThemeColorPreviewTitle" };
    private readonly Border _card = new() { Name = "ThemeColorPreviewPanel", BorderThickness = new Thickness(1), Padding = new Thickness(12) };
    private readonly TextBlock _text = new() { Name = "ThemeColorPreviewText", TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _muted = new() { Name = "ThemeColorPreviewMuted", TextWrapping = TextWrapping.Wrap };
    private readonly Border _button = new() { Name = "ThemeColorPreviewButton", Padding = new Thickness(12, 4) };
    private readonly TextBlock _buttonText = new();
    private readonly Border _chip = new() { Name = "ThemeColorPreviewChip", BorderThickness = new Thickness(1), Padding = new Thickness(8, 2) };
    private readonly TextBlock _chipText = new();
    private readonly Path _star = WorkspaceIcons.CreatePath(WorkspaceIcons.HeartFilled, inheritForeground: false);
    private readonly TextBlock _starText = new();
    private readonly Path _rating = WorkspaceIcons.CreatePath(WorkspaceIcons.StarFilled, inheritForeground: false);
    private readonly TextBlock _ratingText = new();
    private readonly Border _errorSurface = new() { Name = "ThemeColorPreviewErrorSurface", Padding = new Thickness(8, 4) };
    private readonly TextBlock _error = new() { Name = "ThemeColorPreviewError", TextWrapping = TextWrapping.Wrap };
    private ThemePalette? _palette;
    private string _variantName = string.Empty;

    internal ThemeColorPreviewCard()
    {
        Name = "ThemeColorPreviewCard";
        BorderThickness = new Thickness(1);
        Padding = new Thickness(12);
        Width = ThemeColorsMetrics.PreviewWidth;
        VerticalAlignment = VerticalAlignment.Top;
        this[!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Card");
        _card[!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Card");
        _button[!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
        _chip[!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Pill");
        _errorSurface[!CornerRadiusProperty] = new DynamicResourceExtension("Workspace.Shape.Radius.Control");
        foreach (Path mark in new[] { _star, _rating })
        {
            mark.Stretch = Stretch.Uniform; mark.Width = 16; mark.Height = 16; mark.VerticalAlignment = VerticalAlignment.Center;
        }
        _button.Child = _buttonText; _chip.Child = _chipText; _errorSurface.Child = _error;
        WrapPanel marks = new() { ItemSpacing = 8, LineSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        marks.Children.Add(_button); marks.Children.Add(_chip);
        marks.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _star, _starText } });
        marks.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Children = { _rating, _ratingText } });
        _card.Child = new StackPanel { Spacing = 8, Children = { _text, _muted, marks, _errorSurface } };
        StackPanel stack = new() { Spacing = 8, Children = { _title, _card } };
        BuildStudioSamples(stack);
        Child = stack;
        ApplyTexts();
    }

    internal TextBlock Title => _title;
    internal Border PanelBorder => _card;
    internal TextBlock Text => _text;
    internal Border AccentButton => _button;
    internal TextBlock AccentButtonText => _buttonText;
    internal Border ErrorSurface => _errorSurface;
    internal TextBlock ErrorText => _error;
    /// <summary>The favourite heart and the rating star of the sample (each painted in its own colour).</summary>
    internal Path FavoriteMark => _star;
    internal Path RatingMark => _rating;
    /// <summary>The palette the card is painted with, or null before the first <see cref="Show"/>.</summary>
    internal ThemePalette? Palette => _palette;

    internal void ShowFonts(TypographyTokens type, string language)
    {
        var resources = new ResourceDictionary();
        ReaderFonts.WriteThemeFamilies(resources, type, language);
        TextElement.SetFontFamily(this, (FontFamily)resources[ReaderFonts.UiFamilyResource]!);
        _text.FontFamily = (FontFamily)resources[ReaderFonts.ReadingFamilyResource]!;
        _muted.FontFamily = (FontFamily)resources[ReaderFonts.MonoFamilyResource]!;
        _buttonText.FontWeight = FontWeight.SemiBold;
    }

    /// <summary>Paints the card with <paramref name="palette"/>; <paramref name="variantName"/> is the localized name of its variant (Light or Dark).</summary>
    internal void Show(ThemePalette palette, string variantName)
    {
        ArgumentNullException.ThrowIfNull(palette);
        _palette = palette;
        _variantName = variantName;
        IReadOnlyDictionary<string, Color> colors = palette.Colors;
        IBrush Brush(string key) => new SolidColorBrush(colors[key]);
        Background = Brush("Workspace.Background");
        BorderBrush = Brush("Workspace.Border");
        _card.Background = Brush("Workspace.Panel");
        _card.BorderBrush = Brush("Workspace.CardEdge");
        _title.Foreground = Brush("Workspace.Muted");
        _text.Foreground = Brush("Workspace.Text");
        _muted.Foreground = Brush("Workspace.Muted");
        _button.Background = Brush("Workspace.Accent");
        _buttonText.Foreground = Brush("Workspace.OnAccent");
        _chip.Background = Brush("Workspace.ChipFill");
        _chip.BorderBrush = Brush("Workspace.ChipBorder");
        _chipText.Foreground = Brush("Workspace.Text");
        _star.Stroke = Brush(FavoriteStar.Token);
        _star.Fill = Brush(FavoriteStar.Token);
        _rating.Stroke = Brush(RatingStar.Token);
        _rating.Fill = Brush(RatingStar.Token);
        _starText.Foreground = Brush("Workspace.Text");
        _ratingText.Foreground = Brush("Workspace.Text");
        _errorSurface.Background = Brush("Workspace.ErrorSurface");
        _error.Foreground = Brush("Workspace.Error");
        PaintStudioSamples(palette);
        ApplyTexts();
    }

    /// <summary>Sets the language-dependent texts; called again after a language change.</summary>
    internal void ApplyTexts()
    {
        _title.Text = Texts.T("theme.colors.preview.title", _variantName);
        AutomationProperties.SetName(this, _title.Text);
        _text.Text = Texts.T("theme.colors.preview.text");
        _muted.Text = Texts.T("theme.colors.preview.muted");
        _buttonText.Text = Texts.T("theme.colors.preview.button");
        _chipText.Text = Texts.T("theme.colors.preview.chip");
        _starText.Text = Texts.T("theme.color.favorite");
        _ratingText.Text = Texts.T("theme.color.rating");
        _error.Text = Texts.T("theme.colors.preview.error");
        ApplyStudioTexts();
    }
}
