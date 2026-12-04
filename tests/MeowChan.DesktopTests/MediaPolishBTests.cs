using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaPolishBTests : IDisposable
{
    public MediaPolishBTests() => Reset();
    public void Dispose() => Reset();

    private static void Reset()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public static TheoryData<string> AllLanguages()
    {
        Texts.Initialize();
        TheoryData<string> data = new();
        foreach (string code in new[] { "en", "de" }.Concat(Texts.BundledPackCodes())) data.Add(code);
        return data;
    }

    [Fact]
    public void SoundAndColorLabelDefaultsMatchPlanInEnglishAndGerman()
    {
        Assert.Equal("Any", Texts.T("media.filter.anySound"));
        Assert.Equal("Any label", Texts.T("media.filter.anyLabel"));

        Texts.SetLanguage("de");
        Assert.Equal("Egal", Texts.T("media.filter.anySound"));
        Assert.Equal("Alle Farblabels", Texts.T("media.filter.anyLabel"));
    }

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public void SoundFilterDefaultDoesNotRepeatFieldNameInAnyLanguage(string code)
    {
        Texts.SetLanguage(code);
        string sound = Texts.T("media.filter.anySound");
        string label = Texts.T("media.filter.anyLabel");

        Assert.False(string.IsNullOrWhiteSpace(sound));
        Assert.DoesNotContain(":", sound, StringComparison.Ordinal);
        Assert.DoesNotContain("：", sound, StringComparison.Ordinal);
        Assert.False(string.IsNullOrWhiteSpace(label));
        if (code != "en")
        {
            Assert.NotEqual("Any", sound);
            Assert.NotEqual("Any label", label);
        }
    }

    [Fact]
    public void TaggableMatchesUsesConciseFormInEnglishAndGerman()
    {
        Assert.Equal("Taggable: 4 of 4", Texts.T("media.matches.taggable", 4, 4));
        Texts.SetLanguage("de");
        Assert.Equal("Taggbar: 4 von 4", Texts.T("media.matches.taggable", 4, 4));
    }

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public void TaggableMatchesFormatsBothCountsInEveryLanguage(string code)
    {
        Texts.SetLanguage(code);
        string text = Texts.T("media.matches.taggable", "3", "5");
        Assert.Contains("3", text, StringComparison.Ordinal);
        Assert.Contains("5", text, StringComparison.Ordinal);
        if (code != "en") Assert.NotEqual("Taggable: 3 of 5", text);
    }

    [Fact]
    public void QuickTagMoreButtonNamesSuggestionsInEnglishAndGerman()
    {
        Assert.Equal("More suggestions…", Texts.T("tags.quick.more"));
        Texts.SetLanguage("de");
        Assert.Equal("Weitere Vorschläge…", Texts.T("tags.quick.more"));
    }

    [Theory]
    [MemberData(nameof(AllLanguages))]
    public void QuickTagMoreButtonEndsWithEllipsisInEveryLanguage(string code)
    {
        Texts.SetLanguage(code);
        string text = Texts.T("tags.quick.more");
        Assert.EndsWith("…", text, StringComparison.Ordinal);
        Assert.DoesNotContain(" …", text, StringComparison.Ordinal);
        if (code != "en") Assert.NotEqual("More suggestions…", text);
    }

    [Fact]
    public void DefaultImportBatchNameUsesDisplayTimeInActiveAppLanguage()
    {
        DateTimeOffset instant = new(2026, 12, 4, 14, 55, 0, TimeSpan.Zero);

        Texts.SetLanguage("en");
        string english = ManualImportSession.DefaultBatchName(instant);
        Assert.Equal(Texts.T("import.batch.default", DisplayTime.Exact(instant)), english);
        Assert.DoesNotContain("2026-12-04", english, StringComparison.Ordinal);

        Texts.SetLanguage("de");
        string german = ManualImportSession.DefaultBatchName(instant);
        Assert.Equal(Texts.T("import.batch.default", DisplayTime.Exact(instant)), german);
        Assert.NotEqual(english, german);
    }

    private static string Source(string relative, [System.Runtime.CompilerServices.CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", relative)));

    [Fact]
    public void MediaPanelSourceFactsFormatPostedAtWithDisplayTimeExact()
    {
        string panelSource = Source("Desktop/Views/Media/MediaPage.Panel.cs");
        Assert.Contains("DisplayTime.Exact(posted)", panelSource, StringComparison.Ordinal);
        Assert.DoesNotContain("entry.PostedAt?.ToString(\"g\"", panelSource, StringComparison.Ordinal);
    }

    [Fact]
    public void ManagedMediaDialogFormatsTabCountsOnlyWhenLoadedAndUsesBinarySizeUnits()
    {
        Texts.SetLanguage("en");
        Assert.Equal("Managed images", ManagedMediaDialog.TabHeader("Managed images", null));
        Assert.Equal("Managed images (0)", ManagedMediaDialog.TabHeader("Managed images", 0));
        Assert.Equal("Trash (1,200)", ManagedMediaDialog.TabHeader("Trash", 1200));
        Assert.Equal("512 B", ManagedMediaDialog.FormatSize(512));
        Assert.Equal("1.5 KiB", ManagedMediaDialog.FormatSize(1536));
        Assert.Equal("2.5 MiB", ManagedMediaDialog.FormatSize(2_621_440));

        Texts.SetLanguage("de");
        Assert.Equal("Papierkorb (1.200)", ManagedMediaDialog.TabHeader("Papierkorb", 1200));
        Assert.Equal("1,5 KiB", ManagedMediaDialog.FormatSize(1536));
    }

    [Fact]
    public void TaggingSelectionClearTooltipUsesPlatformFormattedEscapeKey()
    {
        Texts.SetLanguage("en");
        Assert.Equal("Clear selection · Escape", TaggingPage.ClearSelectionTooltip(ShortcutPlatform.Linux));
        Assert.Equal("Clear selection · ⎋", TaggingPage.ClearSelectionTooltip(ShortcutPlatform.MacOS));

        Texts.SetLanguage("fr");
        Assert.Equal(Texts.T("media.selection.clear") + " · Échap", TaggingPage.ClearSelectionTooltip(ShortcutPlatform.Linux));
        Assert.Equal(Texts.T("media.selection.clear") + " · ⎋", TaggingPage.ClearSelectionTooltip(ShortcutPlatform.MacOS));
    }
}

[Collection("Avalonia global state")]
public sealed class MediaPolishBUiTests
{
    [Fact]
    public void CollectionsToolbarActionUsesEllipsisWhileDialogTitleStaysPlain() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        MediaPage page = new(_ => throw new InvalidOperationException("No archive data needed."));
        Window window = new() { Content = page };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Button collections = Assert.Single(page.GetVisualDescendants().OfType<Button>(),
                button => button.Name == "MediaCollections");
            Assert.Equal("Collections…", collections.Content);
            Assert.Equal("Collections…", AutomationProperties.GetName(collections));
            Assert.Null(ToolTip.GetTip(collections));
            Assert.Equal("Collections", Texts.T("media.collections.title"));
        }
        finally
        {
            window.Close();
            page.EndLifetime();
        }
    });

    [Fact]
    public void MediaSelectionTagDialogMakesAddPrimaryOnlyWhileInputHasText() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        Texts.SetLanguage("en");
        using TempDirectory temp = new();
        using ProfileLease lease = ProfileLease.Acquire(temp.Path);
        PrivateTagStore store = new(temp.Path, lease);
        DateTimeOffset day = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        MediaLibraryEntry entry = new(new ResourceId("s", "b", "a"), "Ta", 1, day, day, "1", 1, null, 0,
            "att-v1:" + new string('a', 64), "/dir/a", "asset-a", new string('a', 64), 1, "m1", "original", "fa.png",
            SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
        IReadOnlyList<MediaLibraryTile> tiles = MediaLibraryGrouping.Build([entry], [entry], MediaLibrarySort.ByThread, includeMissing: true);
        MediaSelectionTagSession session = new(MediaLibraryTagging.Candidates(tiles),
            () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
            (name, subjects, revision, token) => Task.FromResult(store.DefineAndSetMediaSubjects(name, subjects.ToArray(), revision, token)),
            (tag, subjects, assigned, revision, token) => Task.FromResult(store.SetMediaSubjects(tag, subjects.ToArray(), assigned, revision, token)));
        using MediaSelectionTagDialog dialog = new(session, 1);
        try
        {
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.AddButton.Classes.Contains("primary"));

            dialog.Input.Text = "   ";
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.AddButton.Classes.Contains("primary"));

            dialog.Input.Text = "landscape";
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.AddButton.Classes.Contains("primary"));

            session.ChooseAll(false);
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.AddButton.IsEnabled);
            Assert.False(dialog.AddButton.Classes.Contains("primary"));

            session.ChooseAll(true);
            Dispatcher.UIThread.RunJobs();
            Assert.True(dialog.AddButton.IsEnabled);
            Assert.True(dialog.AddButton.Classes.Contains("primary"));

            dialog.Input.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.AddButton.Classes.Contains("primary"));
        }
        finally
        {
            dialog.Close();
        }
    });
}
