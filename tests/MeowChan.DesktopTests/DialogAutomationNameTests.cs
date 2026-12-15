using System.Runtime.CompilerServices;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

/// <summary>
/// UI catalog C10: accessible names in the six dialogs that had at most two (StartupErrorWindow, ShortcutsWindow,
/// ExperimentalActivationDialog, InterruptedTransfersDialog, MediaOccurrencesWindow, MediaConflictsDialog). A Window needs a
/// platform backend. The occurrence names are checked on a window using the headless platform. Live status lines keep
/// their live setting and the name of their own text.
/// </summary>
[Collection("Localization")]
public sealed class DialogAutomationNameTests : IDisposable
{
    private readonly string _language = Texts.Language;
    public DialogAutomationNameTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() { Texts.Initialize(); Texts.SetLanguage(_language); }

    [Fact]
    public void TheStartupErrorNamesItsFailureRegionAfterTheTitleAndItsExitButton()
    {
        string source = Source("Desktop/StartupErrorWindow.cs");
        int apply = source.IndexOf("private void ApplyTexts()", StringComparison.Ordinal);
        Assert.True(apply > 0);
        string texts = source[apply..];
        Assert.Contains("AutomationProperties.SetName(_errorPanel, Title);", texts);
        Assert.Contains("AutomationProperties.SetName(_exitButton, Texts.T(\"action.exit\"));", texts);
        // The failure text itself is not renamed: a screen reader reads the message.
        Assert.DoesNotContain("SetName(detail", source);
        Assert.Contains("DialogWindow.Configure(this, DialogSize.S, modal: false);", source);
    }

    [Fact]
    public void TheShortcutsWindowBodyCarriesTheTitleAndRefreshesItWithTheLanguage()
    {
        string source = Source("Desktop/Views/Shortcuts/ShortcutsWindow.cs");
        Assert.Contains("AutomationProperties.SetName(Editor, Title);", source);
        Assert.Contains("private void OnLanguageChanged(object? sender, EventArgs e) => ApplyTexts();", source);
        Assert.True(source.IndexOf("ApplyTexts();", StringComparison.Ordinal) < source.IndexOf("DialogWindow.Frame(", StringComparison.Ordinal));
    }

    [Fact]
    public void TheActivationDialogNamesCancelAndConfirmAfterTheirVisibleWordsAndKeepsItsLiveRegions()
    {
        string code = Source("Desktop/Views/Admission/ExperimentalActivationDialog.axaml.cs");
        Assert.Contains("AutomationProperties.SetName(C<Button>(\"ActivationCancel\"), cancel);", code);
        Assert.Contains("AutomationProperties.SetName(C<Button>(\"ActivationConfirm\"), confirm);", code);
        Assert.DoesNotContain("SetName(C<TextBlock>(\"ActivationStatus\")", code);
        string xaml = Source("Desktop/Views/Admission/ExperimentalActivationDialog.axaml");
        Assert.Matches("x:Name=\"ActivationStatus\"[^>]*AutomationProperties.LiveSetting=\"Assertive\"", xaml);
        Assert.Contains("AutomationProperties.LiveSetting=\"Polite\"", xaml);
    }

    [Fact]
    public void InterruptedTransfersNameTheListItsEntriesAndBothActions()
    {
        string source = Source("Desktop/Views/Archive/InterruptedTransfersDialog.cs");
        foreach (string wiring in new[]
        {
            "AutomationProperties.SetName(_discard, (string)_discard.Content);",
            "AutomationProperties.SetName(_keep, (string)_keep.Content);",
            "AutomationProperties.SetName(_cancelConfirm, (string)_cancelConfirm.Content);",
            "AutomationProperties.SetName(_confirmDiscard, (string)_confirmDiscard.Content);",
            "AutomationProperties.SetName(_rows, Texts.T(\"transfer.interrupted.list\"));",
            "AutomationProperties.SetName(row, row.Text);",
            "AutomationProperties.SetLiveSetting(_confirmText, AutomationLiveSetting.Polite);",
        })
            Assert.Contains(wiring, source);
        // The polite confirmation text keeps the name of its own text.
        Assert.DoesNotContain("SetName(_confirmText", source);
        // Names are set where the words are rendered, so a language change renames every action and confirmation control.
        int render = source.IndexOf("private void Render()", StringComparison.Ordinal);
        Assert.True(render > 0);
        foreach (string target in new[]
        {
            "SetName(_discard",
            "SetName(_keep",
            "SetName(_cancelConfirm",
            "SetName(_confirmDiscard",
            "SetName(_rows",
            "SetName(row"
        })
            Assert.True(source.IndexOf(target, StringComparison.Ordinal) > render, target);
        Assert.Equal("Interrupted operations", Texts.T("transfer.interrupted.list"));
        Texts.SetLanguage("de");
        Assert.Equal("Unterbrochene Operationen", Texts.T("transfer.interrupted.list"));
    }

