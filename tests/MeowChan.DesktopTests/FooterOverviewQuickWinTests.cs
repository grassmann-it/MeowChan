using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Desktop.Views.Settings;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FooterOverviewQuickWinTests : IDisposable
{
    private readonly string _previousLanguage;

    public FooterOverviewQuickWinTests()
    {
        Texts.Initialize();
        _previousLanguage = Texts.Language;
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_previousLanguage);
    }

    [Fact]
    public void FooterLayoutEditorRowsKeepFiveChildrenWithRightAlignedTnumShortcutsAndPinnedTip() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        FooterLayoutEditor editor = new();
        editor.Resources[DesignTokenKeys.LayoutRowHeightActive] = 32d;

        Assert.Equal(WorkspaceMetrics.Space4, editor.Rows.Spacing);
        Assert.Equal(WorkspaceMetrics.Space8, Assert.IsType<StackPanel>(editor.Content).Spacing);

        Grid[] rows = editor.Rows.Children.OfType<Grid>().ToArray();
        Assert.NotEmpty(rows);

        foreach (Grid row in rows)
        {
            Assert.Equal(5, row.Children.Count);
            Assert.Equal(32d, row.MinHeight);
            Assert.Equal(220, row.ColumnDefinitions[1].MaxWidth);

            TextBlock title = Assert.IsType<TextBlock>(row.Children[0]);
            TextBlock shortcut = Assert.IsType<TextBlock>(row.Children[1]);
            Button up = Assert.IsType<Button>(row.Children[2]);
            Button down = Assert.IsType<Button>(row.Children[3]);
            ToggleSwitch toggle = Assert.IsType<ToggleSwitch>(row.Children[4]);

            Assert.StartsWith("FooterPageLabel", title.Name, StringComparison.Ordinal);
            Assert.StartsWith("FooterShortcut", shortcut.Name, StringComparison.Ordinal);
            Assert.Equal(HorizontalAlignment.Right, shortcut.HorizontalAlignment);
            Assert.Equal(TextAlignment.Right, shortcut.TextAlignment);
            Assert.Contains("tnum", shortcut.Classes);
            Assert.Contains("workspace-meta", shortcut.Classes);

            Assert.Equal(VerticalAlignment.Center, up.VerticalAlignment);
            Assert.Equal(VerticalAlignment.Center, down.VerticalAlignment);

            bool pinned = row.Tag as string == "navigation.downloads";
            if (pinned)
            {
                Assert.Equal(Texts.T("settings.footer.always"), ToolTip.GetTip(title));
                Assert.Equal(Texts.T("settings.footer.always"), ToolTip.GetTip(toggle));
            }
            else
            {
                Assert.Null(ToolTip.GetTip(title));
            }
        }

        editor.Resources[DesignTokenKeys.LayoutRowHeightActive] = 40d;
        Assert.All(rows, row => Assert.Equal(40d, row.MinHeight));
    });

    [Fact]
    public void WorkViewOverviewControlUsesFieldLabelsTabularStatusAndSubtleResetButtonWithIcon() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using WorkViewOverviewControl overview = new();
        overview.EnsureLoaded();

        TextBlock pageLabel = Field<TextBlock>(overview, "_pageLabel");
        TextBlock textLabel = Field<TextBlock>(overview, "_textLabel");
        TextBlock status = Field<TextBlock>(overview, "_status");
        Button clearFilters = Field<Button>(overview, "_clearFilters");

        Assert.Contains("workspace-field-label", pageLabel.Classes);
        Assert.Contains("workspace-field-label", textLabel.Classes);

        Assert.Contains("workspace-meta", status.Classes);
        Assert.Contains("tnum", status.Classes);

        Assert.Contains("subtle", clearFilters.Classes);
        Assert.Equal("rotate-ccw", IconButtons.KeyOf(clearFilters));
        Assert.Equal(Texts.T("diagnostics.clearFilters"), Assert.IsType<string>(clearFilters.Content));
        Assert.NotNull(clearFilters.ContentTemplate);

        Grid layout = Assert.IsType<Grid>(overview.Content);
        Assert.Equal(WorkspaceMetrics.Space8, layout.RowSpacing);

        Grid fields = Assert.IsType<Grid>(layout.Children[1]);
        Assert.Equal(WorkspaceMetrics.Space8, fields.ColumnSpacing);
        Assert.Equal(WorkspaceMetrics.Space4, Assert.IsType<StackPanel>(fields.Children[0]).Spacing);
        Assert.Equal(WorkspaceMetrics.Space4, Assert.IsType<StackPanel>(fields.Children[1]).Spacing);

        // OverviewCell is instantiated by DataGrid row templates; verify its Margin token directly.
        Type cellType = typeof(WorkViewOverviewControl).GetNestedType("OverviewCell", BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing OverviewCell nested type.");
        ConstructorInfo ctor = cellType.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Single();
        WorkViewOverview.Row row = WorkViewOverview.Build().First();
        Control cell = (Control)ctor.Invoke([overview, row, null]);
        Assert.Equal(new Thickness(WorkspaceMetrics.Space8, WorkspaceMetrics.Space4), cell.Margin);
    });

    private static T Field<T>(WorkViewOverviewControl overview, string name) =>
        (T)(typeof(WorkViewOverviewControl).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Missing overview field: " + name)).GetValue(overview)!;
}
