using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

/// <summary>R15 modal design pass, group C: Tag manager, collections, bookmarks, reader groups, saved searches, ratings, persons and tagging dialogs.</summary>
[Collection("Avalonia global state")]
public sealed class ModalsGroupCTagsCollectionsTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    [Fact]
    public void TagManagerDialogUsesLStepFillBodyMasterDetailAndSectionCards() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            PrivateTagStore store = new(temp.Path, lease);
            TagId cat = store.Define("cat").Tag;
            store.Define("/cat/");
            store.AddAlias(cat, "kitten");
            TagManagerSession session = new(
                () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
                (id, name, revision, token) => Task.FromResult(store.Rename(id, name, revision, token)),
                (id, revision, token) => Task.FromResult(store.Delete(id, revision, token)),
                merge: new TagMergeCommands(
                    (target, merged, revision, token) => Task.FromResult(store.Merge(target, merged, revision, token)),
                    (undo, token) => Task.FromResult(store.UndoMerge(undo, token)),
                    (tag, name, revision, token) => Task.FromResult(store.AddAlias(tag, name, revision, token)),
                    (name, revision, token) => Task.FromResult(store.RemoveAlias(name, revision, token))));

            TagManagerDialog dialog = new(session);
            try
            {
                dialog.Show();
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                Assert.Equal(WorkspaceMetrics.DialogPreferredSize(DialogSize.L).Width, dialog.Width);
                Assert.Equal(WorkspaceMetrics.DialogPreferredSize(DialogSize.L).Height, dialog.Height);

                ScrollViewer frameBody = dialog.GetVisualDescendants().OfType<ScrollViewer>()
                    .Single(scroll => scroll.Name == DialogFrame.BodyName);
                Assert.Equal(ScrollBarVisibility.Disabled, frameBody.VerticalScrollBarVisibility);
                Assert.True(double.IsPositiveInfinity(dialog.List.MaxHeight));

                Border header = dialog.GetVisualDescendants().OfType<Border>()
                    .Single(border => border.Name == DialogFrame.HeaderName);
                TextBlock intro = Assert.Single(header.GetVisualDescendants().OfType<TextBlock>());
                Assert.Contains("dialog-subtitle", intro.Classes);

                Assert.Contains("danger", dialog.DeleteButton.Classes);
                Assert.Null(IconButtons.KeyOf(dialog.DeleteButton));
                Assert.Contains("primary", dialog.MergeConfirmButton.Classes);

                Border confirmBanner = Assert.IsType<Border>(dialog.ConfirmPanel.Parent);
                Assert.Contains("workspace-warning", confirmBanner.Classes);
                Assert.Contains("dialog-banner", confirmBanner.Classes);

                foreach (StackPanel section in new[] { dialog.MergePanel, dialog.AliasPanel, dialog.DuplicatePanel })
                {
                    Border card = Assert.Single(section.GetLogicalAncestors().OfType<Border>(), border => border.Classes.Contains("dialog-section-card"));
                    Assert.NotNull(card);
                }
            }
            finally { dialog.Close(); }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    [Fact]
    public void MediaTagDialogsShareHeaderHierarchyPlusIconPrimaryEmphasisAndDialogBody() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            PrivateTagStore store = new(temp.Path, lease);
            DateTimeOffset day = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
            MediaLibraryEntry entry = new(new ResourceId("s", "b", "a"), "Ta", 1, day, day, "1", 1, null, 0,
                "att-v1:" + new string('a', 64), "/dir/a", "asset-a", new string('a', 64), 1, "m1", "original", "fa.png",
                SavedMediaKind.Image, MediaLibraryPresence.Present, false, false);
            PrivateMediaTagTarget target = MediaLibraryFilterEngine.TagTarget(entry)!;

            MediaTagSession singleSession = new(new MediaTagSubject.Bound(target),
                () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
                (name, on, token) => Task.FromResult(store.DefineAndSetMediaSubjects(name, [on], null, token)),
                (tag, on, assigned, token) => Task.FromResult(store.SetMediaSubjects(tag, [on], assigned, null, token)));
            using (MediaTagDialog single = new(singleSession, "fa.png"))
            {
                try
                {
                    single.Show();
                    Dispatcher.UIThread.RunJobs();
                    AssertMediaTagDialogChrome(single, single.AddButton, single.Input);
                }
                finally { single.Close(); }
            }

            IReadOnlyList<MediaLibraryTile> tiles = MediaLibraryGrouping.Build([entry], [entry], MediaLibrarySort.ByThread, includeMissing: true);
            MediaSelectionTagSession selectionSession = new(MediaLibraryTagging.Candidates(tiles),
                () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
                (name, subjects, revision, token) => Task.FromResult(store.DefineAndSetMediaSubjects(name, subjects.ToArray(), revision, token)),
                (tag, subjects, assigned, revision, token) => Task.FromResult(store.SetMediaSubjects(tag, subjects.ToArray(), assigned, revision, token)));
            using (MediaSelectionTagDialog selection = new(selectionSession, 1))
            {
                try
                {
                    selection.Show();
                    Dispatcher.UIThread.RunJobs();
                    AssertMediaTagDialogChrome(selection, selection.AddButton, selection.Input);
                }
                finally { selection.Close(); }
            }
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }

        static void AssertMediaTagDialogChrome(Window dialog, Button add, IdentitySuggestionBox input)
        {
            Border header = dialog.GetVisualDescendants().OfType<Border>().Single(border => border.Name == DialogFrame.HeaderName);
            TextBlock[] headerTexts = header.GetVisualDescendants().OfType<TextBlock>().ToArray();
            Assert.Equal(2, headerTexts.Length);
            Assert.Contains("section-title", headerTexts[0].Classes);
            Assert.Contains("workspace-meta", headerTexts[1].Classes);

            ScrollViewer frameBody = dialog.GetVisualDescendants().OfType<ScrollViewer>().Single(scroll => scroll.Name == DialogFrame.BodyName);
            Border bodyHost = Assert.IsType<Border>(frameBody.Content);
            Assert.Contains("workspace-dialog-body", bodyHost.Classes);

            Assert.Equal("plus", IconButtons.KeyOf(add));
            Assert.DoesNotContain("primary", add.Classes);
            input.Text = "landscape";
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("primary", add.Classes);
            input.Text = string.Empty;
            Dispatcher.UIThread.RunJobs();
            Assert.DoesNotContain("primary", add.Classes);
        }
    });

    [Fact]
    public void PostBookmarksReaderGroupsAndSavedSearchesFollowDialogFrameAndTypographyContracts()
    {
        XDocument bookmarks = XDocument.Load(Source("Desktop/Views/Collections/PostBookmarksDialog.axaml"));
        Assert.Equal("dialog-subtitle", (string?)Named(bookmarks, "Intro").Attribute("Classes"));
        Assert.Equal("workspace-field-label", (string?)Named(bookmarks, "NoteLabel").Attribute("Classes"));
        Assert.Equal("Disabled", (string?)Named(bookmarks, "DialogFrameBody").Attribute("VerticalScrollBarVisibility"));
        Assert.Null(Named(bookmarks, "Bookmarks").Attribute("MaxHeight"));
        Assert.Equal("72", (string?)Named(bookmarks, "Note").Attribute("MinHeight"));
        string bookmarksCode = File.ReadAllText(Source("Desktop/Views/Collections/PostBookmarksDialog.axaml.cs"));
        Assert.DoesNotContain("WithText(B(\"Remove\")", bookmarksCode);
        Assert.Contains("DialogPrompt.ConfirmAsync(", bookmarksCode);

        XDocument groups = XDocument.Load(Source("Desktop/Views/Collections/ReaderGroupsDialog.axaml"));
        Assert.DoesNotContain(groups.Descendants(), element => (string?)element.Attribute(X + "Name") == "DialogFrameHeader");
        Assert.NotNull(Named(groups, "DialogFrameErrorStrip"));
        Assert.NotNull(Named(groups, "DialogFrameBody"));
        Assert.Equal("DialogFrameFooter", (string?)Named(groups, "GroupMessage").Parent!.Attribute(X + "Name"));
        Assert.Equal("workspace-meta", (string?)Named(groups, "GroupMessage").Attribute("Classes"));
        Assert.Equal("inline-title-edit", (string?)Named(groups, "GroupName").Attribute("Classes"));
        foreach (string label in new[] { "GroupMembersLabel", "GroupSearchLabel" })
            Assert.Equal("workspace-field-label", (string?)Named(groups, label).Attribute("Classes"));
        XElement memberList = Named(groups, "GroupMembers"), candidates = Named(groups, "GroupCandidates");
        Assert.Null(memberList.Attribute("Height"));
        Assert.Null(candidates.Attribute("Height"));
        Assert.Equal("GroupMembersHost", (string?)memberList.Parent!.Attribute(X + "Name"));
        Assert.Equal("Auto,Auto,Auto,Auto,*", (string?)candidates.Parent!.Attribute("RowDefinitions"));
        Assert.Equal("2", (string?)candidates.Parent!.Attribute("CappedRow"));
        XDocument styles = XDocument.Load(Source("Desktop/WorkspaceStyles.axaml"));
        XElement listMinimum = styles.Descendants().Single(element =>
            (string?)element.Attribute("Selector") == "ListBox#GroupCandidates");
        Assert.Contains(listMinimum.Elements(), setter =>
            (string?)setter.Attribute("Property") == "MinHeight" && (string?)setter.Attribute("Value") == "96");
        Assert.DoesNotContain(styles.Descendants(), element =>
            ((string?)element.Attribute("Selector") ?? string.Empty).Contains("Grid#GroupMembersHost", StringComparison.Ordinal));

        XDocument searches = XDocument.Load(Source("Desktop/Views/Collections/SavedArchiveSearchesDialog.axaml"));
        Assert.Equal("dialog-subtitle", (string?)Named(searches, "SavedSearchHint").Attribute("Classes"));
        Assert.Equal("workspace-field-label", (string?)Named(searches, "SavedSearchNameLabel").Attribute("Classes"));
        Assert.Equal(searches.Root!.Name.Namespace + "Border", Named(searches, "DialogFrameBody").Name);
        Assert.Equal("True", (string?)Named(searches, "DialogFrameBody").Attribute("ClipToBounds"));
        Assert.Equal("Auto", (string?)Named(searches, "SavedSearchSelection").Attribute("VerticalScrollBarVisibility"));
        Assert.Null(Named(searches, "SavedSearchList").Attribute("MaxHeight"));
        XElement listActions = Named(searches, "SavedSearchListActions");
        XElement footer = Named(searches, "DialogFrameFooter");
        foreach (string action in new[] { "SavedSearchCreate", "SavedSearchRename", "SavedSearchReplace", "SavedSearchDelete" })
        {
            Assert.Contains(listActions.Descendants(), element => (string?)element.Attribute(X + "Name") == action);
            Assert.DoesNotContain(footer.Descendants(), element => (string?)element.Attribute(X + "Name") == action);
        }
        XElement editor = Named(searches, "SavedSearchEditor");
        Assert.DoesNotContain(editor.Descendants(), element => (string?)element.Attribute(X + "Name") == "SavedSearchEditorActions");
        foreach (string editorAction in new[] { "SavedSearchCancelEdit", "SavedSearchConfirm" })
        {
            Assert.DoesNotContain(editor.Descendants(), element => (string?)element.Attribute(X + "Name") == editorAction);
            Assert.Contains(footer.Descendants(), element => (string?)element.Attribute(X + "Name") == editorAction);
        }
        string searchesCode = File.ReadAllText(Source("Desktop/Views/Collections/SavedArchiveSearchesDialog.axaml.cs"));
        Assert.Contains("DialogFooter.Fill(this.FindControl<Border>(\"DialogFrameFooter\")!, Button(\"SavedSearchConfirm\"),", searchesCode);
        Assert.Contains("[Button(\"SavedSearchCancelEdit\")]", searchesCode);
    }

    [Fact]
    public void RatingsPersonTaggingAndChecklistDialogsFollowModalShellDesign() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        string previousLanguage = Texts.Language;
        Texts.Initialize();
        Texts.SetLanguage("en");
        try
        {
            // MediaRatingsManagerDialog: fillBody via DialogFrame.Build, no post-build ScrollViewer hack.
            string ratingsSource = File.ReadAllText(Source("Desktop/MediaRatingsManagerDialog.cs"));
            Assert.Contains("DialogFrame.Build(header, DialogFrame.Body(body), buttons, DialogFrame.ErrorStrip(_error, out _errorDetails, _retry), fillBody: true)", ratingsSource);
            Assert.DoesNotContain("frame.Children.OfType<ScrollViewer>()", ratingsSource);

            // MediaPersonEditor: SearchBox, DialogSize.L, workspace-field-label + LabeledBy, form in dialog-section-card.
            MediaPersonSnapshot emptySnapshot = new(0, [], [], LocalMediaRegistry.Empty);
            MediaPersonEditorRow[] rows = [new(null, "missing.png", false)];
            MediaPersonEditor editor = new(null!, emptySnapshot, rows, () => true, CancellationToken.None, showOccurrences: true);
            try
            {
                editor.Show();
                Dispatcher.UIThread.RunJobs();
                editor.UpdateLayout();

                Assert.Equal(WorkspaceMetrics.DialogPreferredSize(DialogSize.L).Width, editor.Width);
                SearchBox search = Assert.IsType<SearchBox>(editor.GetVisualDescendants().OfType<TextBox>()
                    .Single(box => box.Name == "MediaPersonSearch"));
                Assert.Equal(Texts.T("media.persons.search"), search.PlaceholderText);

                foreach (string inputName in new[] { "MediaPersonName", "MediaPersonQualifier", "MediaPersonAliases" })
                {
                    TextBox input = editor.GetLogicalDescendants().OfType<TextBox>().Single(box => box.Name == inputName);
                    TextBlock label = Assert.IsType<TextBlock>(AutomationProperties.GetLabeledBy(input));
                    Assert.Contains("workspace-field-label", label.Classes);
                }
                TextBox nameInput = editor.GetLogicalDescendants().OfType<TextBox>().Single(box => box.Name == "MediaPersonName");
                Assert.Contains(nameInput.GetLogicalAncestors().OfType<Border>(), border => border.Classes.Contains("dialog-section-card"));
            }
            finally { editor.Close(); }

            // TaggingPage.Suggestions: dialog-subtitle header and DialogFrame.Body.
            TagSuggestionProvenance origin = new("test-adapter", "test-tagger", "1.2", "test-model", "r3");
            StoredTagSuggestion suggestion = new(1, new string('a', 64), 100, "long_hair", "Character", 0.9,
                origin, TagSuggestionState.Pending, DateTimeOffset.UnixEpoch);
            Window suggestionsDialog = Assert.IsAssignableFrom<Window>(TaggingPage.CreateSuggestionsDialog("sample.png", [suggestion]));
            try
            {
                suggestionsDialog.Show();
                Dispatcher.UIThread.RunJobs();
                Border header = suggestionsDialog.GetVisualDescendants().OfType<Border>().Single(b => b.Name == DialogFrame.HeaderName);
                TextBlock medium = Assert.Single(header.GetVisualDescendants().OfType<TextBlock>());
                Assert.Contains("dialog-subtitle", medium.Classes);
                ScrollViewer body = suggestionsDialog.GetVisualDescendants().OfType<ScrollViewer>().Single(s => s.Name == DialogFrame.BodyName);
                Assert.Contains("workspace-dialog-body", Assert.IsType<Border>(body.Content).Classes);
            }
            finally { suggestionsDialog.Close(); }

            // GalleryViewer.TaggingChecklist: workspace-help hint, stretched ComboBox with label, bypass leading, action.cancel.
            Window checklistDialog = GalleryViewer.BuildChecklistDialog(["portrait", "animal"], canApply: true);
            try
            {
                checklistDialog.Show();
                Dispatcher.UIThread.RunJobs();
                checklistDialog.UpdateLayout();

                TextBlock hint = checklistDialog.GetVisualDescendants().OfType<TextBlock>()
                    .Single(block => block.Text == Texts.T("tagging.checklist.missing"));
                Assert.Contains("workspace-help", hint.Classes);

                ComboBox combo = Assert.Single(checklistDialog.GetVisualDescendants().OfType<ComboBox>());
                Assert.Equal(HorizontalAlignment.Stretch, combo.HorizontalAlignment);
                TextBlock label = Assert.IsType<TextBlock>(AutomationProperties.GetLabeledBy(combo));
                Assert.Contains("workspace-field-label", label.Classes);
                Assert.Equal(Texts.T("tagging.checklist.suggested"), label.Text);

                WrapPanel leading = checklistDialog.GetVisualDescendants().OfType<WrapPanel>().Single(p => p.Name == DialogFooter.LeadingName);
                WrapPanel actions = checklistDialog.GetVisualDescendants().OfType<WrapPanel>().Single(p => p.Name == DialogFooter.ActionsName);
                Assert.Equal(new object?[] { Texts.T("tagging.checklist.bypass") }, leading.Children.OfType<Button>().Select(b => b.Content).ToArray());
                Assert.Equal(new object?[] { Texts.T("action.cancel"), Texts.T("tagging.checklist.apply") },
                    actions.Children.OfType<Button>().Select(b => b.Content).ToArray());
            }
            finally { checklistDialog.Close(); }

            // TaggingPage.Groups: ErrorStrip, DialogSections.Field, DialogFrame.Body, action.cancel (never queue.ask.no).
            string groupsSource = File.ReadAllText(Source("Desktop/Views/Tagging/TaggingPage.Groups.cs"));
            Assert.Contains("DialogFrame.ErrorStrip(error)", groupsSource);
            Assert.Contains("DialogSections.Field(", groupsSource);
            Assert.Contains("DialogFrame.Body(", groupsSource);
            Assert.Contains("\"action.cancel\"", groupsSource);
            Assert.DoesNotContain("\"queue.ask.no\"", groupsSource);
        }
        finally
        {
            Texts.Initialize();
            Texts.SetLanguage(previousLanguage);
        }
    });

    private static XElement Named(XDocument doc, string name) =>
        doc.Descendants().Single(element => (string?)element.Attribute(X + "Name") == name);

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