    [Fact]
    public void EveryBundledPackTranslatesTheNewListName()
    {
        foreach (string code in Texts.BundledPackCodes())
        {
            Texts.SetLanguage(code);
            Assert.NotEqual("Interrupted operations", Texts.T("transfer.interrupted.list"));
        }
    }

    [Fact]
    public void OccurrenceListRowAndShowActionNamesFollowTheLanguage() => BooruComponentDispatcher.Run(() =>
    {
        Assert.Equal("Show in thread", MediaOccurrencesWindow.ShowName("Show in thread", null));
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaLibraryEntry entry = new(new("4chan", "b", "123"), "Cats", 1, DateTimeOffset.UnixEpoch, null,
            null, null, null, null, null, null, null, null, null, "42", "original", "cat.png", SavedMediaKind.Image,
            MediaLibraryPresence.Present, Unassigned: true, Historical: false);
        MediaOccurrencesWindow window = new(new MediaLibraryTile(entry, [entry]), _ => "cat, pet", _ => true, _ => { });
        window.Show();
        try
        {
            window.UpdateLayout();
            StackPanel row = Assert.Single(window.GetVisualDescendants().OfType<StackPanel>(), panel => panel.Name == "MediaOccurrence");
            Border card = Assert.IsType<Border>(row.GetVisualParent());
            StackPanel rows = Assert.IsType<StackPanel>(card.GetVisualParent());
            Button show = Assert.Single(row.Children.OfType<Button>());
            AutomationPeer listPeer = ControlAutomationPeer.CreatePeerForElement(rows);
            AutomationPeer rowPeer = ControlAutomationPeer.CreatePeerForElement(row);
            AutomationPeer showPeer = ControlAutomationPeer.CreatePeerForElement(show);

            AssertNames("Occurrences: cat.png", "No post", "Show in thread");
            Texts.SetLanguage("de");
            BooruComponentDispatcher.WaitUntil(() => window.Title == "Fundstellen: cat.png", "the occurrence window to relocalize");
            AssertNames("Fundstellen: cat.png", "Ohne Post", "Im Thread anzeigen");

            void AssertNames(string title, string postStatus, string action)
            {
                const string location = "/b/ (4chan) · Cats";
                Assert.Equal(title, window.Title);
                Assert.Equal(title, listPeer.GetName());
                Assert.Equal(string.Join(Environment.NewLine, location, "cat.png · " + postStatus, "cat, pet"), rowPeer.GetName());
                Assert.Equal(action + ", " + location, showPeer.GetName());
            }
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ConflictRowActionsSayWhichAlternativeTheyDecideAndTheFooterActionsFollowTheirWords()
    {
        MediaConflictRow row = new("id", new("4chan", "g", "100"), new string('d', 64), "0123456789abcdef" + new string('c', 48),
            10, 20, MediaConflictUserStatus.Open);
        Assert.Equal("Keep active, 4chan /g/ 100", MediaConflictsDialog.SelectedActionName("Keep active", row));
        Assert.Equal("Keep active", MediaConflictsDialog.SelectedActionName("Keep active", null));
        Assert.DoesNotContain("0123456789ab", MediaConflictsDialog.RowSummary(row), StringComparison.Ordinal);
        string source = Source("Desktop/Views/Archive/MediaConflictsDialog.cs");
        foreach (string wiring in new[]
        {
            "AutomationProperties.SetName(action, SelectedActionName((string)action.Content!, row));",
            "foreach (Button action in new[] { _discard, _promote, _keep })",
            "AutomationProperties.SetName(_reclaim, (string)_reclaim.Content);",
            "AutomationProperties.SetName(_close, (string)_close.Content);",
            "AutomationProperties.SetName(_more, (string)_more.Content);",
            "AutomationProperties.SetName(_rows, _listTitle.Text);",
            "AutomationProperties.SetName(text, text.Text);",
            "AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);",
        })
            Assert.Contains(wiring, source);
        // The polite status line keeps the name of its own text.
        Assert.DoesNotContain("SetName(_status", source);
    }

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path)));
}
