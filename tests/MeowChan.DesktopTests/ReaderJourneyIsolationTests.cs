using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.DesktopSmoke;
using MeowChan.Interfaces;
using MeowChan.Persistence;
using Semi.Avalonia.DataGrid;
using ArchiveCatalog = MeowChan.Archive.ArchiveCatalog;

namespace MeowChan.DesktopTests;

// Source/selector contracts only, not evidence that native GUI journeys passed.
[Collection("Avalonia global state")]
public sealed class ReaderJourneyIsolationTests
{
    [Theory]
    [InlineData("reader-owned-navigation")]
    [InlineData("reader-gallery-roundtrip")]
    [InlineData("reader-list-gallery-return")]
    [InlineData("video-lifecycle")]
    [InlineData("window-minimum")]
    public void EachJourneyIsOneIndependentReaderAlternative(string id)
    {
        SmokeScenario entry = Assert.Single(SmokeScenarios.All, entry => entry.Id == id);
        Assert.Equal("--reader-ux", entry.Group);
        Assert.Null(entry.NightlySkip);
        Assert.Empty(entry.NightlyEnvironment);
        var invocation = SmokeScenarios.Invocation(entry);
        Assert.Equal(new[] { "--reader-ux" }, invocation.Args);
        Assert.Equal(new[] { entry.Selector + "=1" }, invocation.Environment);
        Dictionary<string, string?> env = new() { [entry.Selector] = "1" };
        Assert.Null(SmokeSelectors.Check(invocation.Args, env, false, out _, out _));
        Assert.Equal(id, SmokeScenarios.ReaderAlternative(name => env.GetValueOrDefault(name)));
        SmokeScenario mode = Assert.Single(SmokeScenarios.All, entry => entry.Id == "reader-ux");
        Assert.StartsWith("reader-ux scoped " + id + ":", mode.Pass!(name => env.GetValueOrDefault(name)));
        Assert.Equal(SmokeScenarios.NormalPass, mode.Pass!(_ => null));
        env["MEOWCHAN_READER_RETURNS_ONLY"] = "1";
        Assert.NotNull(SmokeSelectors.Check(invocation.Args, env, false, out _, out _));
    }

    [Theory]
    [InlineData("MEOWCHAN_GALLERY_TRANSITION_REVIEW", "observe")]
    [InlineData("MEOWCHAN_GALLERY_TRANSITION_REVIEW", "1")]
    [InlineData("MEOWCHAN_GALLERY_HELP_REVIEW", "observe")]
    [InlineData("MEOWCHAN_GALLERY_HELP_REVIEW", "1")]
    public void ObservationalReviewCannotOverrideASelectedReaderJourney(string review, string value)
    {
        foreach (SmokeScenario entry in SmokeScenarios.All.Where(entry => entry.Group == "--reader-ux"))
        {
            Dictionary<string, string?> env = new() { [entry.Selector] = "1", [review] = value };
            Assert.Contains("cannot be combined", SmokeSelectors.Check(["--reader-ux"], env, false, out _, out _)!);
        }
        Dictionary<string, string?> debug = new() { [review] = value };
        Assert.Null(SmokeSelectors.Check(["--reader-ux"], debug, false, out _, out _));
    }

    [Fact]
    public void PlainReaderRemainsUnsplitAndSelectedReaderReturnsBeforeOuterChecks()
    {
        Assert.Null(SmokeScenarios.ReaderAlternative(_ => null));
        string source = Read("Program.cs");
        int selected = source.IndexOf("if (readerAlternative != null && readerAlternative != \"gallery-close\")", StringComparison.Ordinal);
        int lifecycle = source.IndexOf("await RunOptionalCheckAsync(\"VideoLifecycleChecks\")", selected, StringComparison.Ordinal);
        string isolated = source[selected..lifecycle];
        Assert.Contains("await SmokeScenarios.RunReaderAlternativeAsync(readerAlternative, mainWindow);", isolated);
        Assert.Contains("_checksPassed = true;", isolated);
        Assert.Contains("RequestSmokeExit(mainWindow);", isolated);
        Assert.Contains("if (OperatingSystem.IsMacOS()) mainWindow.RequestMacQuit();", source);
        Assert.Contains("else mainWindow.Close();", source);
        Assert.Contains("return;", isolated);
        Assert.Contains("await WindowMinimumChecks.RunAsync(mainWindow);", source[lifecycle..]);
        Assert.Contains("if (videoFixture) await VideoGalleryChecks.RunAsync(mainWindow);", source[lifecycle..]);
        Assert.Contains("await GalleryCloseChecks.RunAsync(mainWindow, videoFixture,", source[lifecycle..]);
    }

