using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Interfaces;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class DownloadsDockPreviewPolishTests : IDisposable
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    public DownloadsDockPreviewPolishTests()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    public void Dispose()
    {
        Texts.Initialize();
        Texts.SetLanguage("en");
    }

    [Fact]
    public void DuplicateOpeningPostSubjectRuleHidesIdenticalSubjectAndKeepsDistinctSubject()
    {
        Assert.False(MainWindow.ShouldShowInspectorPostSubject(null, "Thread title"));
        Assert.False(MainWindow.ShouldShowInspectorPostSubject("   ", "Thread title"));
        Assert.False(MainWindow.ShouldShowInspectorPostSubject("Bottomless 2.0", "Bottomless 2.0"));
        Assert.False(MainWindow.ShouldShowInspectorPostSubject("  bottomless 2.0  ", "Bottomless 2.0"));
        Assert.True(MainWindow.ShouldShowInspectorPostSubject("Actual OP subject", "#4242"));
        Assert.True(MainWindow.ShouldShowInspectorPostSubject("Actual OP subject", null));
    }

    [Fact]
    public void ApplyingOpeningPostHidesDuplicateSubjectAndShowsDistinctSubjectInInspector() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Layout();

        TextBlock subjectBlock = fixture.Find<TextBlock>("InspectorPostSubject");
        SelectableTextBlock titleBlock = fixture.Find<SelectableTextBlock>("InspectorTitle");
        Assert.Equal("Thread 1", titleBlock.Text);

        InvokeApplyInspectorPosts(window, "  thread 1  ");
        Assert.Equal("  thread 1  ", subjectBlock.Text);
        Assert.False(subjectBlock.IsVisible);

        InvokeApplyInspectorPosts(window, "Distinct opening subject");
        Assert.Equal("Distinct opening subject", subjectBlock.Text);
        Assert.True(subjectBlock.IsVisible);
        return Task.CompletedTask;
    });

    [Fact]
    public void SkeletonCountScalesWithAvailableWidthAndFallsBackToThree()
    {
        Assert.Equal(3, MainWindow.ComputeInspectorMediaSkeletonCount(72, 48, 0));
        Assert.Equal(3, MainWindow.ComputeInspectorMediaSkeletonCount(72, 48, 120));
        Assert.Equal(10, MainWindow.ComputeInspectorMediaSkeletonCount(72, 48, 800));
        Assert.Equal(12, MainWindow.ComputeInspectorMediaSkeletonCount(72, 48, 1500));
        Assert.Equal(6, MainWindow.ComputeInspectorMediaSkeletonCount(72, 6, 1500));
    }

    [Fact]
    public void WideBottomDockMediaLoadingShowsMoreThanThreeSkeletonTiles() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        window.DownloadsDock.SelectTab(MainWindow.DockMediaTab);
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.Layout();

        typeof(MainWindow).GetMethod("SetInspectorMediaNotice", PrivateInstance)!.Invoke(window, ["detail.previewLoading"]);

        ItemsControl skeleton = fixture.Find<ItemsControl>("InspectorMediaSkeleton");
        Assert.True(skeleton.IsVisible);
        int[] items = Assert.IsType<int[]>(skeleton.ItemsSource);
        Assert.True(items.Length > 3);
        Assert.Equal(window.ComputeInspectorMediaSkeletonCount(), items.Length);
        return Task.CompletedTask;
    });

    [Fact]
    public void InspectorDockLinkHasArrowDownWrappingIconTemplateAndStringContent() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        fixture.Layout();

        Button dockLink = fixture.Find<Button>("InspectorDockLink");
        Assert.NotNull(dockLink.ContentTemplate);
        Assert.Equal("arrow-down", IconButtons.KeyOf(dockLink));
        string enLabel = Assert.IsType<string>(dockLink.Content);
        Assert.Equal(Texts.T("bottomDock.openPostsMedia"), enLabel);

        Control built = Assert.IsAssignableFrom<Control>(dockLink.ContentTemplate.Build(dockLink.Content));
        Grid layout = Assert.IsType<Grid>(built);
        TextBlock text = Assert.Single(layout.Children.OfType<TextBlock>());
        Assert.Equal(TextWrapping.Wrap, text.TextWrapping);
        Assert.Equal(enLabel, text.Text);

        Texts.SetLanguage("ru");
        fixture.CallWindow("LocalizeInspectorMedia");
        Assert.Equal("Посты и медиа в нижней панели", Assert.IsType<string>(dockLink.Content));
        Assert.NotNull(dockLink.ContentTemplate);
        return Task.CompletedTask;
    });

    [Fact]
    public void RussianBottomDockTextsAreCompactAndConsistent()
    {
        Texts.SetLanguage("ru");
        string posts = Texts.T("bottomDock.tab.posts");
        string media = Texts.T("bottomDock.tab.media");
        string open = Texts.T("bottomDock.openPostsMedia");

        Assert.Equal("Посты", posts);
        Assert.Equal("Медиа", media);
        Assert.Equal("Посты и медиа в нижней панели", open);
        Assert.False(string.IsNullOrWhiteSpace(posts));
        Assert.False(string.IsNullOrWhiteSpace(media));
        Assert.False(string.IsNullOrWhiteSpace(open));
        Assert.Contains(posts, open, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(media, open, StringComparison.OrdinalIgnoreCase);
    }

    private static void InvokeApplyInspectorPosts(MainWindow window, string? subject)
    {
        ResourceId threadId = new("offline", "a", "1");
        CapturedPost openingPost = new("1", 0, PostFieldPresence.All, Subject: subject, Html: "Opening body");
        ArchivedThreadView view = new(
            new ArchiveThreadSummary(threadId, "https://downloads.invalid/a/thread/1", "Thread 1", "",
                ThreadSourceState.Active, true, DateTimeOffset.UnixEpoch, null, 1, 1),
            [openingPost],
            decimalPostOrder: true);
        InspectorPostProjection projection = InspectorPostProjection.Build(view, null, 24,
            ReaderDateStyle.System, ReaderSpoilerMode.Hide, CancellationToken.None);

        Type stampType = typeof(MainWindow).GetNestedType("InspectorPostStamp", BindingFlags.NonPublic)!;
        Type readType = typeof(MainWindow).GetNestedType("InspectorPostRead", BindingFlags.NonPublic)!;
        object stamp = Activator.CreateInstance(stampType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [new MainWindow.InspectorCaptureStamp(1, threadId, null), CompiledPostFilters.Empty, 24,
                ReaderDateStyle.System, ReaderSpoilerMode.Hide, "en", false], null)!;
        object read = Activator.CreateInstance(readType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [stamp, view, true, projection, null], null)!;

        typeof(MainWindow).GetMethod("ApplyInspectorPosts", PrivateInstance)!.Invoke(window, [read, ReaderSpoilerMode.Hide]);
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
