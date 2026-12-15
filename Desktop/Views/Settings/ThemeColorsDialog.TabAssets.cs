using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;

namespace MeowChan.Desktop.Views.Settings;

internal sealed partial class ThemeColorsDialog
{
    private readonly TextBlock _mascotLabel = new(), _iconPackLabel = new();
    private readonly TextBlock _mascotHint = StudioNote("ThemeStudioMascotHint");
    private readonly ComboBox _mascotMode = new() { Name = "ThemeStudioMascotMode" };
    private readonly ComboBox _iconPack = new() { Name = "ThemeStudioIconPack" };
    private readonly Image _mascotPreview = new()
    {
        Name = "ThemeStudioMascotPreview", IsHitTestVisible = false, Stretch = Stretch.Uniform,
        HorizontalAlignment = HorizontalAlignment.Left,
        [!WidthProperty] = new DynamicResourceExtension("Workspace.Size.EmptyStateMascot"),
        [!HeightProperty] = new DynamicResourceExtension("Workspace.Size.EmptyStateMascot")
    };
    private readonly StackPanel _iconPreview = new()
    {
        Name = "ThemeStudioIconPreview", Orientation = Orientation.Horizontal, Spacing = WorkspaceMetrics.Space12,
        IsHitTestVisible = false
    };
    private static readonly string[] PreviewIconRoles = ["search", "book-open", "settings"];
    private readonly Bitmap?[] _iconPreviewBitmaps = new Bitmap?[PreviewIconRoles.Length];
    private bool _refreshingAssets;
    private string? _previewedIconPreference;

    private void AddAssetsTab()
    {
        foreach ((ComboBox box, TextBlock label) in new[] { (_mascotMode, _mascotLabel), (_iconPack, _iconPackLabel) })
        {
            box.ItemTemplate = new FuncDataTemplate<SettingsChoice>((choice, _) =>
                new TextBlock { Text = choice?.Label, TextTrimming = TextTrimming.CharacterEllipsis });
            AutomationProperties.SetLabeledBy(box, label);
        }
        foreach (string role in PreviewIconRoles)
            _iconPreview.Children.Add(new Border
            {
                Name = "ThemeStudioIcon_" + role,
                [!WidthProperty] = new DynamicResourceExtension("Workspace.Size.Icon"),
                [!HeightProperty] = new DynamicResourceExtension("Workspace.Size.Icon"),
                [!Border.BackgroundProperty] = new DynamicResourceExtension("Workspace.Text")
            });
        AutomationProperties.SetAccessibilityView(_mascotPreview, AccessibilityView.Raw);
        AutomationProperties.SetAccessibilityView(_iconPreview, AccessibilityView.Raw);
        _iconPreview.AttachedToVisualTree += (_, _) => RefreshAssetPreview();
        _mascotMode.SelectionChanged += (_, _) =>
        {
            if (!_refreshingAssets && _mascotMode.SelectedItem is SettingsChoice choice)
                _studioDraft!.Edit(draft => draft with { Mascot = choice.Value == Config.MascotModeBuiltin ? null : choice.Value }, ThemeChangeKind.Structural);
        };
        _iconPack.SelectionChanged += (_, _) =>
        {
            if (!_refreshingAssets && _iconPack.SelectedItem is SettingsChoice choice)
                _studioDraft!.Edit(draft => draft with { Icons = choice.Value == IconRuntime.UseTheme ? null : choice.Value }, ThemeChangeKind.Structural);
        };
        Closed += (_, _) => ClearIconPreview();
        AddStudioTab("assets", "theme.studio.tab.assets",
            StudioPageOf("ThemeStudioAssetsPage",
                StudioChoiceRow(_mascotLabel, _mascotMode, _mascotHint), _mascotPreview,
                StudioChoiceRow(_iconPackLabel, _iconPack, _iconPreview)),
            RefreshAssetsTab, ApplyAssetTexts);
    }

    private void RefreshAssetsTab()
    {
        _refreshingAssets = true;
        try
        {
            ThemeStudioDimensions draft = _studioDraft!.Draft;
            SelectAsset(_mascotMode, draft.Mascot ?? Config.MascotModeBuiltin);
            SelectAsset(_iconPack, draft.Icons ?? IconRuntime.UseTheme);
        }
        finally { _refreshingAssets = false; }
        RefreshAssetPreview();
    }

    private static void SelectAsset(ComboBox box, string value) =>
        box.SelectedItem = box.Items.OfType<SettingsChoice>().FirstOrDefault(choice => choice.Value == value) ?? box.Items[0];

    private void ApplyAssetTexts()
    {
        _mascotLabel.Text = Texts.T("settings.mascot.mode");
        _mascotHint.Text = Texts.T("settings.mascot.modeHint");
        _iconPackLabel.Text = Texts.T("settings.icons.label");
        _refreshingAssets = true;
        try
        {
            _mascotMode.ItemsSource = SettingsEditor.BuildMascotModeChoices();
            _iconPack.ItemsSource = SettingsEditor.BuildIconPackChoices(_studio!.AssetConfig!);
        }
        finally { _refreshingAssets = false; }
    }

    private void RefreshAssetPreview()
    {
        ThemeStudioDimensions draft = _studioDraft!.Draft;
        _mascotPreview.Source = ThemeLogo.PreviewBitmapFor(ThemeRuntime.Variant(_theme), draft.Mascot);
        _mascotPreview.IsVisible = _mascotPreview.Source != null;
        string preference = draft.Icons ?? IconRuntime.UseTheme;
        if (!_iconPreview.IsAttachedToVisualTree() || _previewedIconPreference == preference) return;
        ClearIconPreview();
        IconPack? pack = IconRuntime.PreviewPack(_studio!.AssetConfig!, preference);
        for (int index = 0; index < PreviewIconRoles.Length; index++)
        {
            var sample = (Border)_iconPreview.Children[index];
            _iconPreviewBitmaps[index] = IconRuntime.PreviewMask(PreviewIconRoles[index], pack);
            Bitmap? bitmap = _iconPreviewBitmaps[index];
            sample.OpacityMask = bitmap == null ? null : new ImageBrush(bitmap);
            sample.IsVisible = bitmap != null;
        }
        _previewedIconPreference = preference;
    }

    private void ClearIconPreview()
    {
        for (int index = 0; index < _iconPreviewBitmaps.Length; index++)
        {
            var sample = (Border)_iconPreview.Children[index];
            sample.OpacityMask = null;
            _iconPreviewBitmaps[index]?.Dispose();
            _iconPreviewBitmaps[index] = null;
        }
    }
}
