using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;
using Semi.Avalonia.DataGrid;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class StatisticsSourceNameTests
{
    [Theory]
    [InlineData(640)]
    [InlineData(1380)]
    public void PerSourceShowsBooruNamesAndKeepsTheDiagnosticKeys(int width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        Texts.Initialize();
        using IoStatsHub hub = new(new IoFakeSource(), options: new IoStatsOptions { Persist = false });
        using StatisticsPage page = new();
        Window window = new() { Content = page, Width = width, Height = 1000 };
        try
        {
            page.Attach(hub, id => MainWindow.StatisticsSourceName(id, []));
            IoCounts counts = new(1024, 0, 0, 0, 1, 0);
            page.Apply(new IoStatsSnapshot
            {
                RetentionDays = 7,
                Sources = [new("safebooruorg", counts, counts, counts, default), new("danbooru", counts, counts, counts, default)]
            });
            window.Show();
            ContextGestures.Settle(window);

            Assert.Equal(width == 1380, page.RowsGrid.IsEffectivelyVisible);
            CheckSource("safebooruorg", "Safebooru (safebooru.org)");
            CheckSource("danbooru", "Danbooru");

            void CheckSource(string key, string expected)
            {
                Assert.Contains(page.GetVisualDescendants().OfType<TextBlock>(), text =>
                    text.IsEffectivelyVisible && text.Text == expected && text.DataContext is StatisticsRow row
                    && row.Key == key && row.DiagnosticsSourceId == key);
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ProviderNamesTakePrecedenceAndUnknownKeysSurvive()
    {
        ProviderDescriptor provider = new("safebooruorg", "Custom name", new Uri("https://example.test/"), null, [], null, false);
        Assert.Equal("Custom name", MainWindow.StatisticsSourceName(provider.SourceId, [provider]));
        Assert.Equal("Safebooru (safebooru.org)", MainWindow.StatisticsSourceName(provider.SourceId, [provider with { DisplayName = provider.SourceId }]));
        Assert.Equal("Safebooru (safebooru.org)", MainWindow.StatisticsSourceName(provider.SourceId, [provider with { DisplayName = " " }]));
        Assert.Equal("old-source", MainWindow.StatisticsSourceName("old-source", [provider]));
    }
}
