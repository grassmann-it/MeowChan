using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.MediaActions;
using MeowChan.Gallery;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using MeowChan.Storage;
using MeowChan.Tags;
using MeowChan.Transfer;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderMediaSidebarHostClickTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PostDetailLoadsOnlyTheCurrentReplyPageWhenTheLargeReaderAppears(bool attachWhileHidden)
    {
        using ReaderArchiveTestFixture fixture = new();
        ArchivedThreadView thread = await fixture.CaptureAsync(new("4chan", "g", "100"), "Sidebar replies",
        [
            new("100", 0, PostFieldPresence.All, Html: "First post"),
            new("101", 1, PostFieldPresence.All, Html: "Second post"),
            new("102", 2, PostFieldPresence.All, Html: "<a href=\"#p100\" class=\"quotelink\">&gt;&gt;100</a> First reply"),
            new("103", 3, PostFieldPresence.All, Html: "<a href=\"#p101\" class=\"quotelink\">&gt;&gt;101</a> Second reply")
        ]);
        fixture.Run(page =>
        {
            Grid host = new() { IsVisible = !attachWhileHidden };
            Window window = new() { Width = 1920, Height = 900, Content = new Grid { Children = { page, host } } };
            try
            {
                page.ApplyReaderMediaPreferences(ReaderMediaPreferences.Default);
                window.Show();
                ReaderArchiveTestFixture.Load(page, thread);
                BooruComponentDispatcher.Wait(page.WaitForReaderViewAsync());
                window.UpdateLayout();
                Assert.False(page.IsMediaSidebarShown);

                Control frame = page.DetachReader();
                ListBox posts = SidePanelDesignTests.ById<ListBox>(frame, "ArchivePosts");
                ScrollViewer detail = SidePanelDesignTests.ById<ScrollViewer>(frame, "ReaderSidebarPostDetail");
                var first = Assert.Single(posts.Items.OfType<ArchivePostRow>(), row => row.Id == "100");
                var second = Assert.Single(posts.Items.OfType<ArchivePostRow>(), row => row.Id == "101");
                Assert.Same(first, posts.SelectedItem);
                Assert.True(detail.IsVisible);
                Assert.False(detail.IsAttachedToVisualTree());
                Assert.False(first.RepliesLoading);
                Assert.False(first.RepliesLoaded);

                List<string> requests = [];
                second.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ArchivePostRow.RepliesLoading) && second.RepliesLoading)
                        requests.Add(second.Id);
                };
                posts.SelectedItem = second;
                Assert.Empty(requests);

                host.Children.Add(frame);
                Assert.True(detail.IsAttachedToVisualTree());
                if (attachWhileHidden)
                {
                    Assert.False(detail.IsEffectivelyVisible);
                    Assert.Empty(requests);
                    host.IsVisible = true;
                }
                window.UpdateLayout();
                Assert.True(detail.IsEffectivelyVisible);
                BooruComponentDispatcher.WaitUntil(() => second.RepliesLoaded && !second.RepliesLoading, "replies for the visible sidebar post");
                window.UpdateLayout();
                Assert.Equal(second.Id, Assert.Single(requests));
                Assert.False(first.RepliesLoaded);
                Button reply = SidePanelDesignTests.ById<Button>(detail, "ReaderSidebarReply");
                Assert.True(reply.IsEffectivelyVisible);
                Assert.Contains("Second reply", Assert.IsType<ArchiveQuoteRow>(reply.DataContext).ReplyExcerpt);
            }
            finally { window.Close(); }
        }, hosted: true);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FreshSidebarClickWaitsForTheSelectedPost(bool keyboardRating) =>
        SavedMediaReaderTests.RunWithShell(async (page, window, _, _) =>
        {
            page.UseManualReaderTicks(static () => 0);
            ListBox posts = SidePanelDesignTests.ById<ListBox>(window, "ArchivePosts");
            var a = Assert.Single(posts.Items.OfType<ArchivePostRow>(), row => row.Id == "42");
            var b = Assert.Single(posts.Items.OfType<ArchivePostRow>(), row => row.Id == "43");
            List<string> targets = [];
            page.SetMediaRatingAsync = (key, _) => { targets.Add(key.Sha256); return Task.CompletedTask; };
            page.TagPopoverAsync = (entry, _, _, _, _) => { targets.Add(entry.Asset.Sha256); return Task.CompletedTask; };
            posts.SelectedItem = a;
            page.TickMediaSidebarFollow();
            await page.MediaSidebarTask;
            var sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
            Button action = SidePanelDesignTests.ById<Button>(sidebar, "ReaderMediaSidebarRateAndTag");
            await WaitForAction("post.png");
            string previousKey = Assert.IsType<string>(sidebar.DescribedMediumKey);

            posts.SelectedItem = b;
            Invoke();
            Assert.Empty(targets);

            page.TickMediaSidebarFollow();
            await WaitForAction("same.png");
            Assert.NotEqual(previousKey, sidebar.DescribedMediumKey);
            Invoke();
            // 73-2: the action first checks the shown original, then writes.
            await BooruTestSupport.WaitAsync(() => targets.Count > 0, "the click on the followed post's medium");
            var attachment = Assert.Single(b.Attachments);
            GalleryEntry expected = Assert.IsType<GalleryEntry>(await attachment.ResolveEntry!(CancellationToken.None));
            Assert.Equal(expected.Asset.Sha256, Assert.Single(targets));

            Task WaitForAction(string name) => BooruTestSupport.WaitAsync(() =>
            {
                window.UpdateLayout();
                return sidebar.HeaderLine.Contains(name, StringComparison.Ordinal)
                    && sidebar.DescribedMediumKey is { } key && sidebar.Load.ShownKey == key
                    && !sidebar.IsShowingStalePicture && sidebar.CanUseMediaActions && sidebar.MetadataTask.IsCompleted
                    && action.IsEffectivelyVisible && action.IsEffectivelyEnabled;
            }, $"the verified {name} and its enabled rating and tagging action");

            void Invoke()
            {
                if (!keyboardRating) action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else
                {
                    Assert.True(sidebar.Frame.Focus());
                    window.KeyPress(Key.D3, RawInputModifiers.Shift, PhysicalKey.Digit3, "#");
                    window.KeyRelease(Key.D3, RawInputModifiers.Shift, PhysicalKey.Digit3, "#");
                }
            }
        }, replyHasMedia: true);

    [Fact]
    public void PostPopoverChipAfterSelectionChangePreservesBothTagAssignments() =>
        SavedMediaReaderTests.RunWithShell(async (page, window, host, subjects) =>
        {
            page.ApplyReaderMediaPreferences(page.ReaderMedia with { Sidebar = false });
            TagId offered = (await host.DefinePrivateTagAsync("post-chip")).Tag;
            await host.SetThreadTagAsync(offered, page.CurrentThread!.Summary.Id, true);
            ListBox posts = SidePanelDesignTests.ById<ListBox>(window, "ArchivePosts");
            var a = Assert.Single(posts.Items.OfType<ArchivePostRow>(), row => row.Id == "42");
            var b = Assert.Single(posts.Items.OfType<ArchivePostRow>(), row => row.Id == "43");
            posts.SelectedItem = a;
            posts.ScrollIntoView(a);
            window.UpdateLayout();
            Assert.True(Assert.IsType<ReaderPostItem>(posts.ContainerFromItem(a)).Focus());
            QuickTagPopover editor = await RateAndTagWindowFixture.OpenEditorAsync(window);
            Assert.Same(posts, editor.Anchor);
            QuickTagSurface surface = Assert.IsType<QuickTagSurface>(editor.Surface);
            await BooruTestSupport.WaitAsync(() => surface.Shown.Any(tag => tag.Id == offered), "the thread tag on the open post");
            int number = surface.Shown.ToList().FindIndex(tag => tag.Id == offered) + 1;
            Button chip = SidePanelDesignTests.ById<Button>(editor.Frame, "ArchiveTagPopoverSuggestion" + number);
            Assert.True(chip.IsEffectivelyEnabled);

            posts.SelectedItem = b;
            chip.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => !surface.Session.Busy, "the tag click to finish");
            var saved = Assert.IsType<PrivateTagStoreSnapshot>(host.GetPrivateTagSnapshot().Snapshot);
            Assert.False(saved.Carries(offered, subjects['c']));
            Assert.False(saved.Carries(offered, subjects['a']));
            Assert.Equal(QuickTagPopoverCloseReason.Stale, editor.Reason);
        }, replyHasMedia: true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PostSelectionDrivesTheSidebarAndRateAndTagSurvivesThePostLayout(bool largeReader) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TransientPopupPolicy.Install();
        using TempDirectory profile = new();
        using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
        ArchivedThreadView baseThread = RateAndTagWindowFixture.View(media);
        ArchivedThreadView thread = new(baseThread.Summary with { PostCount = 3 },
            [baseThread.Posts[0], baseThread.Posts[1] with { Html = "Text only <a href=\"#43\" class=\"quotelink\">&gt;&gt;43</a>" },
              new("45", 2, PostFieldPresence.All,
                Html: "<a href=\"#44\" class=\"quotelink\">&gt;&gt;44</a> Sidebar reply")],
            baseThread.MediaDirectories, decimalPostOrder: true);
        await RateAndTagWindowFixture.SeedAsync(profile.Path, thread);
        using ProfileLease lease = ProfileLease.Acquire(profile.Path);
        PrivateTagStore tags = new(profile.Path, lease);
        ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token), (_, _) => Task.CompletedTask,
            _ => { }, (_, _) => Task.FromResult(media.Snapshot)) { IsAvailable = true };
        page.ReaderExpandRepliesPreference = false;
        page.ApplyReaderMediaPreferences(ReaderMediaPreferences.Default with { Sidebar = true, SidebarAlways = true });
        ContentControl host = new() { IsVisible = false };
        Window window = new() { Width = 1920, Height = 900, Content = new Grid { Children = { page, host } } };
        List<(GalleryEntry Entry, Control Anchor)> opened = [];
        page.TagPopoverAsync = (entry, anchor, _, current, request) =>
        {
            opened.Add((entry, anchor));
            var target = Assert.IsType<MediaTagSubject.Bound>(MediaTagSubjects.Of(entry));
            QuickTagSession session = new(QuickTagTarget.For(new MediaTagSession(target,
                () => new(PrivateTagLoadState.Ready, tags.ReadSnapshot(), null),
                (_, _, _) => throw new InvalidOperationException("Unexpected tag write."),
                (_, _, _, _) => throw new InvalidOperationException("Unexpected tag write."))));
            return QuickTagPopover.Open(anchor, session, entry.Asset.OriginalFileName!,
                new QuickTagPopoverOptions { IsCurrent = current, FocusFallback = request.FocusFallback }).Result;
        };

        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            await page.LoadThreadAsync(thread.Summary.Id, preparedThread: thread);
            await page.MediaLoadTask;
            if (largeReader) page.HostLargeReader(host, () => page.IsVisible = false, () => page.SetReaderScope([thread.Summary.Id]));
            window.UpdateLayout();
            ListBox posts = SidePanelDesignTests.ById<ListBox>(window, "ArchivePosts");
            await BooruTestSupport.WaitAsync(() => page.IsMediaSidebarShown, "the reader media sidebar");
            ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);

            ArchivePostRow text = Assert.Single(posts.Items.OfType<ArchivePostRow>(), row => row.Id == "44");
            posts.SelectedItem = text;
            await BooruTestSupport.WaitAsync(() => sidebar.HeaderLine.Contains("44", StringComparison.Ordinal), "the selected text-only post in the sidebar");
            Assert.Null(sidebar.Shown);
            ScrollViewer detail = SidePanelDesignTests.ById<ScrollViewer>(sidebar, "ReaderSidebarPostDetail");
            Assert.True(detail.IsEffectivelyVisible);
            Assert.Equal(Texts.T("reader.sidebar.postDetail", text.Id), AutomationProperties.GetName(detail));
            Assert.False(sidebar.Open.IsEffectivelyVisible);
            Assert.False(sidebar.InfoToggle.IsEffectivelyVisible);
            Assert.False(SidePanelDesignTests.ById<Button>(sidebar, "ReaderMediaSidebarFavorite").IsEffectivelyVisible);
            await BooruTestSupport.WaitAsync(() => detail.GetVisualDescendants().OfType<Button>().Any(button =>
                AutomationProperties.GetAutomationId(button) == "ReaderSidebarReply" && button.IsEffectivelyVisible), "the text post's reply in the sidebar");
            ReaderBodyTextBlock body = SidePanelDesignTests.ById<ReaderBodyTextBlock>(detail, "ReaderSidebarPostBody");
            Assert.StartsWith("Text only >>43", body.Document!.Text);
            Button reply = SidePanelDesignTests.ById<Button>(detail, "ReaderSidebarReply");
            Assert.Contains("Sidebar reply", Assert.IsType<ArchiveQuoteRow>(reply.DataContext).ReplyExcerpt);
            Assert.False(text.RepliesExpanded);

            var preview = page.FindControl<MiniReaderQuotePreview>("SidebarQuotePreview")!;
            var segment = Assert.Single(body.Document!.Segments, item => item.Quote?.Quote.Target?.PostId == "43");
            ContextGestures.Settle(window);
            ContextGestures.CommitRender(window);
            Point link = body.TextLayout.HitTestTextRange(segment.Start, segment.Length).First(rect => rect.Width > 2).Center
                + new Vector(body.Padding.Left, body.Padding.Top);
            window.MouseMove(body.TranslatePoint(link, window)!.Value);
            await BooruTestSupport.WaitAsync(() => preview.IsOpen && preview.Media.Shown != null, "the sidebar's quoted image");
            Assert.Same(body, preview.PlacementTarget);
            Assert.False(page.IsQuotePreviewOpen);

            preview.Hide();
            ContextGestures.CommitRender(window);
            Point replyPoint = reply.TranslatePoint(new Rect(reply.Bounds.Size).Center, window)!.Value;
            window.MouseMove(replyPoint);
            await BooruTestSupport.WaitAsync(() => preview.IsOpen && ReferenceEquals(preview.PlacementTarget, reply), "the sidebar reply preview");
            Assert.False(preview.Media.ShowsMedium);
            Assert.False(ToolTip.GetIsOpen(reply));

            ArchivePostRow picture = Assert.Single(posts.Items.OfType<ArchivePostRow>(), row => row.Id == "43");
            posts.SelectedItem = picture;
            posts.ScrollIntoView(picture);
            await BooruTestSupport.WaitAsync(() => sidebar.HeaderLine.Contains(media.Asset.OriginalFileName!, StringComparison.Ordinal),
                "the selected picture in the sidebar");
            Assert.False(detail.IsEffectivelyVisible);
            Assert.False(preview.IsOpen);
            Assert.True(sidebar.Open.IsEffectivelyVisible);
            window.UpdateLayout();
            var card = Assert.IsType<ReaderPostItem>(posts.ContainerFromItem(picture));
            await page.MediaSidebarTask;
            Assert.True(sidebar.CanExposeStageSections);
            Assert.True(card.Focus());
            QuickTagPopover editor = await RateAndTagWindowFixture.OpenEditorAsync(window);
            var edit = Assert.Single(opened);
            Assert.Same(sidebar.StageBar!.RateAndTag, edit.Anchor);
            Assert.Equal(picture.Id, edit.Entry.Post?.PostId);
            Assert.Equal(media.Asset.AssetId, edit.Entry.Asset.AssetId);

            window.Height -= 80;
            window.UpdateLayout();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.True(editor.IsOpen);

            editor.Surface!.Input.Dismiss();
            RateAndTagWindowFixture.Escape(window);
            Assert.Equal(QuickTagPopoverCloseReason.Closed, editor.Reason);
            Assert.True(sidebar.StageBar.RateAndTag!.IsFocused);

            Assert.True(page.ToggleReaderViewOption("reader.view.hide-media"));
            await page.WaitForReaderViewAsync();
            posts.SelectedItem = Assert.Single(posts.Items.OfType<ArchivePostRow>(), row => row.Id == picture.Id && row.HasMediaHiddenLine);
            Assert.Equal(Texts.T("reader.sidebar.hidden", picture.Id), sidebar.StatusText);
            Assert.False(detail.IsEffectivelyVisible);
            Assert.False(sidebar.Open.IsEffectivelyVisible);

            PostFilterRule rule = new(Guid.NewGuid(), true, PostFilterField.Text, PostFilterMatch.Contains,
                "Text only", PostFilterAction.Stub, false, null, null);
            page.PostFilter.Update(new(1, HiddenPostsAction.Stub, [rule], [], PostFilterStoreState.Ready));
            page.RequestProjectionRebuild();
            await page.WaitForReaderViewAsync();
            posts.SelectedItem = Assert.Single(posts.Items.OfType<ArchivePostRow>(), row => row.Id == text.Id && row.IsStub);
            Assert.Equal(Texts.T("reader.sidebar.hidden", text.Id), sidebar.StatusText);
            Assert.False(detail.IsEffectivelyVisible);
        }
        finally { QuickTagPopover.Current?.Close(); window.Close(); page.EndLifetime(); }
    });

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void FactsPopupIgnoresLegacyStateAndKeepsTagsAvailable(bool mediaPage, bool legacyOff) =>
        BooruComponentDispatcher.Run(async () =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using TempDirectory profile = new();
            using var media = await ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false);
            var thread = RateAndTagWindowFixture.View(media);
            Config settings = new() { MediaSidebarInfo = legacyOff ? "Off" : "Auto",
                DownloadPath = Path.Combine(profile.Path, "downloads"), DownloadsPaused = true, FirstRunSetupVersion = 1,
                ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways, ReaderMediaSidebarMinimumWidth = 800 };
            settings.SaveConfig(profile.Path);
            await RateAndTagWindowFixture.SeedAsync(profile.Path, thread);
            string[] names = Enumerable.Range(1, 8).Select(index => "long_fixture_tag_" + index).ToArray();
            Assert.True(PrivateMediaTagTarget.TryCreate(media.Binding!.Reference, media.Attachment.MediaId,
                media.Attachment.Variant, TransferMediaRole.Original, media.Asset.Sha256, out var target, out _));
            using (ProfileLease lease = ProfileLease.Acquire(profile.Path))
            {
                PrivateTagStore tags = new(profile.Path, lease);
                foreach (string name in names) tags.SetMedia(tags.Define(name).Tag, target, true);
            }
            await using DesktopSessionHost host = new(profile.Path, Array.Empty<IImageBoard>());
            var snapshot = Assert.IsType<PrivateTagStoreSnapshot>(host.GetPrivateTagSnapshot().Snapshot);
            var preferences = ReaderMediaPreferences.From(settings);
            Task ShowEditor(MediaTagSubject subject, Control anchor, Func<bool> current)
            {
                var targetSession = new MediaTagSession(subject, () => new PrivateTagLoadSnapshot(PrivateTagLoadState.Ready, snapshot, null),
                    (_, _, _) => throw new InvalidOperationException("Unexpected tag write."),
                    (_, _, _, _) => throw new InvalidOperationException("Unexpected tag write."));
                QuickTagSession session = new(QuickTagTarget.For(targetSession));
                return QuickTagPopover.Open(anchor, session, "picture.png", new QuickTagPopoverOptions { IsCurrent = current }).Result;
            }
            async Task CheckPopups(ReaderMediaSidebar sidebar)
            {
                await DockedMediaFlyoutTests.CheckFactsAsync(sidebar);
                Assert.True(sidebar.Frame.Focus(NavigationMethod.Tab));
                ContextGestures.Click(SidePanelDesignTests.ById<Button>(sidebar, "ReaderMediaSidebarRateAndTag"));
                await BooruTestSupport.WaitAsync(() => QuickTagPopover.Current?.Surface?.AssignedButtons.Count == names.Length, "all assigned tags in the popup");
                QuickTagPopover opened = QuickTagPopover.Current!;
                Assert.Equal(names.Order(), opened.Surface!.AssignedButtons.Select(chip => snapshot.Find(chip.Tag)!.Name.Display).Order());
                opened.Close();
                Assert.Null(QuickTagPopover.Current);
                Assert.False(settings.MediaSidebarPinned);
            }
            Window window = new() { Width = 1600, Height = 850 };
            Task<ArchiveReader> OpenReader(CancellationToken token) => ArchiveReader.OpenAsync(profile.Path, token);
            if (mediaPage)
            {
                MediaLibraryUserData data = new(snapshot, [], []);
                MediaPage page = new(OpenReader)
                {
                    IsAvailable = true, SavePanelSetting = update => update(settings), ReadUserData = () => data,
                    TagPopoverAsync = (entry, anchor, _, current, _) => ShowEditor(MediaTagSubjects.Of(entry)!, anchor, current)
                };
                try
                {
                    page.ConfigurePanelInfo(preferences);
                    window.Content = page;
                    window.Show();
                    await page.ActivateAsync();
                    page.Grid.SelectedIndex = 0;
                    if (!page.PageLayout.Panel) Click(window, page.PanelToggleButton);
                    await BooruTestSupport.WaitAsync(() => page.IsPanelShown && page.PanelRow != null, "selected Media tile");
                    await page.PanelTask;
                    var sidebar = Assert.IsType<ReaderMediaSidebar>(page.Panel);
                    await CheckPopups(sidebar);
                }
                finally { window.Close(); page.EndLifetime(); }
            }
            else
            {
                ArchivePage page = new(OpenReader, (_, _) => Task.CompletedTask, _ => { }) { IsAvailable = true };
                page.AttachPrivateTags(host);
                page.TagPopoverAsync = (entry, anchor, _, current, _) => ShowEditor(MediaTagSubjects.Of(entry)!, anchor, current);
                bool marked = false;
                List<GalleryEntry> writes = [];
                page.IsArchiveFavorite = _ => marked;
                page.ToggleArchiveFavoriteAsync = entry => { writes.Add(entry); marked = !marked; return Task.CompletedTask; };
                page.SaveReaderMediaSwitches = (update, _) => { update(settings); return Task.CompletedTask; };
                try
                {
                    page.ApplyReaderMediaPreferences(preferences);
                    window.Content = page;
                    window.Show();
                    await page.LoadThreadAsync(thread.Summary.Id);
                    page.FindControl<ListBox>("ArchivePosts")!.SelectedIndex = 0;
                    await page.MediaLoadTask;
                    await page.MediaSidebarTask;
                    ReaderMediaSidebar sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
                    Assert.True(page.IsMediaSidebarShown);
                    await BooruTestSupport.WaitAsync(() =>
                    {
                        window.UpdateLayout();
                        return sidebar.CanUseMediaActions && sidebar.MetadataTask.IsCompleted;
                    }, "the verified Reader picture and its metadata");
                    await CheckPopups(sidebar);
                    Assert.True(sidebar.FavoriteButton.IsEffectivelyEnabled);
                    Click(window, sidebar.FavoriteButton);
                    Assert.Equal(media.Asset.AssetId, Assert.Single(writes).Asset.AssetId);
                    Assert.True(sidebar.FavoriteButton.IsChecked);
                }
                finally { window.Close(); page.EndLifetime(); }
            }
            Assert.Equal(!legacyOff, settings.SidebarFactsVisible);
        });

    [Fact]
    public void ReaderWithoutASavedCopyExplainsItsDisabledFavorite() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using var media = BooruComponentDispatcher.Wait(ArchiveAttachmentMatchingTests.Fixture.CreateAsync(mismatch: false));
        var thread = RateAndTagWindowFixture.View(media);
        using TempDirectory profile = new();
        BooruComponentDispatcher.Wait(RateAndTagWindowFixture.SeedAsync(profile.Path, thread));
        var empty = new MediaAssetSnapshot(media.Directory, MediaManifestStatus.Missing, null, null, []);
        ArchivePage page = new(token => ArchiveReader.OpenAsync(profile.Path, token), (_, _) => Task.CompletedTask,
            _ => { }, (_, _) => Task.FromResult(empty)) { IsAvailable = true };
        int writes = 0;
        page.ToggleArchiveFavoriteAsync = _ => { writes++; return Task.CompletedTask; };
        page.ApplyReaderMediaPreferences(ReaderMediaPreferences.From(new Config {
            ReaderMediaSidebarScope = Config.ReaderMediaSidebarScopeAlways, ReaderMediaSidebarMinimumWidth = 800 }));
        Window window = new() { Width = 1600, Height = 850, Content = page };
        try
        {
            window.Show();
            BooruComponentDispatcher.Wait(page.LoadThreadAsync(thread.Summary.Id));
            page.FindControl<ListBox>("ArchivePosts")!.SelectedIndex = 0;
            BooruComponentDispatcher.Wait(page.MediaLoadTask);
            BooruComponentDispatcher.Wait(page.MediaSidebarTask);
            var sidebar = Assert.IsType<ReaderMediaSidebar>(page.MediaSidebar);
            Assert.True(sidebar.FavoriteButton.IsEffectivelyVisible);
            Assert.False(sidebar.FavoriteButton.IsEffectivelyEnabled);
            Assert.Equal(Texts.T("archive.notSaved"), ToolTip.GetTip(sidebar.FavoriteButton));
            Click(window, sidebar.FavoriteButton);
            Assert.Equal(0, writes);
        }
        finally { window.Close(); page.EndLifetime(); }
    });

    private static void Click(Window window, Control button)
    {
        window.UpdateLayout();
        var point = button.TranslatePoint(new Rect(button.Bounds.Size).Center, window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

}