    // Owned navigation behavior: arrows start on the focused post card (1.1.2 FOK-3), move continuously
    // across the former 50-post page break without replacing ItemsSource, step between threads in the
    // frozen reader scope and stop cleanly at the final thread without wrapping.
    [Fact]
    public void OwnedReaderKeyboardNavigationKeepsContinuousListAndStopsAtFrozenThreadEnd() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Avalonia.Application.Current!.Styles.Insert(1, new DataGridSemiTheme());
        using TempDirectory temp = new();
        ResourceId t0 = new("4chan", "g", "1000");
        ResourceId t1 = new("4chan", "g", "1001");
        ResourceId t2 = new("4chan", "g", "1002");
        BooruComponentDispatcher.Wait(SeedAsync());

        ArchivePage page = new(token => ArchiveReader.OpenAsync(temp.Path, token), (_, _) => Task.CompletedTask, _ => { })
            { IsAvailable = true };
        Window window = new() { Width = 1440, Height = 840 };
        try
        {
            page.SetReaderScope([t0, t1, t2]);
            BooruComponentDispatcher.Wait(page.LoadThreadAsync(t0));
            window.Content = page.DetachReader();
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            Layout();

            ListBox posts = page.FindControl<ListBox>("ArchivePosts")!;
            object? postRows = posts.ItemsSource;
            BooruComponentDispatcher.Wait(page.FocusPostAsync("1049"));
            Layout();
            FocusCurrentPost(posts);

            Press(PhysicalKey.ArrowDown);
            Assert.Equal("1050", page.CurrentReaderPostId);
            Assert.Same(postRows, posts.ItemsSource);

            Press(PhysicalKey.ArrowUp);
            Assert.Equal("1049", page.CurrentReaderPostId);

            FocusCurrentPost(posts);
            Press(PhysicalKey.ArrowRight);
            Assert.Equal(t1, page.CurrentThread?.Summary.Id);

            FocusCurrentPost(posts);
            Press(PhysicalKey.ArrowLeft);
            Assert.Equal(t0, page.CurrentThread?.Summary.Id);

            BooruComponentDispatcher.Wait(page.LoadThreadAsync(t2));
            Layout();
            FocusCurrentPost(posts);
            Button nextThread = page.FindControl<Button>("ReaderNextThread")!;
            Assert.False(nextThread.IsEnabled);
            Press(PhysicalKey.ArrowRight);
            Assert.Equal(t2, page.CurrentThread?.Summary.Id);
            Assert.False(nextThread.IsEnabled);
        }
        finally
        {
            page.EndLifetime();
            window.Close();
        }

