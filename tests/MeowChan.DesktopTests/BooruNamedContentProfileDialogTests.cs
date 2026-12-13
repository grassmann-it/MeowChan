using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class BooruNamedContentProfileDialogTests
{
    private static T ById<T>(Control root, string id) where T : Control => root.GetVisualDescendants().OfType<T>()
        .First(control => AutomationProperties.GetAutomationId(control) == id);

    private static TextBlock StatusText(BooruNamedContentProfileDialog dialog)
    {
        Border errorHost = Assert.Single(dialog.GetVisualDescendants().OfType<Border>(),
            border => border.Name == DialogFrame.ErrorStripName);
        WorkspaceBanner strip = Assert.IsType<WorkspaceBanner>(errorHost.Child);
        Assert.True(strip.ShowSeverityIcon);
        ScrollViewer scroll = Assert.IsType<ScrollViewer>(strip.Child);
        return Assert.IsType<TextBlock>(scroll.Content);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void SelectProfile(ComboBox picker, Guid id) =>
        picker.SelectedItem = Assert.Single(picker.Items.OfType<BooruNamedContentProfileDialog.Choice>(), choice => choice.Id == id);

    [Fact]
    public void LineSpanFindsExactLineSevenWithCrlfAndBlankLines()
    {
        const string text = "cat\r\n\r\ndog\r\nfox\r\n\r\nbird\r\nbad:tag\r\nwolf";

        BooruContentBlacklist parsed = BooruContentBlacklist.Parse(text);
        Assert.NotNull(parsed.Error);
        Assert.Equal(7, parsed.Error.Line);

        (int Start, int Length)? span = BooruNamedContentProfileDialog.LineSpan(text, parsed.Error.Line);
        Assert.NotNull(span);
        (int start, int length) = span.GetValueOrDefault();
        Assert.Equal(25, start);
        Assert.Equal(7, length);
        Assert.Equal("bad:tag", text.Substring(start, length));
    }

    [Theory]
    [InlineData("one\ntwo\nthree", 1, 0, 3, "one")]
    [InlineData("one\ntwo\nthree", 2, 4, 3, "two")]
    [InlineData("one\ntwo\nthree", 3, 8, 5, "three")]
    [InlineData("one\rtwo\rthree", 1, 0, 3, "one")]
    [InlineData("one\rtwo\rthree", 2, 4, 3, "two")]
    [InlineData("one\rtwo\rthree", 3, 8, 5, "three")]
    [InlineData("a\r\n\r\nb", 2, 3, 0, "")]
    [InlineData("a\r\n\r\nb", 3, 5, 1, "b")]
    [InlineData("a\n\nb", 2, 2, 0, "")]
    [InlineData("\r\n", 1, 0, 0, "")]
    public void LineSpanHandlesLfCrAndEmptyTargetLines(string text, int lineNumber, int expectedStart, int expectedLength, string expectedSlice)
    {
        (int Start, int Length)? span = BooruNamedContentProfileDialog.LineSpan(text, lineNumber);
        Assert.NotNull(span);
        (int start, int length) = span.GetValueOrDefault();
        Assert.Equal(expectedStart, start);
        Assert.Equal(expectedLength, length);
        Assert.Equal(expectedSlice, text.Substring(start, length));
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("", 1)]
    [InlineData("cat", 0)]
    [InlineData("cat", -1)]
    [InlineData("cat", 2)]
    [InlineData("a\r\n", 2)]
    [InlineData("a\n", 2)]
    [InlineData("a\r", 2)]
    [InlineData("one\ntwo\nthree", 4)]
    [InlineData("one\rtwo\rthree", 4)]
    public void LineSpanReturnsNullForOutOfRangeAndTrailingLineBreaks(string? text, int lineNumber)
    {
        Assert.Null(BooruNamedContentProfileDialog.LineSpan(text, lineNumber));
    }

    [Fact]
    public void LineSpanMatchesStringReaderReadLineAcrossMixedLineEndings()
    {
        const string text = "a\r\n\nb\r\r\nc\n\rd\r\n";
        using StringReader reader = new(text);
        int lineNumber = 1;
        while (reader.ReadLine() is string expected)
        {
            (int Start, int Length)? span = BooruNamedContentProfileDialog.LineSpan(text, lineNumber);
            Assert.NotNull(span);
            (int start, int length) = span.GetValueOrDefault();
            Assert.Equal(expected, text.Substring(start, length));
            lineNumber++;
        }
        Assert.Null(BooruNamedContentProfileDialog.LineSpan(text, lineNumber));
    }

    [Fact]
    public void IsGlobalRuleDistinguishesGlobalFromSourceScopedRules()
    {
        Assert.True(BooruNamedContentProfileDialog.IsGlobalRule(new BooruContentRuleLocation(7, null, null)));
        Assert.False(BooruNamedContentProfileDialog.IsGlobalRule(new BooruContentRuleLocation(2, "danbooru", "default")));
        Assert.False(BooruNamedContentProfileDialog.IsGlobalRule(new BooruContentRuleLocation(2, "danbooru", null)));
        Assert.False(BooruNamedContentProfileDialog.IsGlobalRule(new BooruContentRuleLocation(2, null, "default")));
    }

    [Fact]
    public void InvalidGlobalRuleInOtherDraftProfileSwitchesFocusesAndSelectsExactLineSeven() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        BooruContentProfileStore store = new(lease);

        BooruContentProfileSnapshot baseSnapshot = store.SaveAdmitted(
            new BooruContentSettings(BooruPostClaimRating.Sensitive, "cat", []), 0, writer);
        Guid profileBId = Guid.NewGuid();
        BooruNamedContentProfile profileA = Assert.Single(baseSnapshot.Profiles);
        BooruNamedContentProfile profileB = new(
            profileBId,
            "Profile B",
            new BooruContentSettings(BooruPostClaimRating.General, "dog", []));
        BooruContentProfileSnapshot initial = store.SaveProfilesAdmitted(
            new BooruContentProfilesEdit(baseSnapshot, BooruContentProfileStore.DefaultProfileId, [profileA, profileB]), writer);

        BooruNamedContentProfileDialog dialog = new(initial, async edit =>
        {
            await Task.Yield();
            store.SaveProfilesAdmitted(edit, writer);
        });
        dialog.Show();
        dialog.PlatformImpl!.Activated?.Invoke();
        dialog.UpdateLayout();
        try
        {
            ComboBox picker = ById<ComboBox>(dialog, "BooruContentProfilesPicker");
            TextBox blacklist = ById<TextBox>(dialog, "BooruContentProfilesBlacklist");
            Button confirm = ById<Button>(dialog, "BooruContentProfilesSave");
            TextBlock status = StatusText(dialog);

            const string invalidBlacklist = "cat\r\n\r\ndog\r\nfox\r\n\r\nbird\r\nbad:tag\r\nwolf";
            SelectProfile(picker, profileBId);
            blacklist.Text = invalidBlacklist;

            // Switch back to Profile A and edit it validly so partial writes would also be caught.
            SelectProfile(picker, BooruContentProfileStore.DefaultProfileId);
            blacklist.Text = "valid_edit";
            Assert.True(picker.Focus());
            Assert.False(blacklist.IsFocused);
            Assert.Equal(blacklist.SelectionStart, blacklist.SelectionEnd);

            Click(confirm);
            Assert.False(confirm.IsEnabled);
            await BooruTestSupport.WaitAsync(() => confirm.IsEnabled, "the failed save to settle");
            dialog.UpdateLayout();

            Assert.True(dialog.IsVisible);
            Assert.Equal(profileBId, Assert.IsType<BooruNamedContentProfileDialog.Choice>(picker.SelectedItem).Id);
            Assert.Equal(invalidBlacklist, blacklist.Text);
            Assert.True(status.IsVisible);
            Assert.Equal(Texts.T("booru.content.invalidRule", 7), status.Text);
            Assert.True(blacklist.IsFocused);

            int selectionStart = Math.Min(blacklist.SelectionStart, blacklist.SelectionEnd);
            int selectionEnd = Math.Max(blacklist.SelectionStart, blacklist.SelectionEnd);
            Assert.Equal(25, selectionStart);
            Assert.Equal(32, selectionEnd);
            Assert.InRange(blacklist.CaretIndex, 25, 32);
            Assert.Equal("bad:tag", blacklist.Text![selectionStart..selectionEnd]);
            Assert.Equal("bad:tag", blacklist.SelectedText);

            BooruContentProfileSnapshot stored = store.Load();
            Assert.Equal(initial.Revision, stored.Revision);
            Assert.Equal(initial.ActiveProfileId, stored.ActiveProfileId);
            Assert.Equal(2, stored.Profiles.Count);
            Assert.Equal("cat", stored.Profiles.Single(item => item.Id == BooruContentProfileStore.DefaultProfileId).Settings.GlobalBlacklist);
            Assert.Equal("dog", stored.Profiles.Single(item => item.Id == profileBId).Settings.GlobalBlacklist);
        }
        finally { if (dialog.IsVisible) dialog.Close(false); }
    });

    [Fact]
    public void InvalidGlobalRuleInActiveProfileFocusesAndSelectsExactLine() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        BooruContentProfileStore store = new(lease);

        BooruContentProfileSnapshot initial = store.SaveAdmitted(
            new BooruContentSettings(BooruPostClaimRating.Sensitive, "cat", []), 0, writer);

        BooruNamedContentProfileDialog dialog = new(initial, async edit =>
        {
            await Task.Yield();
            store.SaveProfilesAdmitted(edit, writer);
        });
        dialog.Show();
        dialog.PlatformImpl!.Activated?.Invoke();
        dialog.UpdateLayout();
        try
        {
            ComboBox picker = ById<ComboBox>(dialog, "BooruContentProfilesPicker");
            TextBox blacklist = ById<TextBox>(dialog, "BooruContentProfilesBlacklist");
            Button confirm = ById<Button>(dialog, "BooruContentProfilesSave");
            TextBlock status = StatusText(dialog);

            const string invalidBlacklist = "cat\n\nbad:tag";
            blacklist.Text = invalidBlacklist;
            Assert.True(picker.Focus());
            Assert.False(blacklist.IsFocused);

            Click(confirm);
            Assert.False(confirm.IsEnabled);
            await BooruTestSupport.WaitAsync(() => confirm.IsEnabled, "the failed save to settle");
            dialog.UpdateLayout();

            Assert.True(dialog.IsVisible);
            Assert.True(status.IsVisible);
            Assert.Equal(Texts.T("booru.content.invalidRule", 3), status.Text);
            Assert.True(blacklist.IsFocused);

            int selectionStart = Math.Min(blacklist.SelectionStart, blacklist.SelectionEnd);
            int selectionEnd = Math.Max(blacklist.SelectionStart, blacklist.SelectionEnd);
            Assert.Equal(5, selectionStart);
            Assert.Equal(12, selectionEnd);
            Assert.InRange(blacklist.CaretIndex, 5, 12);
            Assert.Equal("bad:tag", blacklist.Text![selectionStart..selectionEnd]);
            Assert.Equal("bad:tag", blacklist.SelectedText);

            BooruContentProfileSnapshot stored = store.Load();
            Assert.Equal(initial.Revision, stored.Revision);
            Assert.Equal("cat", stored.Settings.GlobalBlacklist);
        }
        finally { if (dialog.IsVisible) dialog.Close(false); }
    });

    [Fact]
    public void InvalidSourceScopedRuleShowsStatusWithoutSelectingGlobalBlacklistLine() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory profile = new();
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        lease.Admission.CompleteStartup();
        using ProfileAdmissionToken writer = lease.Admission.EnterOrdinaryWriter();
        BooruContentProfileStore store = new(lease);

        BooruContentProfileSnapshot baseSnapshot = store.SaveAdmitted(
            new BooruContentSettings(BooruPostClaimRating.Sensitive, "cat", []), 0, writer);
        Guid profileBId = Guid.NewGuid();
        BooruNamedContentProfile profileA = Assert.Single(baseSnapshot.Profiles);
        BooruNamedContentProfile profileB = new(
            profileBId,
            "SourceScoped",
            new BooruContentSettings(
                BooruPostClaimRating.General,
                "alpha\r\nbeta\r\ngamma",
                [new BooruContentSourceBlacklist("danbooru", "default", "safe_tag")]));
        BooruContentProfileSnapshot initial = store.SaveProfilesAdmitted(
            new BooruContentProfilesEdit(baseSnapshot, BooruContentProfileStore.DefaultProfileId, [profileA, profileB]), writer);

        BooruNamedContentProfile profileBWithInvalidSource = profileB with
        {
            Settings = profileB.Settings with
            {
                SourceBlacklists = [new BooruContentSourceBlacklist("danbooru", "default", "good_tag\r\nbad:source_rule")]
            }
        };
        BooruContentProfileSnapshot dialogSnapshot = initial with
        {
            Profiles = [profileA, profileBWithInvalidSource]
        };

        BooruNamedContentProfileDialog dialog = new(dialogSnapshot, async edit =>
        {
            await Task.Yield();
            store.SaveProfilesAdmitted(edit, writer);
        });
        dialog.Show();
        dialog.PlatformImpl!.Activated?.Invoke();
        dialog.UpdateLayout();
        try
        {
            ComboBox picker = ById<ComboBox>(dialog, "BooruContentProfilesPicker");
            TextBox blacklist = ById<TextBox>(dialog, "BooruContentProfilesBlacklist");
            Button confirm = ById<Button>(dialog, "BooruContentProfilesSave");
            TextBlock status = StatusText(dialog);

            blacklist.Text = "unsaved_change";
            Assert.True(picker.Focus());
            Assert.False(blacklist.IsFocused);

            Click(confirm);
            Assert.False(confirm.IsEnabled);
            await BooruTestSupport.WaitAsync(() => confirm.IsEnabled, "the failed source-scoped save to settle");
            dialog.UpdateLayout();

            Assert.True(dialog.IsVisible);
            Assert.Equal(profileBId, Assert.IsType<BooruNamedContentProfileDialog.Choice>(picker.SelectedItem).Id);
            Assert.Equal("alpha\r\nbeta\r\ngamma", blacklist.Text);
            Assert.True(status.IsVisible);
            Assert.Equal(Texts.T("booru.content.invalidRule", 2), status.Text);
            Assert.False(blacklist.IsFocused);
            Assert.Equal(blacklist.SelectionStart, blacklist.SelectionEnd);
            Assert.Equal(string.Empty, blacklist.SelectedText);

            BooruContentProfileSnapshot stored = store.Load();
            Assert.Equal(initial.Revision, stored.Revision);
            Assert.Equal(initial.ActiveProfileId, stored.ActiveProfileId);
            Assert.Equal("cat", stored.Profiles.Single(item => item.Id == BooruContentProfileStore.DefaultProfileId).Settings.GlobalBlacklist);
            Assert.Equal("safe_tag", Assert.Single(stored.Profiles.Single(item => item.Id == profileBId).Settings.SourceBlacklists).Blacklist);
        }
        finally { if (dialog.IsVisible) dialog.Close(false); }
    });
}
