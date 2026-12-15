using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

/// <summary>
/// Deep links into the Status page (SM5): the Sources page passes the canonical id of its source to Status › Diagnostics (the
/// diagnostics segment presets its source filter), the tray lines open Status › Statistics, and the texts that name the
/// destination use the new path in all twelve languages.
/// </summary>
[Collection("Localization")]
public sealed class StatusDeepLinkTests : IDisposable
{
    public static readonly TheoryData<string> Languages =
        ["en", "de", "es", "fr", "ru", "it", "pl", "cs", "pt-BR", "ja", "ko", "zh-Hans"];

    public StatusDeepLinkTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    [Fact]
    public void TheSourcesPageHandsItsSourceIdToTheDiagnosticsSegment()
    {
        string page = File.ReadAllText(Source("Desktop/Views/Sources/SourcesPage.axaml.cs"));
        Assert.Contains("private readonly Action<string>? _openDiagnostics;", page);
        Assert.Contains("Action<string> openDiagnostics, Action addToDownloads", page);
        Assert.Contains("Selected is SourceListRow row) _openDiagnostics?.Invoke(row.Id);", page);
        string menu = File.ReadAllText(Source("Desktop/Views/Sources/SourcesPage.ContextMenus.cs"));
        Assert.Contains("AppendSourceActions(builder, source, fromList: true);", menu);
        string actions = File.ReadAllText(Source("Desktop/Views/Sources/SourcesPage.WorkViews.cs"));
        Assert.Contains("""Add("navigation.diagnostics", "sources.diagnostics", () => _openDiagnostics?.Invoke(row.Id), _openDiagnostics != null);""", actions);
        Assert.Contains("sourceId => ShowStatus(StatusSegment.Diagnostics, sourceId)", File.ReadAllText(Source("Desktop/Shell/MainWindow.Navigation.cs")));
    }

    [Fact]
    public void TheStatusPresetsTheFilterOnlyInTheDiagnosticsSegmentAndNeverRemembersTheRecoveryFallback()
    {
        string status = File.ReadAllText(Source("Desktop/Shell/MainWindow.Status.cs"));
        Assert.Contains("if (sourceId != null && target == StatusSegment.Diagnostics) _diagnosticsPage?.FilterSource(sourceId);", status);
        Assert.Contains("StatusPage.ResolveEffectiveSegment(requested, StatisticsSegmentAvailable, PerformanceSegmentAvailable)", status);
        Assert.Contains("if (StatisticsSegmentAvailable && target == desired) RememberStatusSegment(desired);", status);
        // The recovery route: the gate admits Status without a completed restore, only after a failed recovery.
        string navigation = File.ReadAllText(Source("Desktop/Shell/MainWindow.Navigation.cs"));
        Assert.Contains("page == WorkspacePage.Status && _session.Projection.View.State == DesktopSessionState.RecoveryFailed", navigation);
    }

    [Fact]
    public void TheTrayLinesOpenTheStatisticsSegment() => DownloadWindowFixture.Run(fixture =>
    {
        MainWindow window = fixture.Window;
        const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo presenterField = typeof(MainWindow).GetField("_trayStats", privateInstance)!;
        if (presenterField.GetValue(window) == null)
            typeof(MainWindow).GetMethod("AddTrayStatsItems", privateInstance)!.Invoke(window, [new NativeMenu()]);
        var presenter = Assert.IsType<TrayStatsPresenter>(presenterField.GetValue(window));
        window.SessionHost.Config.StatsTrayMenu = true;
        presenter.Refresh();
        NativeMenuItem line = presenter.Items[0];
        MethodInfo click = typeof(NativeMenuItem).GetMethods(privateInstance | BindingFlags.Public)
            .Single(method => method.Name.EndsWith("INativeMenuItemExporterEventsImplBridge.RaiseClicked", StringComparison.Ordinal));

        Assert.True(window.ShowStatus(StatusSegment.Diagnostics));
        window.Hide();
        FieldInfo shutdown = typeof(MainWindow).GetField("_shutdownRunning", BindingFlags.Instance | BindingFlags.NonPublic)!;
        shutdown.SetValue(window, true);
        try
        {
            click.Invoke(line, null);
            Assert.False(window.IsVisible);
            Assert.True(window.DiagnosticsSegmentShown);
        }
        finally { shutdown.SetValue(window, false); }

        click.Invoke(line, null);
        Assert.True(window.IsVisible);
        Assert.True(window.StatisticsSegmentShown);
        return Task.CompletedTask;
    });

    [Theory]
    [MemberData(nameof(Languages))]
    public void TheFeedbackHintNamesStatusAndDiagnosticsInEveryLanguage(string language)
    {
        Texts.SetLanguage(language);
        string hint = Texts.T("feedback.hint");
        string status = Texts.T("nav.status"), diagnostics = Texts.T("nav.diagnostics");
        Assert.Matches(PagePath(status, diagnostics), hint);
    }

    [Theory]
    [MemberData(nameof(Languages))]
    public void TheTrayMenuHintNamesTheStatisticsSegmentOfStatusInEveryLanguage(string language)
    {
        Texts.SetLanguage(language);
        string hint = Texts.T("stats.settings.trayMenuHint");
        Assert.Matches(PagePath(Texts.T("nav.status"), Texts.T("nav.statistics")), hint);
    }

    // "Status › Diagnostics" as a pack writes it: the page names may carry the language's quotation marks (ru «Состояние» › «Диагностика»).
    private static string PagePath(string page, string segment) =>
        "[«„“\"]?" + System.Text.RegularExpressions.Regex.Escape(page) + "[»“”\"]? › [«„“\"]?" + System.Text.RegularExpressions.Regex.Escape(segment);

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