        async Task SeedAsync()
        {
            using ProfileLease lease = ProfileLease.Acquire(temp.Path);
            await using ArchiveCatalog archive = await ArchiveCatalog.OpenAsync(temp.Path, lease);
            foreach (ResourceId id in new[] { t0, t1, t2 })
            {
                int start = int.Parse(id.Thread!, System.Globalization.CultureInfo.InvariantCulture);
                int postCount = id == t0 ? 55 : 2;
                CapturedPost[] posts = Enumerable.Range(start, postCount)
                    .Select((num, ordinal) => new CapturedPost(num.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ordinal, PostFieldPresence.All, Html: "Reader post " + num))
                    .ToArray();
                await archive.CaptureAsync(new CapturedThreadSnapshot(id, "https://offline.invalid/g/thread/" + id.Thread,
                    "Thread " + id.Thread, ThreadSourceState.Archived, DateTimeOffset.UnixEpoch, temp.Path, posts));
            }
        }

        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
        }

        void FocusCurrentPost(ListBox list)
        {
            Assert.NotNull(list.SelectedItem);
            list.ScrollIntoView(list.SelectedItem);
            Layout();
            Control card = Assert.IsAssignableFrom<Control>(list.ContainerFromItem(list.SelectedItem));
            Assert.True(card.Focus());
            Assert.Same(card, window.FocusManager!.GetFocusedElement());
        }

        void Press(PhysicalKey key)
        {
            window.KeyPressQwerty(key, RawInputModifiers.None);
            window.KeyReleaseQwerty(key, RawInputModifiers.None);
            BooruComponentDispatcher.Wait(page.ReaderNavigationTask);
            Layout();
        }
    });

    [Fact]
    public void FreshSetupUsesRealQueryAndReaderRatherThanAssertedState()
    {
        string source = Read("ReaderUxChecks.cs");
        string setup = source[source.IndexOf("internal static async Task RunJourneyAsync", StringComparison.Ordinal)..source.IndexOf("    private static async Task CheckOwnedNavigationAsync", StringComparison.Ordinal)];
        Assert.Contains("await page.ApplySearchAsync();", setup);
        Assert.Contains("Click(page.FindControl<Button>(\"ArchiveReadPosts\")!);", setup);
        Assert.Contains("await page.MediaLoadTask;", setup);
        Assert.DoesNotContain("RestoreState", setup);
        Assert.DoesNotContain("LoadThreadAsync", setup);
        Assert.DoesNotContain("FocusPostAsync", setup);
        Assert.DoesNotContain("catch", setup);
        Assert.Equal(3, System.Text.RegularExpressions.Regex.Matches(setup, "case \\\"reader-").Count);
    }

    [Theory]
    [InlineData("gif-playback-core", "GifPlaybackChecks.RunPlaybackAsync(mainWindow)")]
    [InlineData("gif-successors", "GifPlaybackChecks.RunSuccessorsAsync(mainWindow)")]
    [InlineData("gif-verified-failures", "GifPlaybackChecks.RunVerifiedFailuresAsync(mainWindow)")]
    [InlineData("gif-reader-association", "GifPlaybackChecks.RunReaderAssociationAsync(mainWindow)")]
    [InlineData("gif-ownership", "GifOwnershipChecks.RunAsync(mainWindow)")]
    [InlineData("gallery-errors-retirement-clip", "GalleryErrorInteractionChecks.RunRetirementClipAsync(mainWindow)")]
    [InlineData("gallery-errors-layout-roots", "GalleryErrorInteractionChecks.RunLayoutRootsAsync(mainWindow)")]
    [InlineData("gallery-errors-notifications", "GalleryErrorInteractionChecks.RunNotificationsAsync(mainWindow)")]
    [InlineData("gallery-errors-failure-reader-return", "GalleryErrorInteractionChecks.RunFailureReaderReturnAsync(mainWindow)")]
    public void HelperJourneysHaveIndependentRequiredRootsAndExactBindings(string id, string call)
    {
        SmokeScenario entry = Assert.Single(SmokeScenarios.All, entry => entry.Id == id);
        Assert.Equal(SmokeScenarioKind.Root, entry.Kind);
        Assert.Equal("MEOWCHAN_" + id.ToUpperInvariant().Replace('-', '_') + "_ONLY", entry.Selector);
        Assert.Empty(entry.Requires);
        Assert.Null(entry.NightlySkip);
        var invocation = SmokeScenarios.Invocation(entry);
        Assert.Empty(invocation.Args);
        Assert.Contains(entry.Selector + "=1", invocation.Environment);
        Assert.Contains(entry.NightlyEnvironment, item => item.StartsWith("MEOWCHAN_VIDEO_FIXTURE="));
        if (id.StartsWith("gif-"))
            Assert.Contains(entry.NightlyEnvironment, item => item.StartsWith("MEOWCHAN_MP4_FIXTURE="));
        else
            Assert.Contains(SmokeScenarios.FunctionalAudio, entry.NightlyEnvironment);
        Assert.Contains("[\"" + id + "\"] = new(SmokeStage.Ready, mainWindow => " + call + ")", Read("SmokeScenarios.Runs.cs"));
    }

    [Fact]
    public void ReaderOuterScopesBindOnlyTheirRequiredChecks()
    {
        string source = Read("SmokeScenarios.Runs.cs");
        string dispatch = source[source.IndexOf("internal static Task RunReaderAlternativeAsync", StringComparison.Ordinal)..source.IndexOf("    // Exactly the Root", StringComparison.Ordinal)];
        Assert.Contains("\"video-lifecycle\" => VideoLifecycleChecks.RunAsync(),", dispatch);
        Assert.Contains("\"window-minimum\" => WindowMinimumChecks.RunAsync(window),", dispatch);
        Assert.Contains("=> ReaderUxChecks.RunJourneyAsync(window, id)", dispatch);
        Assert.DoesNotContain("GalleryCloseChecks", dispatch);
        Assert.Equal("\"dock-video-opening\" => VideoGalleryChecks.RunAsync(window),",
            Assert.Single(dispatch.Split('\n'), line => line.Contains("VideoGalleryChecks", StringComparison.Ordinal)).Trim());
        Assert.DoesNotContain("catch", dispatch);
    }

    private static string Read(string file, [CallerFilePath] string path = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "../MeowChan.DesktopSmoke", file));
}
