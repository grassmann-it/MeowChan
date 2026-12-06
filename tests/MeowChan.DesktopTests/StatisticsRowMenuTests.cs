using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Stats;

namespace MeowChan.DesktopTests;

/// <summary>The context menu of the statistics source table and the text its copy actions put on the clipboard.</summary>
[Collection("Localization")]
public sealed class StatisticsRowMenuTests : IDisposable
{
    public StatisticsRowMenuTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage("en"); }

    private static StatisticsRow Row(bool total = false) => new(new IoStatsRowText(total ? string.Empty : "boards.4chan.org", total, total ? "Total" : "4chan",
        "1.2 MiB/s", "300 MiB", "1.1 GiB", "5.0 GiB", "280 MiB", "12 MiB", "4,321", "7"), 14);

    [Fact]
    public void ASourceRowOffersCopyRowCopySourceCopyTableAndResetLast()
    {
        ContextMenuModel model = StatisticsRowMenu.Compose("4chan", false, true, () => { }, () => { }, () => { }, () => { }).ToModel();
        Assert.Equal(new[] { "statistics.copy-row", "statistics.copy-source", "statistics.copy-table", "statistics.reset" },
            model.Entries.Select(entry => entry.CommandId));
        Assert.Equal(new[] { "Copy row", "Copy source name", "Copy table (TSV)", "Reset statistics…" },
            model.Entries.Select(entry => entry.Label));
        Assert.Equal(2, model.Sections.Count);
        Assert.Equal(new[] { "statistics.copy-row", "statistics.copy-source", "statistics.copy-table" },
            model.Sections[0].Select(entry => entry.CommandId));
        Assert.Equal("statistics.reset", model.Sections[1].Single().CommandId);
        Assert.All(model.Entries, entry => Assert.True(CommandCatalog.TryGet(entry.CommandId!, out _)));

        CommandDefinition copyTable = CommandCatalog.Get(StatisticsRowMenu.CopyTable);
        Assert.Null(copyTable.Shortcut);
        Assert.Empty(copyTable.DefaultGestures);
        Assert.Equal("clipboard", copyTable.Icon);
        Assert.Contains("statistics-table", copyTable.Contexts);
        Assert.Equal(new[] { "statistics" }, copyTable.ExecutionContexts);
    }

    [Fact]
    public void TheTotalRowOffersCopyRowCopyTableAndReset()
    {
        ContextMenuModel model = StatisticsRowMenu.Compose("Total", true, true, () => { }, () => { }, () => { }, () => { }).ToModel();
        Assert.Equal(new[] { "statistics.copy-row", "statistics.copy-table", "statistics.reset" },
            model.Entries.Select(entry => entry.CommandId));
        Assert.Equal(2, model.Sections.Count);
        Assert.Equal(new[] { "statistics.copy-row", "statistics.copy-table" }, model.Sections[0].Select(entry => entry.CommandId));
        Assert.Equal("statistics.reset", model.Sections[1].Single().CommandId);
    }

    [Fact]
    public void ResetIsListedButUnavailableWhileAResetRunsOrNoHubIsAttached()
    {
        ContextMenuEntry reset = StatisticsRowMenu.Compose("4chan", false, false, () => { }, () => { }, () => { }, () => { }).ToModel().Entries.Last();
        Assert.False(reset.Available);
        Assert.Equal("Currently unavailable for this target.", reset.Reason);
    }

    [Fact]
    public void EachEntryReachesItsOwnAction()
    {
        List<string> log = [];
        foreach (ContextMenuEntry entry in StatisticsRowMenu.Compose("4chan", false, true, () => log.Add("row"), () => log.Add("source"), () => log.Add("table"), () => log.Add("reset")).ToModel().Entries)
            entry.Invoke!();
        Assert.Equal(new[] { "row", "source", "table", "reset" }, log);

        List<string> totalLog = [];
        foreach (ContextMenuEntry entry in StatisticsRowMenu.Compose("Total", true, true, () => totalLog.Add("row"), () => totalLog.Add("source"), () => totalLog.Add("table"), () => totalLog.Add("reset")).ToModel().Entries)
            entry.Invoke!();
        Assert.Equal(new[] { "row", "table", "reset" }, totalLog);
    }

    [Fact]
    public void CopyRowIsTheNameAndOneLabelledLinePerColumnInTheTablesOrder()
    {
        Assert.Equal(string.Join("\n", "4chan", "Network now: 1.2 MiB/s", "Network, session: 300 MiB", "Network, today: 1.1 GiB", "Network, 14 days: 5.0 GiB",
            "Disk written, session: 280 MiB", "Disk read, session: 12 MiB", "Requests, session: 4,321", "Errors, session: 7"), StatisticsRowMenu.RowText(Row(), 14));
        Texts.SetLanguage("de");
        Assert.StartsWith("4chan\nNetz jetzt: ", StatisticsRowMenu.RowText(Row(), 14));
    }

    [Fact]
    public void CopyTableFormatsLocalizedHeaderSourcesAndTotalAsTsv()
    {
        string expectedEn = string.Join("\n",
            string.Join("\t", "Source", "Network now", "Network, session", "Network, today", "Network, 14 days",
                "Disk written, session", "Disk read, session", "Requests, session", "Errors, session"),
            string.Join("\t", "4chan", "1.2 MiB/s", "300 MiB", "1.1 GiB", "5.0 GiB", "280 MiB", "12 MiB", "4,321", "7"),
            string.Join("\t", "Total", "1.2 MiB/s", "300 MiB", "1.1 GiB", "5.0 GiB", "280 MiB", "12 MiB", "4,321", "7"));
        string tsvEn = StatisticsRowMenu.TableText([Row(false), Row(true)], 14);
        Assert.Equal(expectedEn, tsvEn);
        Assert.All(tsvEn.Split('\n'), line => Assert.Equal(9, line.Split('\t').Length));

        string singularHeaderEn = StatisticsRowMenu.TableText([Row(false)], 1).Split('\n')[0];
        Assert.Equal("Network, 1 day", singularHeaderEn.Split('\t')[4]);

        Texts.SetLanguage("de");
        string expectedDe = string.Join("\n",
            string.Join("\t", "Quelle", "Netz jetzt", "Netz, Sitzung", "Netz, heute", "Netz, 14 Tage",
                "Datenträger geschrieben, Sitzung", "Datenträger gelesen, Sitzung", "Anfragen, Sitzung", "Fehler, Sitzung"),
            string.Join("\t", "4chan", "1.2 MiB/s", "300 MiB", "1.1 GiB", "5.0 GiB", "280 MiB", "12 MiB", "4,321", "7"),
            string.Join("\t", "Total", "1.2 MiB/s", "300 MiB", "1.1 GiB", "5.0 GiB", "280 MiB", "12 MiB", "4,321", "7"));
        string tsvDe = StatisticsRowMenu.TableText([Row(false), Row(true)], 14);
        Assert.Equal(expectedDe, tsvDe);
        Assert.All(tsvDe.Split('\n'), line => Assert.Equal(9, line.Split('\t').Length));

        string singularHeaderDe = StatisticsRowMenu.TableText([Row(false)], 1).Split('\n')[0];
        Assert.Equal("Netz, 1 Tag", singularHeaderDe.Split('\t')[4]);

        StatisticsRow dirty = new(new IoStatsRowText("custom", false, "Source\tA\r\nLine\nTwo",
            "1 B/s", "2 B", "3 B", "4 B", "5 B", "6 B", "7", "0"), 14);
        string[] dirtyLines = StatisticsRowMenu.TableText([dirty], 14).Split('\n');
        Assert.Equal(2, dirtyLines.Length);
        string[] dirtyFields = dirtyLines[1].Split('\t');
        Assert.Equal(9, dirtyFields.Length);
        Assert.Equal("Source A Line Two", dirtyFields[0]);

        Assert.Throws<ArgumentNullException>(() => StatisticsRowMenu.TableText(null!, 14));
    }

    [Fact]
    public void CopyTableLabelIsTranslatedInEveryBuiltInAndBundledLanguage()
    {
        foreach (string language in new[] { "en", "de" }.Concat(Texts.BundledPackCodes()))
        {
            Texts.SetLanguage(language);
            Assert.Equal(language, Texts.Language);
            Assert.Empty(Texts.Warnings);
            string label = CommandCatalog.Label(StatisticsRowMenu.CopyTable);
            Assert.Equal(Texts.T("stats.copyTable"), label);
            Assert.False(string.IsNullOrWhiteSpace(label));
            if (language == "de") Assert.Equal("Tabelle kopieren (TSV)", label);
            if (language != "en") Assert.NotEqual("Copy table (TSV)", label);
        }
    }
}
