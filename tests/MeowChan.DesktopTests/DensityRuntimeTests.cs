using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class DensityRuntimeTests
{
    [Theory]
    [InlineData("compact", 0.85, 28)]
    [InlineData("normal", 1.00, 32)]
    [InlineData("comfortable", 1.15, 40)]
    public void PresetScalesSpacingAndSelectsItsNominalTableHeight(string preset, double factor, double height)
    {
        ThemeTokenDocument theme = ParseDensity($$"""{"preset":"{{preset}}"}""");
        LayoutTokens layout = ThemeTokenResolver.Resolve(theme, ThemeTokenTheme.Dark).Tokens!.Layout;
        Assert.Equal(factor, layout.DensityScale);
        Assert.Equal(Math.Round(12 * factor, 1), layout.PageInset.Top);
        Assert.Equal(height, layout.ActiveRowHeight);
        Assert.Equal((40d, 40d, 24d), (layout.BandTitleBar, layout.BandFooter, layout.BandStatusBar));
    }

    [Fact]
    public void LegacyCompactChoiceOverridesThemeAndAnExplicitPersonalScaleStillWins()
    {
        Config config = new() { CompactDensity = true };
        ThemeTokenDocument theme = ParseDensity("""{"preset":"comfortable","scale":1.25}""");
        LayoutTokens layout = Resolve(config, theme).Layout;
        Assert.Equal(DensityPreset.Compact, layout.Preset);
        Assert.Equal(0.85, layout.DensityScale);
        Assert.Equal(28, layout.ActiveRowHeight);

        config.PersonalAppearance = new() { DensityPercent = 125 };
        layout = Resolve(config, theme).Layout;
        Assert.Equal(DensityPreset.Compact, layout.Preset);
        Assert.Equal(1.25, layout.DensityScale);
        Assert.Equal(35, layout.ActiveRowHeight);
    }

    [Fact]
    public void TheDensestTableKeepsRoomForEnlargedText()
    {
        var config = new Config { UiTextPercent = 150, PersonalAppearance = new() { DensityPercent = 80 } };
        ResolvedDesignTokens tokens = Resolve(config);
        LayoutTokens layout = tokens.Layout;
        var resources = new ResourceDictionary();
        DesignTokenRuntime.WriteResources(resources, tokens);
        double cell = Assert.IsType<double>(resources["Workspace.Size.TableRow"]);
        double header = Assert.IsType<double>(resources["Workspace.Size.TableHeader"]);
        Thickness padding = Assert.IsType<Thickness>(resources["Workspace.Inset.TableHeading"]);
        Assert.Equal(28, layout.ActiveRowHeight);
        Assert.True(cell >= tokens.Typography.Body.LineHeightDip + 1);
        Assert.True(header >= tokens.Typography.Small.LineHeightDip + padding.Top + padding.Bottom + 1);
    }

    [Theory]
    [InlineData(860, "ru")]
    [InlineData(900, "de")]
    [InlineData(1440, "en")]
    public void RealControlsFollowLiveDensityAt150PercentDpiWithoutClipping(int width, string language) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            string label = language switch
            {
                "de" => "Ordner und Speicherort auswählen",
                "ru" => "Выбрать папку и место хранения",
                _ => "Choose folder and storage location"
            };
            var input = new TextBox { Text = label };
            var action = new Button { Content = label };
            var icon = new Button { Classes = { "icon-square" } };
            var toolbar = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { input, action, icon } };
            var table = new DataGrid { ItemsSource = Enumerable.Range(0, 40).ToArray(), AutoGenerateColumns = false };
            table.Columns.Add(new DataGridTextColumn
            {
                Header = label, Binding = new Binding(), Width = new DataGridLength(1, DataGridLengthUnitType.Star)
            });
            Grid.SetRow(table, 1);
            var sidebarClose = new Button();
            var sidebar = new MediaSidebarHeader(new TextBlock { Text = label }, new MediaPositionPill("Position"), sidebarClose);
            var body = new Grid
            {
                [!Layoutable.MarginProperty] = new DynamicResourceExtension(WorkspaceTokens.InsetPage),
                RowDefinitions = new RowDefinitions("Auto,*,Auto"),
                Children = { toolbar, table, sidebar }
            };
            Grid.SetRow(sidebar, 2);
            Grid frame = DialogFrame.Build(new TextBlock { Text = label }, body, null, fillBody: true);
            var window = new Window
            {
                Width = width, Height = 640, Content = frame, RequestedThemeVariant = ThemeRuntime.Variant(ThemeTokenTheme.Dark)
            };
            window.SetRenderScaling(1.5);
            try
            {
                window.Show();
                Settle();
                table.SelectedIndex = 0;
                object? selected = table.SelectedItem;
                ResourceDictionary? previous = null;
                foreach ((int percent, double height) in new[] { (100, 32d), (80, 28d), (125, 40d), (100, 32d) })
                {
                    var config = new Config { PersonalAppearance = new() { DensityPercent = percent } };
                    ResolvedDesignTokens tokens = Resolve(config);
                    var resources = new ResourceDictionary();
                    DesignTokenRuntime.WriteResources(resources, tokens);
                    if (previous == null) window.Resources.MergedDictionaries.Add(resources);
                    else window.Resources.MergedDictionaries[0] = resources;
                    previous = resources;
                    Settle();

                    Assert.Equal(1.5, window.RenderScaling);
                    Assert.InRange(window.ClientSize.Width, width - 1, width + 1);
                    Assert.Equal(tokens.Layout.PageInset, body.Margin);
                    Assert.Equal(tokens.Layout.DialogHeaderInset, Assert.IsType<Border>(frame.Children[0]).Padding);
                    Assert.Equal(height, table.RowHeight);
                    Assert.Equal(height, table.ColumnHeaderHeight);
                    Assert.Equal(height, input.MinHeight);
                    Assert.Equal(height, action.MinHeight);
                    Assert.Equal(height, icon.Width);
                    Assert.Equal(height, sidebarClose.Width);
                    Assert.Equal(0, table.SelectedIndex);
                    Assert.Equal(selected, table.SelectedItem);
                    Assert.All(new Control[] { input, action, icon, table, sidebarClose }, control =>
                    {
                        Point at = control.TranslatePoint(default, window)!.Value;
                        Assert.True(at.X >= -1 && at.Y >= -1);
                        Assert.InRange(control.Bounds.Width + at.X, 28, window.ClientSize.Width + 1);
                        Assert.InRange(control.Bounds.Height + at.Y, 28, window.ClientSize.Height + 1);
                        Assert.True(control.Bounds.Width + 0.75 >= 28 && control.Bounds.Height + 0.75 >= 28);
                    });
                    Assert.True(table.GetVisualDescendants().OfType<DataGridRow>().Any(row => row.Bounds.Height >= 27.5));
                }
            }
            finally { window.Close(); }

            void Settle()
            {
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
            }
        });

    private static ResolvedDesignTokens Resolve(Config config, ThemeTokenDocument? theme = null) =>
        ThemeTokenResolver.Resolve(theme, ThemeTokenTheme.Dark, config.PersonalDesignTokens).Tokens!;

    private static ThemeTokenDocument ParseDensity(string density)
    {
        string json = $$"""
            {"format":"meowchan-theme","version":2,"tokens":1,"base":"Dark",
             "meta":{"id":"example.density","name":"Density","version":"1.0.0"},"density":{{density}}}
            """;
        ThemeTokenParseResult parsed = ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(json));
        Assert.True(parsed.Success, string.Join(", ", parsed.Diagnostics));
        return parsed.Document!;
    }
}
