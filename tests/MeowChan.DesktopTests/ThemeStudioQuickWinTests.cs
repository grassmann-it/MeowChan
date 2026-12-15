using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Views.Settings;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ThemeStudioQuickWinTests : IDisposable
{
    public ThemeStudioQuickWinTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void ThemeColorRowCentersStateHexAndResetBesideTheRoleText() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
            ThemeColorsDialog dialog = new(model, ThemeTokenTheme.Dark, _ => Task.CompletedTask);
            dialog.Show();
            try
            {
                dialog.UpdateLayout();
                Assert.NotEmpty(dialog.Rows);
                foreach (ThemeColorRow row in dialog.Rows)
                {
                    Assert.Contains("mono", row.HexBox.Classes);
                    Assert.Contains("tnum", row.ContrastText.Classes);

                    StackPanel roleText = Assert.IsType<StackPanel>(row.NameText.Parent);
                    Grid layout = Assert.IsType<Grid>(roleText.Parent);
                    Assert.Same(layout, row.StateText.Parent);
                    Assert.True(layout.ColumnDefinitions[Grid.GetColumn(roleText)].Width.IsStar);
                    Assert.True(layout.ColumnDefinitions[Grid.GetColumn(row.StateText)].Width.IsAuto);
                    Assert.Equal(WorkspaceMetrics.Space8, layout.ColumnSpacing);
                    double stateCenter = CenterY(row.StateText, row);
                    Assert.InRange(CenterY(row.HexBox, row), stateCenter - 1, stateCenter + 1);
                    Assert.InRange(CenterY(row.ResetButton, row), stateCenter - 1, stateCenter + 1);
                    Assert.Equal(TextTrimming.CharacterEllipsis, row.NameText.TextTrimming);
                    Assert.Equal(TextWrapping.NoWrap, row.NameText.TextWrapping);
                    Assert.Equal(1, row.NameText.MaxLines);
                    Assert.Equal(VerticalAlignment.Center, row.NameText.VerticalAlignment);
                    Assert.Equal(VerticalAlignment.Center, row.StateText.VerticalAlignment);
                    Assert.Equal(row.NameText.Text, ToolTip.GetTip(row.NameText));
                }

                Texts.SetLanguage("ru");
                Dispatcher.UIThread.RunJobs();
                ThemeColorRow first = dialog.Rows[0];
                Assert.Equal(ThemeColorsText.RoleName(first.Role.Id), first.NameText.Text);
                Assert.Equal(first.NameText.Text, ToolTip.GetTip(first.NameText));
            }
            finally
            {
                dialog.Close();
            }
        });

    private static double CenterY(Control control, Visual within) =>
        control.TranslatePoint(default, within)!.Value.Y + control.Bounds.Height / 2;

    [Fact]
    public void ThemePreviewShowsWholeDialogButtonsBeforeTheScrollableSamples() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
            ThemeColorsDialog dialog = new(model, ThemeTokenTheme.Dark, _ => Task.CompletedTask);
            dialog.Show();
            try
            {
                dialog.UpdateLayout();
                ScrollViewer scroll = dialog.GetVisualDescendants().OfType<ScrollViewer>()
                    .Single(viewer => viewer.Name == "ThemeStudioPreviewScroll");
                StackPanel sample = Assert.IsType<StackPanel>(dialog.Preview.Dialog.Child);
                WrapPanel actions = Assert.IsType<WrapPanel>(sample.Children[^1]);
                Assert.Equal(2, actions.Children.Count);
                foreach (Control button in actions.Children)
                {
                    Point top = button.TranslatePoint(default, scroll)!.Value;
                    Assert.True(button.Bounds.Height > 0);
                    Assert.InRange(top.Y + button.Bounds.Height, 0, scroll.Viewport.Height + 1);
                    Assert.InRange(top.X + button.Bounds.Width, 0, scroll.Viewport.Width + 1);
                }
                Assert.True(dialog.Preview.Table.TranslatePoint(default, scroll)!.Value.Y >
                    dialog.Preview.Dialog.TranslatePoint(default, scroll)!.Value.Y);
                Assert.Equal(ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);
            }
            finally
            {
                dialog.Close();
            }
        });

    [Fact]
    public void ThemeStudioSliderUsesTnumAndWorkspaceMetricsSpacing() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
            ThemeStudioHost host = new(ThemeStudioDimensions.Default, new ThemeStudioCapabilities(), _ => { });
            ThemeColorsDialog dialog = new(model, ThemeTokenTheme.Dark, (_, _, _) => Task.CompletedTask, null, null, null, null, host);
            dialog.Show();
            try
            {
                ThemeStudioSlider slider = dialog.TypeSlider;
                Assert.Contains("workspace-meta", slider.ValueText.Classes);
                Assert.Contains("tnum", slider.ValueText.Classes);
                Assert.Equal(WorkspaceMetrics.Space4, slider.Spacing);

                Grid row = Assert.IsType<Grid>(slider.Slider.Parent);
                Assert.Same(row, slider.ValueText.Parent);
                Assert.Equal(WorkspaceMetrics.Space12, row.ColumnSpacing);
                Assert.Equal(1, Grid.GetColumn(slider.ValueText));
            }
            finally
            {
                dialog.Close();
            }
        });

    [Fact]
    public void ThemeColorsDialogUsesUniformPresetGridCenteredHeaderAndDialogBodyToken() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeConfiguratorModel model = new(ThemeColorOverrides.Empty, ThemePaletteTests.Base);
            ThemeColorsDialog dialog = new(model, ThemeTokenTheme.Light, _ => Task.CompletedTask);
            dialog.Show();
            try
            {
                Dispatcher.UIThread.RunJobs();
                Assert.NotEmpty(dialog.PresetButtons);
                foreach (ToggleButton button in dialog.PresetButtons)
                {
                    Assert.True(button.MinWidth >= 72);
                    Assert.Equal(new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4), button.Padding);
                }

                ScrollViewer bodyScroll = dialog.GetVisualDescendants().OfType<ScrollViewer>().Single(sv => sv.Name == DialogFrame.BodyName);
                Border bodyHost = Assert.IsType<Border>(bodyScroll.Content);
                Assert.Contains("workspace-dialog-body", bodyHost.Classes);
                Grid bodyGrid = Assert.IsType<Grid>(bodyHost.Child);
                Assert.Equal(default(Thickness), bodyGrid.Margin);

                WrapPanel presetRow = dialog.GetVisualDescendants().OfType<WrapPanel>().Single(wp => wp.Name == "ThemeAccentPresets");
                StackPanel presetSection = Assert.IsType<StackPanel>(presetRow.Parent);
                Grid presetsHead = Assert.IsType<Grid>(presetSection.Children[0]);
                Assert.Equal(WorkspaceMetrics.Space8, presetsHead.ColumnSpacing);
                foreach (Control child in presetsHead.Children)
                    Assert.Equal(VerticalAlignment.Center, child.VerticalAlignment);
            }
            finally
            {
                dialog.Close();
            }
        });

    [Fact]
    public void WorkspaceStylesDefineMonoForTextBoxHexFields()
    {
        string styles = File.ReadAllText(ThemePaletteTests.Root("Desktop/WorkspaceStyles.axaml"));
        Assert.Contains("<Style Selector=\"TextBox.mono\"><Setter Property=\"FontFamily\" Value=\"{DynamicResource Workspace.Font.Mono}\" /></Style>", styles);
    }
}
