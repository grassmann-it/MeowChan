using Avalonia.Controls;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan.DesktopTests;

/// <summary>The tray clipboard import: what a hidden window does with the result and how the outcome reaches tooltip and menu.</summary>
[Collection("Localization")]
public sealed class TrayClipboardFeedbackTests : IDisposable
{
    private static readonly DateTimeOffset Noon = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);
    private readonly string _previous = Texts.Language;

    public TrayClipboardFeedbackTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() => Texts.SetLanguage(_previous);

    private static TrayMenuModel.TrayClipboardResult Result(int added = 0, int duplicate = 0, int rejected = 0,
        bool failed = false, bool disabled = false, bool openedOtherPage = false, bool canceled = false) =>
        new(added, duplicate, rejected, failed, disabled, openedOtherPage, canceled);

    // ---- the decision for a hidden window --------------------------------------------------------------

    [Fact]
    public void EmptyClipboardReadFailureRejectionAndDisabledSourceRestoreDownloads()
    {
        TrayMenuModel.TrayClipboardAction restore = TrayMenuModel.TrayClipboardAction.RestoreToDownloads;
        // Empty clipboard or read failure: SubmitInputAsync sets the failure flag.
        Assert.Equal(restore, TrayMenuModel.DecideHiddenAction(Result(failed: true)));
        // Partially rejected: one added, one rejected is not a clean match.
        Assert.Equal(restore, TrayMenuModel.DecideHiddenAction(Result(added: 1, rejected: 1)));
        // A disabled source wants the Downloads bar visible.
        Assert.Equal(restore, TrayMenuModel.DecideHiddenAction(Result(disabled: true)));
        // Rejected URLs alone (no failure flag) still need the list.
        Assert.Equal(restore, TrayMenuModel.DecideHiddenAction(Result(rejected: 2)));
        // Nothing at all is not a clean match either.
        Assert.Equal(restore, TrayMenuModel.DecideHiddenAction(Result()));
    }

    [Fact]
    public void AnOpenedBooruOrArchivePageRestoresWithoutLeavingThatPage()
    {
        Assert.Equal(TrayMenuModel.TrayClipboardAction.RestoreCurrentPage,
            TrayMenuModel.DecideHiddenAction(Result(openedOtherPage: true)));
        // An opened page wins even when some entries were added.
        Assert.Equal(TrayMenuModel.TrayClipboardAction.RestoreCurrentPage,
            TrayMenuModel.DecideHiddenAction(Result(added: 1, openedOtherPage: true)));
    }

    [Fact]
    public void ACanceledImportKeepsTheWindowHidden()
    {
        Assert.Equal(TrayMenuModel.TrayClipboardAction.KeepHidden,
            TrayMenuModel.DecideHiddenAction(Result(canceled: true)));
        Assert.Null(TrayMenuModel.FormatClipboardOutcome(Result(canceled: true)));
    }

    [Fact]
    public void CleanMatchesKeepTheWindowHidden()
    {
        Assert.Equal(TrayMenuModel.TrayClipboardAction.KeepHidden, TrayMenuModel.DecideHiddenAction(Result(added: 2)));
        Assert.Equal(TrayMenuModel.TrayClipboardAction.KeepHidden, TrayMenuModel.DecideHiddenAction(Result(duplicate: 1)));
        Assert.Equal(TrayMenuModel.TrayClipboardAction.KeepHidden, TrayMenuModel.DecideHiddenAction(Result(added: 1, duplicate: 2)));
    }

    // ---- the localized summary --------------------------------------------------------------------------

    [Theory]
    [InlineData("en", 2, 0, "2 added")]
    [InlineData("en", 0, 1, "1 already watched")]
    [InlineData("en", 1, 2, "1 added · 2 already watched")]
    [InlineData("de", 2, 0, "2 hinzugefügt")]
    [InlineData("de", 0, 1, "1 bereits beobachtet")]
    [InlineData("de", 1, 2, "1 hinzugefügt · 2 bereits beobachtet")]
    public void FormatClipboardOutcomePrintsTheLocalizedSummary(string language, int added, int duplicate, string expected)
    {
        Texts.SetLanguage(language);
        Assert.Equal(expected, TrayMenuModel.FormatClipboardOutcome(Result(added: added, duplicate: duplicate)));
    }

    [Fact]
    public void FormatClipboardOutcomeIsNullForAnythingButACleanMatch()
    {
        Assert.Null(TrayMenuModel.FormatClipboardOutcome(null));
        // A failure, cancellation, opened page, disabled source or rejection is never summarized into the tray.
        Assert.Null(TrayMenuModel.FormatClipboardOutcome(Result(added: 2, failed: true)));
        Assert.Null(TrayMenuModel.FormatClipboardOutcome(Result(added: 2, disabled: true)));
        Assert.Null(TrayMenuModel.FormatClipboardOutcome(Result(added: 2, openedOtherPage: true)));
        Assert.Null(TrayMenuModel.FormatClipboardOutcome(Result(added: 2, canceled: true)));
        Assert.Null(TrayMenuModel.FormatClipboardOutcome(Result(added: 2, rejected: 1)));
        Assert.Null(TrayMenuModel.FormatClipboardOutcome(Result()));
    }

    // ---- tooltip and menu header ------------------------------------------------------------------------

    [Fact]
    public void TooltipIsUnchangedWithoutAStatus()
    {
        Texts.SetLanguage("en");
        Assert.Equal("MeowChan", TrayMenuModel.Tooltip(false, 0));
        Assert.Equal("MeowChan", TrayMenuModel.Tooltip(false, 0, extraStatus: null));
        Assert.Equal("MeowChan · paused", TrayMenuModel.Tooltip(true, 0));
        Assert.Equal("MeowChan · Active downloads: 2", TrayMenuModel.Tooltip(false, 2));
    }

    [Theory]
    [InlineData("en", "MeowChan · Clipboard: 2 added")]
    [InlineData("de", "MeowChan · Zwischenablage: 2 hinzugefügt")]
    public void TooltipAppendsTheClipboardPrefixToTheIdleName(string language, string expected)
    {
        Texts.SetLanguage(language);
        string status = Texts.T("tray.clipboardResult", TrayMenuModel.FormatClipboardOutcome(Result(added: 2)));
        Assert.Equal(expected, TrayMenuModel.Tooltip(false, 0, status));
    }

    [Fact]
    public void AppendStatusKeepsTheBaseWhenTheStatusIsBlank()
    {
        Assert.Equal("MeowChan", TrayMenuModel.AppendStatus("MeowChan", null));
        Assert.Equal("MeowChan", TrayMenuModel.AppendStatus("MeowChan", "  "));
        Assert.Equal("MeowChan · state", TrayMenuModel.AppendStatus("MeowChan", "state"));
    }

    [Theory]
    [InlineData("en", "Add URLs from clipboard", "Add URLs from clipboard · 2 added")]
    [InlineData("de", "URLs aus Zwischenablage hinzufügen", "URLs aus Zwischenablage hinzufügen · 2 hinzugefügt")]
    public void ClipboardHeaderAppendsOnlyTheRawOutcome(string language, string plain, string withOutcome)
    {
        Texts.SetLanguage(language);
        Assert.Equal(plain, TrayMenuModel.ClipboardHeader(null));
        Assert.Equal(TrayMenuModel.ClipboardHeader(null), TrayMenuModel.ClipboardHeader("  "));
        Assert.Equal(withOutcome, TrayMenuModel.ClipboardHeader(TrayMenuModel.FormatClipboardOutcome(Result(added: 2))));
    }

    // ---- the presenter forwards the extra status into the tooltip ---------------------------------------

    private sealed class Harness : IDisposable
    {
        internal readonly IoManualClock Clock = new(Noon);
        internal readonly IoFakeSource Source = new();
        internal readonly IoStatsHub Hub;
        internal readonly IDisposable Attachment;
        internal readonly NativeMenu Menu = new();
        internal readonly TrayStatsPresenter Presenter;
        internal bool Shown, TooltipOn = true, MenuOn = true, Closing, Paused;
        internal int Active;
        internal string? Extra;
        internal string? Tooltip;

        internal Harness(bool shown, bool tooltipOn)
        {
            Shown = shown; TooltipOn = tooltipOn;
            Hub = new IoStatsHub(Source, Clock, new IoStatsOptions { Persist = false, BackgroundIntervalMs = 5000, TrayTooltip = tooltipOn });
            Attachment = Hub.Attach(null, () => new IoActivity(Active, Active > 0 ? 4 : 0, 0));
            Menu.Items.Add(new NativeMenuItem { Header = "Open" });
            Presenter = new TrayStatsPresenter(Hub, Menu, new TrayStatsHost(
                () => TooltipOn, () => MenuOn, () => Shown, () => Closing, () => (Paused, Paused ? 0 : Active),
                tip => Tooltip = tip, () => { }, action => action(), () => Extra), useStatisticsShortcut: false, time: Clock);
            Menu.Items.Add(new NativeMenuItem { Header = "Pause" });
        }

        public void Dispose() { Presenter.Dispose(); Attachment.Dispose(); Hub.Dispose(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheExtraStatusAppearsInTheTooltipWhateverTheStatisticsSetting(bool tooltipOn)
    {
        using Harness h = new(shown: false, tooltipOn: tooltipOn);
        h.Presenter.Refresh();
        h.Extra = "Clipboard: 2 added";
        h.Presenter.Refresh(force: true);
        Assert.EndsWith(" · Clipboard: 2 added", h.Tooltip!);
        Assert.StartsWith("MeowChan", h.Tooltip!);

        h.Extra = null;
        h.Presenter.Refresh(force: true);
        Assert.NotNull(h.Tooltip);
        Assert.DoesNotContain("Clipboard", h.Tooltip);
    }

    // ---- every bundled pack carries the tray result text ------------------------------------------------

    [Theory]
    [InlineData("en", "Clipboard: X")]
    [InlineData("de", "Zwischenablage: X")]
    public void TheBuiltInLanguagesFormatTheTrayClipboardResult(string language, string expected)
    {
        Texts.SetLanguage(language);
        Assert.Equal(expected, Texts.T("tray.clipboardResult", "X"));
    }

    [Theory]
    [MemberData(nameof(BundledLanguagePackCompletenessTests.BundledCodes), MemberType = typeof(BundledLanguagePackCompletenessTests))]
    public void EveryBundledLanguageFormatsTheTrayClipboardResult(string language)
    {
        Texts.SetLanguage(language);
        Assert.NotEqual("tray.clipboardResult", Texts.T("tray.clipboardResult"));
        string formatted = Texts.T("tray.clipboardResult", "X");
        Assert.Contains("X", formatted);
        Assert.DoesNotContain("{0}", formatted);
        // The menu header still starts with the catalog label; only the summary is appended.
        Assert.StartsWith(CommandCatalog.Label("watch.import-clipboard"), TrayMenuModel.ClipboardHeader("X"));
    }
}
