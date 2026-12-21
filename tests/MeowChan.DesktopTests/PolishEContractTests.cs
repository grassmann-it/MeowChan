using Avalonia;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Tags;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class PolishEContractTests : IDisposable
{
    private readonly string _language = Texts.Language;

    public PolishEContractTests()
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
    public void SettingsPolishCoversThemeStatusFooterTooltipsHelpAndSectionReset() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            // E1: user theme save message makes immediate persistence explicit.
            Assert.Contains("saved", Texts.T("settings.userThemes.saved"), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Reset section…", Texts.T("settings.reset"));
            Texts.SetLanguage("de");
            Assert.Contains("gespeichert", Texts.T("settings.userThemes.saved"), StringComparison.OrdinalIgnoreCase);
            Assert.Equal("Abschnitt zurücksetzen…", Texts.T("settings.reset"));
            Texts.SetLanguage("en");

            SettingsEditor editor = new(new Config());
            try
            {
                // E2: Labelled footer buttons carry no redundant tooltip when unbound (both settings.discard and settings.save have no default shortcut).
                Button cancel = editor.FindControl<Button>("CancelSettingsButton")!;
                Button save = editor.FindControl<Button>("SaveSettingsButton")!;
                Assert.Null(ToolTip.GetTip(cancel));
                Assert.Null(CommandCatalog.ShortcutTooltipDisplay("settings.save"));
                Assert.Null(ToolTip.GetTip(save));

                // E3: Footer help text is concise and details live in FooterLayoutHelpButton.
                HelpButton footerHelp = editor.FindControl<HelpButton>("FooterLayoutHelpButton")!;
                HelpContent content = Assert.IsType<HelpContent>(footerHelp.Resolve());
                Assert.Equal(Texts.T("settings.footer.title"), content.Title);
                Assert.Contains(PlatformKeyNames.FooterShortcutsHelp(), content.Paragraphs);
                Assert.Contains(Texts.T("settings.footer.booruHint"), content.Paragraphs);

                // E4: Pinned footer switch explains why it is locked even when disabled.
                ToggleSwitch downloads = editor.FooterEditor.SwitchOf("navigation.downloads")!;
                Assert.False(downloads.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(downloads));
                Assert.Equal(Texts.T("settings.footer.always"), ToolTip.GetTip(downloads));

                // E6: More button retains its command tooltip.
                Button more = editor.FindControl<Button>("SettingsMoreButton")!;
                Assert.Equal(CommandBindings.Tooltip(SettingsEditor.MoreActionsCommandId), ToolTip.GetTip(more));
            }
            finally { editor.EndLifetime(); }
        });

    [Fact]
    public void FirstRunPolishCoversBrowseEllipsisFieldWidthsAndNoMaximize() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory folder = new();
            FirstRunSetupWindow window = new(new Config { DownloadPath = folder.Path },
                _ => Task.FromResult(new FirstRunSetupCommitResult(false)));
            try
            {
                // F1: Browse button ends with ellipsis.
                Assert.Equal("Browse…", Texts.T("settings.browse"));
                Assert.Equal(Texts.T("settings.browse"), window.FindControl<Button>("SetupBrowseButton")!.Content);

                // F2: Numeric inputs are 120 dip with MiB/s unit beside bandwidth.
                Assert.Equal(120, window.FindControl<TextBox>("SetupBandwidthInput")!.Width);
                Assert.Equal(120, window.FindControl<TextBox>("SetupParallelInput")!.Width);
                Assert.Equal("MiB/s", window.FindControl<TextBlock>("SetupBandwidthUnit")!.Text);

                // F4: Fixed-task first-run window does not offer maximize.
                Assert.False(window.CanMaximize);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void RulesPolishCoversSizeHelpSinglePrimaryWizardChipsAndPlatformEscape() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            RulesPage page = new();
            try
            {
                page.IsAvailable = true;
                // R3: Short single-sentence hint, MiB details moved to HelpButton.
                Assert.Equal("0 allows only empty files.", Texts.T("rules.megabytesHint"));
                HelpContent sizeHelp = Assert.IsType<HelpContent>(page.FindControl<HelpButton>("RuleMegabytesHelpButton")!.Resolve());
                Assert.Contains(Texts.T("rules.megabytesDetails"), sizeHelp.Paragraphs);

                // R2 & R4: Open wizard -> only one primary footer button visible; chips distinguish current vs open without warning tone.
                page.OpenNewRuleWizard();
                Button openNew = page.FindControl<Button>("OpenNewRuleScopeButton")!;
                Button save = page.FindControl<Button>("SaveRuleButton")!;
                Assert.True(openNew.IsVisible);
                Assert.False(save.IsVisible);

                Button stepScope = page.FindControl<Button>("RuleWizardStepScope")!;
                Button stepSettings = page.FindControl<Button>("RuleWizardStepSettings")!;
                Button stepReview = page.FindControl<Button>("RuleWizardStepReview")!;
                Assert.Contains("chip-selected", stepScope.Classes);
                Assert.DoesNotContain("chip-available", stepScope.Classes);
                Assert.Contains("chip-available", stepSettings.Classes);
                Assert.Contains("chip-available", stepReview.Classes);
                Assert.DoesNotContain("chip-warning", stepScope.Classes);
                Assert.DoesNotContain("chip-warning", stepSettings.Classes);
                Assert.DoesNotContain("chip-warning", stepReview.Classes);

                // Astra: Close wizard tooltip formats Escape via platform key display.
                Button closeWizard = page.FindControl<Button>("RuleWizardCloseButton")!;
                string expectedEsc = ShortcutGesture.Parse("Escape").Display(EffectiveShortcutBindings.CurrentPlatform);
                Assert.Equal(Texts.T("rules.wizard.closeName") + " · " + expectedEsc, ToolTip.GetTip(closeWizard));
            }
            finally { await page.DisposeAsync(); }
        });

    [Fact]
    public void DiagnosticsPolishUsesFlatCheckNowAndHidesEmptySessionFeedback() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using DiagnosticsPage page = new();
            // Check now belongs to the uniform Diagnostics action bar.
            Button checkNow = page.FindControl<Button>("RetryDiagnosticButton")!;
            Assert.Contains("bar-flat", checkNow.Classes);
            Assert.DoesNotContain("primary", checkNow.Classes);
            // S3: Empty session messages expander stays hidden.
            Expander feedback = page.FindControl<Expander>("SessionFeedbackSection")!;
            Assert.False(feedback.IsVisible);

            page.Refresh(new DesktopSessionView([], [], [], DesktopSessionState.Ready, null), available: true,
                snapshot: new DiagnosticsSnapshot(0, 0, 0, 0, []));
            WorkspaceEmptyState empty = page.FindControl<WorkspaceEmptyState>("DiagnosticsEmptyState")!;
            Assert.True(empty.IsVisible);
            Assert.DoesNotContain(WorkspaceEmptyState.NarrowClass, empty.Classes);
            Assert.NotNull(empty.Mascot);
            Assert.Equal(Texts.T("emptyState.diagnostics.title"), empty.Title);
            Assert.Equal(Texts.T("diagnostics.empty"), empty.Sentence!.Text);
        });

    [Fact]
    public void MediaCollectionsDialogPlacesManagingActionsLeftStatusInFooterAndCentersEmptyState() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            MediaCollectionStore store = new(lease);
            MediaCollectionsDialog dialog = new(store, null, null, CancellationToken.None, _ => string.Empty);
            Window owner = new();
            owner.Show();
            try
            {
                _ = DialogWindow.ShowActiveDialogAsync<MediaCollectionDefinition?>(dialog, owner);
                dialog.PlatformImpl?.Activated?.Invoke();
                WorkspaceEmptyState empty = dialog.GetVisualDescendants().OfType<WorkspaceEmptyState>()
                    .Single(control => control.Name == "MediaCollectionsEmpty");
                await BooruTestSupport.WaitAsync(() => empty.IsVisible, "collections empty state");

                // X3: Centered empty state with guiding sentence; list hidden when empty.
                Assert.Equal(Texts.T("media.collections.empty"), empty.Sentence!.Text);
                ListBox list = dialog.GetVisualDescendants().OfType<ListBox>().Single(c => c.Name == "MediaCollectionsList");
                Assert.False(list.IsVisible);

                // X1 (R15): Managing buttons sit in the action row above the list, Close and Open in DialogFooterActions.
                WrapPanel leading = dialog.GetVisualDescendants().OfType<WrapPanel>().Single(p => p.Name == "MediaCollectionsManage");
                Assert.DoesNotContain(dialog.GetVisualDescendants().OfType<WrapPanel>(), p => p.Name == DialogFooter.LeadingName);
                Assert.Contains("danger", leading.Children.Single(c => c.Name == "MediaCollectionsDelete").Classes);
                WrapPanel actions = dialog.GetVisualDescendants().OfType<WrapPanel>().Single(p => p.Name == DialogFooter.ActionsName);
                Assert.Equal(new[] { "MediaCollectionsSaveCurrent", "MediaCollectionsRename", "MediaCollectionsReplace", "MediaCollectionsDelete" },
                    leading.Children.Select(c => c.Name).ToArray());
                Assert.Equal(new[] { "MediaCollectionsClose", "MediaCollectionsOpen" },
                    actions.Children.Select(c => c.Name).ToArray());

                // X4: Feedback status lives inside the dialog footer, not above the list.
                TextBlock status = dialog.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "MediaCollectionsStatus");
                Assert.Contains(status.GetVisualAncestors().OfType<Border>(), b => b.Classes.Contains("workspace-dialog-footer"));
                ScrollViewer frameBody = dialog.GetVisualDescendants().OfType<ScrollViewer>()
                    .Single(scroll => scroll.Name == DialogFrame.BodyName);
                Border body = Assert.IsType<Border>(frameBody.Content);
                Assert.Equal(Assert.IsType<Thickness>(body.FindResource("Workspace.Inset.DialogBody")), body.Padding);
                Assert.True(body.Padding.Bottom > 0); // Keep the last editor row clear of the footer.
                Assert.Contains(body, leading.GetVisualAncestors());
            }
            finally
            {
                if (dialog.IsVisible) dialog.Close();
                owner.Close();
            }
        });

    [Fact]
    public void MediaAlbumsDialogMovesRenameDeleteToMenuExplainsDisabledAddAndPlacesStatusInFooter() =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            MediaAlbumStore store = new(lease);
            MediaLibraryEntry entry = MediaTagCountsTests.Entry(1);
            MediaAlbumMemberKey key = MediaAlbumMemberKey.Of(entry)!.Value;

            // Empty album store with an active selection -> Add selection disabled with no-album tooltip.
            MediaAlbumsDialog emptyDialog = new(store, [key],
                (album, token) => Task.FromResult(MediaAlbumResolver.Resolve(album, [entry], token: token)),
                CancellationToken.None);
            Window owner = new();
            owner.Show();
            try
            {
                _ = DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(emptyDialog, owner);
                emptyDialog.PlatformImpl?.Activated?.Invoke();
                Button add = emptyDialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MediaAlbumsAdd");
                await BooruTestSupport.WaitAsync(() => ToolTip.GetTip(add) as string == Texts.T("media.albums.addNoAlbum"), "disabled add reason");
                Assert.False(add.IsEnabled);
                Assert.True(ToolTip.GetShowOnDisabled(add));
                // X2: Album action row has More instead of standalone Rename/Delete buttons.
                Assert.Single(emptyDialog.GetVisualDescendants().OfType<Button>(), b => b.Name == "MediaAlbumsMore");
                Assert.DoesNotContain(emptyDialog.GetVisualDescendants().OfType<Button>(), b => b.Name is "MediaAlbumsRename" or "MediaAlbumsDelete");
                // X4: Status sits in the dialog footer.
                TextBlock status = emptyDialog.GetVisualDescendants().OfType<TextBlock>().Single(c => c.Name == "MediaAlbumsStatus");
                Assert.Contains(status.GetVisualAncestors().OfType<Border>(), b => b.Classes.Contains("workspace-dialog-footer"));
            }
            finally { if (emptyDialog.IsVisible) emptyDialog.Close(); }

            // Populated album already containing the selected item -> Add selection disabled with already-in-album tooltip, menu offers Rename/Delete.
            await store.CreateAsync(await store.ReadAsync(), "Album", [key]);
            MediaAlbumsDialog fullDialog = new(store, [key],
                (album, token) => Task.FromResult(MediaAlbumResolver.Resolve(album, [entry], token: token)),
                CancellationToken.None);
            try
            {
                _ = DialogWindow.ShowActiveDialogAsync<MediaAlbumOpenRequest?>(fullDialog, owner);
                fullDialog.PlatformImpl?.Activated?.Invoke();
                Button add = fullDialog.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "MediaAlbumsAdd");
                await BooruTestSupport.WaitAsync(() => ToolTip.GetTip(add) as string == Texts.T("media.albums.addAlreadyInAlbum"), "already in album reason");
                Assert.False(add.IsEnabled);
                ContextMenuModel menu = Assert.IsType<ContextMenuBuilder>(fullDialog.ComposeAlbumMenu()).ToModel();
                Assert.Equal(new[] { "media.albums.rename", "media.albums.delete" }, menu.Entries.Select(e => e.Id).ToArray());
                Assert.All(menu.Entries, e => Assert.False(string.IsNullOrEmpty(e.Icon)));
            }
            finally
            {
                if (fullDialog.IsVisible) fullDialog.Close();
                owner.Close();
            }
        });

    [Fact]
    public void BooruSearchMemoryDialogLabelsSourceAndPlacesManagingActionsLeft() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using ProfileLease lease = ProfileLease.Acquire(profile.Path);
            BooruSearchMemoryStore store = new(lease);
            BooruSearchMemoryDialog dialog = new(store, new BooruSearchMemoryScope("fixture", "default"), "Fixture Willow",
                pins: false, _ => true, () => true, null);
            Window owner = new();
            owner.Show();
            try
            {
                _ = dialog.ShowDialog<string?>(owner);
                Window window = Assert.Single(owner.OwnedWindows);
                window.UpdateLayout();
                // X7: Header labels the source name.
                Assert.Contains(window.GetVisualDescendants().OfType<TextBlock>(),
                    t => t.Text == Texts.T("archive.sourceChip", "Fixture Willow"));
                // X1: Remove and Clear live in DialogFooterLeading.
                WrapPanel leading = window.GetVisualDescendants().OfType<WrapPanel>().Single(p => p.Name == DialogFooter.LeadingName);
                Assert.Equal(new[] { "BooruSearchHistoryRemove", "BooruSearchHistoryClear" },
                    leading.Children.Select(c => c.Name).ToArray());
            }
            finally
            {
                dialog.Close();
                owner.Close();
            }
        });

    [Fact]
    public void TagManagerDialogUsesWorkspaceEmptyStateWhenZeroTagsLoadedAndKeepsErrorsInStrip() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory temp = new();
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            PrivateTagStore store = new(temp.Path, lease);
            TagManagerSession emptySession = new(
                () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, store.ReadSnapshot(), null),
                (id, name, revision, token) => Task.FromResult(store.Rename(id, name, revision, token)),
                (id, revision, token) => Task.FromResult(store.Delete(id, revision, token)));
            TagManagerDialog emptyDialog = new(emptySession);
            try
            {
                emptyDialog.Show();
                emptyDialog.UpdateLayout();
                Assert.True(emptyDialog.EmptyState.IsVisible);
                Assert.Equal(Texts.T("tags.none"), emptyDialog.EmptyState.Sentence!.Text);
                Grid populated = emptyDialog.GetVisualDescendants().OfType<Grid>().Single(p => p.Name == "TagManagerPopulated");
                Assert.False(populated.IsVisible);
                Assert.False(emptyDialog.Status.IsVisible);
            }
            finally { emptyDialog.Close(); }

            TagManagerSession failedSession = new(
                () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Unavailable, null, "Unavailable"),
                (_, _, _, _) => throw new InvalidOperationException(),
                (_, _, _) => throw new InvalidOperationException());
            TagManagerDialog failedDialog = new(failedSession);
            try
            {
                failedDialog.Show();
                failedDialog.UpdateLayout();
                Assert.False(failedDialog.EmptyState.IsVisible);
                TextBlock error = failedDialog.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "TagManagerError");
                Assert.Equal(Texts.T("tags.unavailable"), error.Text);
            }
            finally { failedDialog.Close(); }
        });
}
