using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Motion;
using MeowChan.Rules;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class RulesColumnAlignmentTests
{
    // The body scrolls and reserves the scrollbar gutter; the footer must stand on the same column.
    [Fact]
    public void TheFooterStandsOnTheContentColumnOfAWideRulesPage() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory temp = new();
        new Config
        {
            DownloadPath = Path.Combine(temp.Path, "media"), FirstRunSetupVersion = 1,
            AutomaticUpdateChecks = false, WorkspaceMode = "Advanced"
        }.SaveConfig(temp.Path);
        await using DesktopSessionHost session = new(temp.Path, []);
        await using MainWindow window = new(session)
        {
            Width = 1440, Height = 900, Classes = { MotionPolicy.OffClass },
            ProfileRegistryPath = Path.Combine(temp.Path, "profiles.json")
        };
        window.Show();
        window.PlatformImpl!.Activated?.Invoke();
        await window.StartupTimingRestoreTask.WaitAsync(BooruComponentDispatcher.Cancellation);
        window.FindControl<Button>("RulesNavigationButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        window.RulesPage.EditScope(MediaRuleScope.Global);
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();

        Rect content = In(window.RulesPage.FindControl<Control>("RulesContent")!);
        Rect header = In(window.RulesPage.FindControl<Control>("RulesHeader")!);
        Rect footer = In(window.RulesPage.FindControl<Control>("RulesFooter")!);
        Assert.Equal(880, content.Width, precision: 0);
        Assert.InRange(Math.Abs(header.Left - content.Left), 0, 1);
        Assert.InRange(Math.Abs(footer.Left - content.Left), 0, 1);
        Assert.InRange(Math.Abs(footer.Right - content.Right), 0, 1);

        Rect In(Control control) => new(control.TranslatePoint(default, window)!.Value, control.Bounds.Size);
    });
}
