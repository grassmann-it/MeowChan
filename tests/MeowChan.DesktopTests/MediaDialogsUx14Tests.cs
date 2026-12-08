using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Platform;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaDialogsUx14Tests : IDisposable
{
    private readonly string _language = Texts.Language;

    public MediaDialogsUx14Tests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage(_language);
    }

    [Fact]
    public void MediaCollectionsDialogShowsFilterPreviewTooltipContextMenuAndOpensOnDoubleClick() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            MediaCollectionStore store = new(lease);
            MediaCollectionDefinition definition = MediaCollectionDefinition.Capture(
                [MediaFilterTerm.Label("blue"), MediaFilterTerm.Rating(3)], ArchiveTagMatch.All);
            await store.CreateAsync(await store.ReadAsync(), "Blue three stars", definition, CancellationToken.None);

            const string detail = "Color label: Blue\nRating: at least 3 of 5";
            const string refusal = "Remove filter first.";
            MediaCollectionsDialog dialog = new(store, null, refusal, CancellationToken.None, _ => detail);
            Window owner = new();
            owner.Show();
            try
            {
                Task<MediaCollectionDefinition?> result = DialogWindow.ShowActiveDialogAsync<MediaCollectionDefinition?>(dialog, owner);
                dialog.PlatformImpl?.Activated?.Invoke();
                ListBox list = dialog.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "MediaCollectionsList");
                await BooruTestSupport.WaitAsync(() => list.ItemCount == 1, "saved collection row");
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                Button close = dialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MediaCollectionsClose");
                Assert.Equal(Texts.T("action.close"), close.Content);

                ListBoxItem item = Assert.Single(list.GetVisualDescendants().OfType<ListBoxItem>());
                TextBlock description = Assert.Single(item.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.Name == "MediaCollectionsItemDescription");
                Assert.Equal("Color label: Blue · Rating: at least 3 of 5", description.Text);
                Assert.Contains("workspace-meta", description.Classes);
                StackPanel rowPanel = Assert.IsType<StackPanel>(description.Parent);
                Assert.Equal("Blue three stars\n" + detail, ToolTip.GetTip(rowPanel));

                ContextMenuModel menu = Assert.IsType<ContextMenuBuilder>(dialog.ComposeRowMenu()).ToModel();
                Assert.Equal(
                    new[] { "media.collections.open", "media.collections.rename", "media.collections.replace", "media.collections.delete" },
                    menu.Entries.Select(e => e.Id).ToArray());
                ContextMenuEntry replace = Assert.Single(menu.Entries, e => e.Id == "media.collections.replace");
                Assert.False(replace.Available);
                Assert.Equal(refusal, replace.Reason);
                Assert.True(Assert.Single(menu.Entries, e => e.Id == "media.collections.delete").Dangerous);

                using (Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true))
                {
                    item.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
                        new PointerEventArgs(InputElement.PointerReleasedEvent, item, pointer, item, default, 0,
                            PointerPointProperties.None, KeyModifiers.None)));
                }
                MediaCollectionDefinition? opened = await result.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.NotNull(opened);
                Assert.True(definition.FilterTerms().SequenceEqual(opened!.FilterTerms()));
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                owner.Close();
            }
        });

    [Fact]
    public void MediaPersonEditorSeparatesNoTargetsFromErrorStripSupportsEmptyStateAndActivation() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaPersonSnapshot emptySnapshot = new(0, [], [], LocalMediaRegistry.Empty);
            MediaPersonEditorRow[] unavailableRows = [new(null, "missing.png", false)];

            MediaPersonEditor emptyDialog = new(null!, emptySnapshot, unavailableRows, () => true, CancellationToken.None, showOccurrences: true);
            try
            {
                emptyDialog.Show();
                Dispatcher.UIThread.RunJobs();
                emptyDialog.UpdateLayout();

                Border errorStrip = emptyDialog.GetVisualDescendants().OfType<Border>()
                    .Single(b => b.Name == DialogFrame.ErrorStripName);
                Assert.False(errorStrip.IsVisible);
                TextBlock status = emptyDialog.GetLogicalDescendants().OfType<TextBlock>()
                    .Single(t => t.Name == "MediaPersonStatus");
                Assert.False(status.IsVisible);
                Assert.Equal(string.Empty, status.Text);

                TextBlock footerStatus = emptyDialog.GetVisualDescendants().OfType<TextBlock>()
                    .Single(t => t.Name == "MediaPersonFooterStatus");
                Assert.True(footerStatus.IsVisible);
                Assert.Equal(Texts.T("media.persons.noTargets"), footerStatus.Text);
                Assert.Contains(footerStatus.GetVisualAncestors().OfType<Border>(),
                    b => b.Classes.Contains("workspace-dialog-footer"));

                WrapPanel leading = emptyDialog.GetVisualDescendants().OfType<WrapPanel>()
                    .Single(p => p.Name == DialogFooter.LeadingName);
                Assert.Equal(new[] { "MediaPersonUndo" }, leading.Children.Select(c => c.Name).ToArray());

                WorkspaceEmptyState empty = emptyDialog.GetVisualDescendants().OfType<WorkspaceEmptyState>()
                    .Single(c => c.Name == "MediaPersonResultsEmpty");
                Assert.True(empty.IsVisible);
                Assert.Equal(Texts.T("readerThreadInfo.empty"), empty.Sentence!.Text);
                Assert.Null(empty.Action);

                TextBox search = emptyDialog.GetVisualDescendants().OfType<TextBox>()
                    .Single(t => t.Name == "MediaPersonSearch");
                search.Text = "nobody";
                Dispatcher.UIThread.RunJobs();
                Assert.True(empty.IsVisible);
                Assert.Equal(Texts.T("archive.noResults"), empty.Sentence!.Text);
                Button clear = Assert.IsType<Button>(empty.Action);
                Assert.Equal("MediaPersonClearSearch", clear.Name);
                clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(string.Empty, search.Text);
                Assert.Equal(Texts.T("readerThreadInfo.empty"), empty.Sentence!.Text);

                Button save = emptyDialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "MediaPersonSave");
                Button cancel = emptyDialog.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == "MediaPersonCancel");
                Assert.Contains("primary", save.Classes);
                WrapPanel formActions = Assert.IsType<WrapPanel>(save.Parent);
                Assert.Equal(new Control[] { cancel, save }, formActions.Children.ToArray());
            }
            finally { emptyDialog.Close(); }

            MediaPerson alex = new(Guid.NewGuid(), "Alex", "Actor", []);
            MediaPersonSnapshot populatedSnapshot = new(1, [alex], [], LocalMediaRegistry.Empty);
            MediaPersonEditor populatedDialog = new(null!, populatedSnapshot, unavailableRows, () => true, CancellationToken.None, showOccurrences: true);
            try
            {
                populatedDialog.Show();
                Dispatcher.UIThread.RunJobs();
                populatedDialog.UpdateLayout();

                ListBox results = populatedDialog.GetVisualDescendants().OfType<ListBox>()
                    .Single(c => c.Name == "MediaPersonResults");
                Assert.True(results.IsVisible);
                results.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                populatedDialog.UpdateLayout();

                ListBoxItem item = Assert.Single(results.GetVisualDescendants().OfType<ListBoxItem>());
                using (Pointer pointer = new(Pointer.GetNextFreeId(), PointerType.Mouse, true))
                {
                    item.RaiseEvent(new TappedEventArgs(InputElement.DoubleTappedEvent,
                        new PointerEventArgs(InputElement.PointerReleasedEvent, item, pointer, item, default, 0,
                            PointerPointProperties.None, KeyModifiers.None)));
                }
                Dispatcher.UIThread.RunJobs();

                TextBox name = populatedDialog.GetLogicalDescendants().OfType<TextBox>().Single(t => t.Name == "MediaPersonName");
                Assert.True(name.IsEffectivelyVisible);
                Assert.Equal("Alex", name.Text);

                name.Text = "   ";
                name.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Dispatcher.UIThread.RunJobs();

                Border errorStrip = populatedDialog.GetVisualDescendants().OfType<Border>()
                    .Single(b => b.Name == DialogFrame.ErrorStripName);
                TextBlock status = populatedDialog.GetLogicalDescendants().OfType<TextBlock>()
                    .Single(t => t.Name == "MediaPersonStatus");
                TextBlock footerStatus = populatedDialog.GetLogicalDescendants().OfType<TextBlock>()
                    .Single(t => t.Name == "MediaPersonFooterStatus");
                Assert.True(errorStrip.IsVisible);
                Assert.Equal(Texts.T("media.persons.invalidName"), status.Text);
                Assert.False(footerStatus.IsVisible);
            }
            finally { populatedDialog.Close(); }
        });

    [Fact]
    public void MediaPersonEditorLeavesEnterUnhandledDuringImeComposition() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            MediaPerson alex = new(Guid.NewGuid(), "Alex", "Actor", []);
            MediaPersonSnapshot snapshot = new(1, [alex], [], LocalMediaRegistry.Empty);
            MediaPersonEditorRow[] rows = [new(null, "missing.png", false)];

            MediaPersonEditor dialog = new(null!, snapshot, rows, () => true, CancellationToken.None, showOccurrences: true);
            try
            {
                dialog.Show();
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                ListBox results = dialog.GetVisualDescendants().OfType<ListBox>()
                    .Single(c => c.Name == "MediaPersonResults");
                results.SelectedIndex = 0;
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                Button edit = dialog.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Name == "MediaPersonEdit");
                edit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                dialog.UpdateLayout();

                TextBox name = dialog.GetVisualDescendants().OfType<TextBox>()
                    .Single(t => t.Name == "MediaPersonName");
                TextBox qualifier = dialog.GetVisualDescendants().OfType<TextBox>()
                    .Single(t => t.Name == "MediaPersonQualifier");
                Button save = dialog.GetVisualDescendants().OfType<Button>()
                    .Single(b => b.Name == "MediaPersonSave");
                Border errorStrip = dialog.GetVisualDescendants().OfType<Border>()
                    .Single(b => b.Name == DialogFrame.ErrorStripName);
                TextBlock status = dialog.GetLogicalDescendants().OfType<TextBlock>()
                    .Single(t => t.Name == "MediaPersonStatus");

                Assert.True(name.IsEffectivelyVisible);
                Assert.True(qualifier.IsEffectivelyVisible);
                Assert.True(save.IsEffectivelyEnabled);

                bool? enterHandledAtName = null;
                name.AddHandler(InputElement.KeyDownEvent, (_, e) =>
                {
                    if (e.Key is Key.Enter or Key.Return) enterHandledAtName = e.Handled;
                }, RoutingStrategies.Bubble, handledEventsToo: true);

                TextPresenter namePresenter = Assert.Single(name.GetVisualDescendants().OfType<TextPresenter>());
                namePresenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "やまだ");
                KeyEventArgs nameCompositionEnter = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
                name.RaiseEvent(nameCompositionEnter);
                Dispatcher.UIThread.RunJobs();

                Assert.False(enterHandledAtName);
                Assert.False(nameCompositionEnter.Handled);
                Assert.True(name.IsEffectivelyVisible);
                Assert.False(errorStrip.IsVisible);
                Assert.Equal("Alex", name.Text);
                Assert.Equal("やまだ", namePresenter.PreeditText);

                bool? enterHandledAtQualifier = null;
                qualifier.AddHandler(InputElement.KeyDownEvent, (_, e) =>
                {
                    if (e.Key is Key.Enter or Key.Return) enterHandledAtQualifier = e.Handled;
                }, RoutingStrategies.Bubble, handledEventsToo: true);

                namePresenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
                TextPresenter qualifierPresenter = Assert.Single(qualifier.GetVisualDescendants().OfType<TextPresenter>());
                qualifierPresenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "はいゆう");
                KeyEventArgs qualifierCompositionEnter = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
                qualifier.RaiseEvent(qualifierCompositionEnter);
                Dispatcher.UIThread.RunJobs();

                Assert.False(enterHandledAtQualifier);
                Assert.False(qualifierCompositionEnter.Handled);
                Assert.True(qualifier.IsEffectivelyVisible);
                Assert.False(errorStrip.IsVisible);
                Assert.Equal("Actor", qualifier.Text);
                Assert.Equal("はいゆう", qualifierPresenter.PreeditText);

                qualifierPresenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
                name.Text = "   ";
                namePresenter.SetCurrentValue(TextPresenter.PreeditTextProperty, "やまだ");
                KeyEventArgs blankCompositionEnter = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
                name.RaiseEvent(blankCompositionEnter);
                Dispatcher.UIThread.RunJobs();

                Assert.False(blankCompositionEnter.Handled);
                Assert.False(errorStrip.IsVisible);

                namePresenter.SetCurrentValue(TextPresenter.PreeditTextProperty, null);
                KeyEventArgs nameCommitEnter = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
                name.RaiseEvent(nameCommitEnter);
                Dispatcher.UIThread.RunJobs();

                Assert.True(nameCommitEnter.Handled);
                Assert.True(errorStrip.IsVisible);
                Assert.Equal(Texts.T("media.persons.invalidName"), status.Text);

                KeyEventArgs qualifierCommitEnter = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
                qualifier.RaiseEvent(qualifierCommitEnter);
                Dispatcher.UIThread.RunJobs();

                Assert.True(qualifierCommitEnter.Handled);
            }
            finally { dialog.Close(); }
        });

    [Fact]
    public void MediaPageSelectionEnablesShowOnDisabledForToolbarActions() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using MediaTileEnterTests.Fixture fixture = new();
            MediaPage page = fixture.Page;
            fixture.Grid.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();

            Assert.Single(page.SelectedTiles);
            string unavailable = Texts.T("media.selection.reason.unavailable");
            (string Name, string? Command)[] disabled =
                [("MediaSelectionTag", "media.tags.edit"), ("MediaSelectionExport", null), ("MediaSelectionQueue", "media.queue.add")];
            foreach (var (name, command) in disabled)
            {
                Button button = page.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == name);
                Assert.False(button.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(button));
                string? shortcut = command is null ? null : CommandCatalog.ShortcutTooltipDisplay(command, "media");
                string tip = shortcut is null ? unavailable : unavailable + " · " + shortcut;
                Assert.Equal(unavailable, button.Tag);
                Assert.Equal(tip, ToolTip.GetTip(button));
                Assert.Equal(tip, AutomationProperties.GetHelpText(button));
            }
            foreach (string name in new[] { "MediaSelectionGallery", "MediaSelectionContactSheet", "MediaSelectionCopyTable" })
            {
                Button button = page.GetLogicalDescendants().OfType<Button>().Single(b => b.Name == name);
                Assert.True(ToolTip.GetShowOnDisabled(button));
            }
        });

    [Fact]
    public void ContactSheetDialogShowsSelectionCountDefaultChooseAndFormatsProgress() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Assert.Equal($"{Texts.T("media.selection.contactSheet.preparing")} (2 / 5)", MediaPage.FormatContactSheetProgress(2, 5));
            Texts.SetLanguage("de");
            Assert.Equal("Kontaktbogen wird vorbereitet… (2 / 5)", MediaPage.FormatContactSheetProgress(2, 5));
            Texts.SetLanguage("en");

            AvaloniaLocator.CurrentMutable.Bind<IStorageProviderFactory>()
                .ToConstant(new SaveCapableStorageProviderFactory(new SaveCapableStorageProvider()));
            using MediaTileEnterTests.Fixture fixture = new();
            MediaPage page = fixture.Page;
            page.IsAvailable = true;
            page.ApplyLayout(page.PageLayout with { Panel = false, TagList = false }, save: false);
            ((Decorator)fixture.RootControl).Child = null;
            Window owner = new() { Content = page, Width = 1000, Height = 700 };
            try
            {
                owner.Show();
                fixture.Grid.Selection.SelectRange(0, 1);
                Dispatcher.UIThread.RunJobs();

                Task export = page.ExportContactSheetAsync();
                await BooruTestSupport.WaitAsync(
                    () => owner.OwnedWindows.Any(w => w.IsVisible && AutomationProperties.GetAutomationId(w) == "MediaContactSheetOptions"),
                    "contact sheet dialog");
                Window dialog = Assert.Single(owner.OwnedWindows,
                    w => w.IsVisible && AutomationProperties.GetAutomationId(w) == "MediaContactSheetOptions");
                dialog.UpdateLayout();

                TextBlock count = dialog.GetLogicalDescendants().OfType<TextBlock>()
                    .Single(c => c.Name == "MediaContactSheetCount");
                Assert.Equal(MediaLibraryCatalog.SelectionCount(2), count.Text);

                Button choose = dialog.GetLogicalDescendants().OfType<Button>()
                    .Single(b => Equals(b.Content, Texts.T("media.selection.contactSheet.choose")));
                Assert.True(choose.IsDefault);
                Assert.Contains("primary", choose.Classes);

                dialog.Close();
                await export.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                foreach (Window child in owner.OwnedWindows.ToArray())
                    if (child.IsVisible) child.Close();
                owner.Close();
            }
        });

    private sealed class SaveCapableStorageProviderFactory(IStorageProvider provider) : IStorageProviderFactory
    {
        public IStorageProvider CreateProvider(TopLevel topLevel) => provider;
    }

    private sealed class SaveCapableStorageProvider : IStorageProvider
    {
        public bool CanOpen => false;
        public bool CanSave => true;
        public bool CanPickFolder => false;
        public Task<IReadOnlyList<IStorageFile>> OpenFilePickerAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<OpenFilePickerResult> OpenFilePickerWithResultAsync(FilePickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageFile?> SaveFilePickerAsync(FilePickerSaveOptions options) => Task.FromResult<IStorageFile?>(null);
        public Task<SaveFilePickerResult> SaveFilePickerWithResultAsync(FilePickerSaveOptions options) => throw new NotSupportedException();
        public Task<IReadOnlyList<IStorageFolder>> OpenFolderPickerAsync(FolderPickerOpenOptions options) => throw new NotSupportedException();
        public Task<IStorageBookmarkFile?> OpenFileBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageBookmarkFolder?> OpenFolderBookmarkAsync(string bookmark) => throw new NotSupportedException();
        public Task<IStorageFile?> TryGetFileFromPathAsync(Uri filePath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetFolderFromPathAsync(Uri folderPath) => throw new NotSupportedException();
        public Task<IStorageFolder?> TryGetWellKnownFolderAsync(WellKnownFolder wellKnownFolder) => throw new NotSupportedException();
    }
}
