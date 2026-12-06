using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.VisualTree;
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

        SelectableTextBlock titleBlock = fixture.Find<SelectableTextBlock>("InspectorTitle");
        Assert.Equal("Thread 1", titleBlock.Text);

        InvokeApplyInspectorPosts(window, "  thread 1  ");
        ListBox posts = fixture.Find<ListBox>("InspectorRecentList");
        Assert.Null(Assert.IsType<InspectorRecentPost>(Assert.Single(posts.Items)).Subject);

        InvokeApplyInspectorPosts(window, "Distinct opening subject");
        fixture.Layout();
        Assert.Equal("Distinct opening subject", Assert.IsType<InspectorRecentPost>(Assert.Single(posts.Items)).Subject);
        TextBlock subject = posts.GetVisualDescendants().OfType<TextBlock>().Single(block => block.Name == "RecentPostSubject");
        Assert.True(subject.IsEffectivelyVisible);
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
    public void WideDetailsMediaLoadingShowsMoreThanThreeSkeletonTiles() => RunWithGrid(fixture =>
    {
        MainWindow window = fixture.Window;
        fixture.ShowThreads([Thread(1)]);
        fixture.Select(1);
        fixture.CallWindow("OpenWorkspaceDetails");
        fixture.Find<Grid>("WorkspaceContentGrid").ColumnDefinitions[2].Width = new GridLength(560);
        fixture.Find<TabControl>("InspectorPreviewTabs").SelectedIndex = 1;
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
    public void DetailsTabsFollowTheLanguageAndKeepAccessibleNames() => RunWithGrid(fixture =>
    {
        Texts.SetLanguage("ru");
        fixture.CallWindow("LocalizeInspectorMedia");

        foreach (var (name, label) in new[] { ("InspectorPostTab", "Посты"), ("InspectorMediaTab", "Медиа"),
            ("InspectorRepliesTab", Texts.T("detail.repliesLabel")) })
        {
            TabItem tab = fixture.Find<TabItem>(name);
            Assert.Equal(label, Assert.IsType<TextBlock>(tab.Header).Text);
            Assert.Equal(label, AutomationProperties.GetName(tab));
        }
        Assert.Null(fixture.Window.FindControl<Control>("InspectorDockLink"));
        return Task.CompletedTask;
    });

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
                ReaderDateStyle.System, ReaderSpoilerMode.Hide, "en", false, null], null)!;
        object read = Activator.CreateInstance(readType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null, [stamp, view, true, projection, null], null)!;

        typeof(MainWindow).GetMethod("ApplyInspectorPosts", PrivateInstance)!.Invoke(window, [read, ReaderSpoilerMode.Hide]);
    }

    private static void RunWithGrid(Func<DownloadWindowFixture, Task> exercise) =>
        Run(exercise, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));
}
