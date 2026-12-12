using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopSmoke;

/// <summary>Workspace headers share their top inset, including pages whose heading is semantic only.</summary>
internal static class PageTitleOffsetChecks
{
    private const double Tolerance = 1;

    private static readonly (MainWindow.WorkspacePage Page, string NavigationKey, string? Toolbar)[] Pages =
    [
        (MainWindow.WorkspacePage.Downloads, "nav.downloads", "DownloadsIntake"),
        (MainWindow.WorkspacePage.Archive, "nav.archive", null),
        (MainWindow.WorkspacePage.Media, "nav.media", "MediaTitleBar"),
        (MainWindow.WorkspacePage.Tagging, "nav.tagging", null),
        (MainWindow.WorkspacePage.Rules, "nav.rules", null),
        (MainWindow.WorkspacePage.Sources, "nav.sources", "PluginsPageHeader"),
        (MainWindow.WorkspacePage.Status, "nav.status", "StatusPageHeader"),
        (MainWindow.WorkspacePage.Settings, "nav.settings", null)
    ];

    internal static async Task RunAsync(MainWindow window)
    {
        double widthBefore = window.Width, heightBefore = window.Height;
        string modeBefore = window.SessionHost.Config.WorkspaceMode;
        try
        {
            await PresentationChecks.SwitchModeAsync(window, "Advanced");
            Avalonia.Platform.Screen screen = window.Screens.ScreenFromWindow(window)
                ?? throw new InvalidOperationException("The page title smoke has no screen.");
            double frame = Math.Max(0, (window.FrameSize?.Width ?? window.ClientSize.Width) - window.ClientSize.Width);
            double width = Math.Min(1380, Math.Floor(screen.WorkingArea.Width / window.RenderScaling - frame));
            await ResizeAsync(window, Math.Max(window.MinWidth, width), Math.Max(window.MinHeight, 850));

            List<string> failures = [];
            List<(string Page, double Top)> tops = [];
            foreach ((MainWindow.WorkspacePage page, string key, string? toolbarName) in Pages)
            {
                await SmokeNavigation.GoToAsync(window, page);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);
                await Dispatcher.UIThread.InvokeAsync(window.UpdateLayout, DispatcherPriority.Background);

                Control[] visible = window.GetVisualDescendants().OfType<Control>()
                    .Where(control => control.IsEffectivelyVisible && TopLevel.GetTopLevel(control) == window).ToArray();
                string pageName = Texts.T(key);
                Control[] headings = visible.Where(control => AutomationProperties.GetHeadingLevel(control) == 1).ToArray();
                if (headings.Length != 1)
                {
                    failures.Add(page + $": expected one level-one heading, found {headings.Length}");
                    continue;
                }

                Control heading = headings[0];
                var peer = ControlAutomationPeer.CreatePeerForElement(heading);
                if (!peer.IsControlElement() || peer.GetName() != pageName)
                    failures.Add(page + $": accessible heading should be {pageName}, found {peer.GetName()}");
                if (window.Title != pageName + " – MeowChan")
                    failures.Add(page + $": window title is {window.Title}");
                WorkspaceNavigationTab[] selected = visible.OfType<WorkspaceNavigationTab>().Where(tab => tab.IsSelected).ToArray();
                if (selected.Length != 1 || ControlAutomationPeer.CreatePeerForElement(selected[0]) is not ISelectionItemProvider { IsSelected: true })
                    failures.Add(page + ": the footer did not expose a single selected tab");

                Control head = heading;
                if (page == MainWindow.WorkspacePage.Archive)
                {
                    head = visible.OfType<Grid>().Single(control => control.Name == "ArchiveSplit");
                    Button? more = visible.OfType<Button>().SingleOrDefault(button => button.Name is "ArchivePageMenu" or "ArchiveReaderPageMenu");
                    bool menuReachable = more != null
                        ? AutomationProperties.GetName(more) == Texts.T("archive.header.actions")
                        : visible.OfType<ActionToolBar>().SingleOrDefault(bar => bar.Name == "ReaderToolbar") is { } reader
                            && reader.More?.IsEffectivelyVisible == true
                            && reader.OverflowHost?.Children.Any(item => item.Name == "ArchiveReaderPageMenu"
                                && AutomationProperties.GetName(item) == Texts.T("archive.header.actions")) == true;
                    if (heading.Bounds.Height != 0 || heading.Opacity != 0 || !menuReachable)
                        failures.Add(page + ": the archive needs a semantic heading and one named page menu");
                }
                else if (toolbarName != null)
                {
                    Panel toolbar = visible.OfType<Panel>().Single(control => control.Name == toolbarName);
                    Button more = toolbar.Children.OfType<Button>().Single(button => toolbar is PageHeader
                        ? PageHeader.GetRole(button) == PageHeaderRole.More : button.Flyout is MenuFlyout);
                    if (heading.Bounds.Height != 0 || heading.Opacity != 0)
                        failures.Add(page + ": the semantic heading takes up visible space");
                    Button trailing = page == MainWindow.WorkspacePage.Downloads
                        ? toolbar.Children.OfType<Button>().Single(button => button.Name == "AddUrlButton") : more;
                    string actionName = page == MainWindow.WorkspacePage.Status ? Texts.T("status.copySummary") : pageName;
                    if (toolbar.Bounds.Height is <= 0 or > 36 || toolbar is PageHeader { IsStacked: true } || !more.IsEffectivelyVisible
                        || !trailing.IsEffectivelyVisible || Math.Abs(toolbar.Bounds.Width - trailing.Bounds.Right) > Tolerance
                        || (trailing != more && more.Bounds.Right > trailing.Bounds.Left)
                        || AutomationProperties.GetName(more)?.Contains(actionName, StringComparison.Ordinal) != true
                        || toolbar.GetVisualDescendants().OfType<TextBlock>().Any(text =>
                            text.IsEffectivelyVisible && (text.Text == pageName || text.Text == pageName + " …")))
                        failures.Add(page + ": the page actions do not form one named toolbar row");
                    head = toolbar;
                }
                else if (heading.Bounds.Height <= 0 || heading.Opacity == 0)
                {
                    failures.Add(page + ": the plain page heading has no visible height");
                }

                if (page == MainWindow.WorkspacePage.Rules)
                    head = visible.OfType<PageHeader>().Single(control => control.Name == "RulesHeader");

                double top = head.TranslatePoint(default, window)?.Y ?? double.NaN;
                tops.Add((page.ToString(), top));
                Console.WriteLine($"SMOKE page header offset {page}: {top:0.#}");
            }
            if (tops.Count > 1 && (tops.Any(item => !double.IsFinite(item.Top))
                || tops.Max(item => item.Top) - tops.Min(item => item.Top) > Tolerance))
                failures.Add("page headers must start at one height: " + string.Join(", ", tops.Select(item => $"{item.Page} {item.Top:0.#}")));
            if (failures.Count > 0)
                throw new InvalidOperationException("Page headers failed:" + Environment.NewLine + string.Join(Environment.NewLine, failures));
            Console.WriteLine("SMOKE page header offsets and automation: " + tops.Count + " pages passed.");
        }
        finally
        {
            await ResizeAsync(window, widthBefore, heightBefore);
            await PresentationChecks.SwitchModeAsync(window, modeBefore);
        }
    }

    /// <summary>
    /// Requests a client size and waits until the window has it. Setting <c>Width</c> to the value it already holds raises no
    /// change, so the platform never hears it: the footer smoke before this one leaves the property at its restored value while its last native
    /// resize (1400 × 600) is still what the window has, and a plain set-and-wait then waited forever. A request equal to the property is
    /// therefore nudged by one dip first, so every request reaches the platform.
    /// </summary>
    private static async Task ResizeAsync(Window window, double width, double height)
    {
        if (window.WindowState != WindowState.Normal) window.WindowState = WindowState.Normal;
        if (Math.Abs(window.Width - width) < 0.5) window.Width = width + 1;
        if (Math.Abs(window.Height - height) < 0.5) window.Height = height + 1;
        window.Width = width;
        window.Height = height;
        await Program.WaitUntilAsync(() => Math.Abs(window.Bounds.Width - width) <= 1 && Math.Abs(window.Bounds.Height - height) <= 1,
            () => $"bounds={window.Bounds.Size}; requested={width}x{height}; minimum={window.MinWidth}x{window.MinHeight}; state={window.WindowState}");
    }
}
