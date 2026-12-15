using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

/// <summary>
/// Downloads offers "Confirm storage location" in the "⋯" menu beside Add and in the thread list's context menu; the page
/// has no button row under the URL field (Tom, 05.12.2026).
/// </summary>
[Collection("Localization")]
public sealed class DownloadsStorageConfirmationMenuTests
{
    private static string Url(long id) => "https://downloads.invalid/a/thread/" + id;

    [Fact]
    public void StorageProgressFollowsLanguageChangesWithTheSameCount()
    {
        string previous = Texts.Language;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
            var count = (1234, 5678);
            Texts.SetLanguage("de");
            Assert.EndsWith(" 1.234/5.678", MainWindow.StorageProgressText(count));
            Texts.SetLanguage("en");
            Assert.EndsWith(" 1,234/5,678", MainWindow.StorageProgressText(count));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = culture;
            Texts.SetLanguage(previous);
        }
    }

    [Fact]
    public void IntakeMenuEntryCountsTheWaitingThreadsAndIsDisabledWithoutAny() => Run(fixture =>
    {
        MainWindow window = fixture.Window;
        Assert.Null(window.FindControl<Control>("StorageConfirmationBar"));
        Assert.Null(window.FindControl<Control>("ConfirmStorageButton"));

        Button anchor = fixture.Find<Button>("DownloadsIntakeMenuButton");
        MenuFlyout menu = Assert.IsType<MenuFlyout>(anchor.Flyout);
        MenuItem entry = Assert.Single(menu.Items.OfType<MenuItem>(),
            item => AutomationProperties.GetAutomationId(item) == "DownloadsConfirmStorage");
        Assert.Same(window.ConfirmStorageMenuItem, entry);
        Assert.Same(entry, menu.Items.OfType<MenuItem>().Last());

        menu.ShowAt(anchor);
        Assert.True(menu.IsOpen);
        Assert.Equal(Texts.T("work.confirmLocation"), entry.Header);
        Assert.False(entry.IsEnabled);
        Assert.Equal(Texts.T("work.storageNothing"), AutomationProperties.GetHelpText(entry));
        Assert.True(ToolTip.GetShowOnDisabled(entry));
        Assert.Equal("folder-check", MenuIcons.KeyOf(entry));
        menu.Hide();

        Dictionary<string, long> waiting = new() { [Url(1)] = 1, [Url(2)] = 1 };
        window.StorageCandidatesForTests = () => waiting;
        menu.ShowAt(anchor);
        string label = Texts.T("work.confirmLocation") + " (2)";
        Assert.Equal(label, entry.Header);
        Assert.Equal(label, AutomationProperties.GetName(entry));
        Assert.True(entry.IsEnabled);
        Assert.Equal(Texts.T("work.adoptStorage"), AutomationProperties.GetHelpText(entry));
        Assert.Equal("folder-check", MenuIcons.KeyOf(entry));
        menu.Hide();

        waiting.Clear();
        menu.ShowAt(anchor);
        Assert.Equal(Texts.T("work.confirmLocation"), entry.Header);
        Assert.False(entry.IsEnabled);
        menu.Hide();
        return Task.CompletedTask;
    });

    [Fact]
    public void ThreadMenuOffersTheConfirmationOnlyForWaitingThreadsOfTheSelection() =>
        Run(fixture =>
        {
            long[] ids = [1, 2, 3];
            fixture.ShowThreads(ids.Select(id => Thread(id)).ToArray());
            fixture.Select(ids);
            ContextMenu menu = OpenMenu(fixture);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, MainWindow.StorageConfirmationMenuId));
            menu.Close();
            fixture.Layout();

            // Thread 99 waits too, but is not part of the selection.
            fixture.Window.StorageCandidatesForTests = () => new Dictionary<string, long> { [Url(1)] = 1, [Url(3)] = 1, [Url(99)] = 1 };
            menu = OpenMenu(fixture);
            MenuItem confirm = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, MainWindow.StorageConfirmationMenuId));
            string subset = Texts.T("selection.actionSubset", Texts.T("work.confirmLocation"), 2, 3);
            Assert.Equal(subset, confirm.Header);
            Assert.Equal(subset, AutomationProperties.GetName(confirm));
            Assert.True(confirm.Command!.CanExecute(null));
            Assert.Equal("folder-check", MenuIcons.KeyOf(confirm));
            string?[] tags = menu.Items.OfType<MenuItem>().Select(item => item.Tag as string).ToArray();
            Assert.Equal(Array.IndexOf(tags, "watch.retry-media") + 1, Array.IndexOf(tags, MainWindow.StorageConfirmationMenuId));
            menu.Close();
            fixture.Layout();

            fixture.Select(3);
            menu = OpenMenu(fixture);
            confirm = Assert.Single(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, MainWindow.StorageConfirmationMenuId));
            Assert.Equal(Texts.T("work.confirmLocation"), confirm.Header);
            menu.Close();
            fixture.Layout();

            fixture.Select(2);
            menu = OpenMenu(fixture);
            Assert.DoesNotContain(menu.Items.OfType<MenuItem>(), item => Equals(item.Tag, MainWindow.StorageConfirmationMenuId));
            menu.Close();
            return Task.CompletedTask;
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));

    private static ContextMenu OpenMenu(DownloadWindowFixture fixture)
    {
        MainWindow window = fixture.Window;
        DataGrid grid = fixture.Threads;
        Assert.True(grid.Focus());
        window.KeyPress(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        window.KeyRelease(Key.F10, RawInputModifiers.Shift, PhysicalKey.F10, null);
        fixture.Layout();
        ContextMenu menu = grid.ContextMenu!;
        Assert.True(menu.IsOpen);
        return menu;
    }
}
