using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopSmoke;

internal static class PageHeaderHelpChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        await using WorkViewBooruChecks booru = new(window);
        await booru.InitializeAsync();
        foreach (string language in new[] { "en", "de" })
        {
            await FooterNavigationChecks.PersistLanguageAsync(window, language);
            await SmokeNavigation.GoToAsync(window, MainWindow.WorkspacePage.Sources);
            SourcesPage sources = (SourcesPage)window.FindControl<ContentControl>("SourcesPageHost")!.Content!;
            await sources.ActivateAsync(SourcesPluginsFilter.Sources);
            await CheckSizesAsync(window, "sources", "PluginsMoreButton", "PluginsHelpButton");
            await sources.ActivateAsync(SourcesPluginsFilter.AllPlugins);
            await CheckSizesAsync(window, "plugins", "PluginsMoreButton", "PluginsHelpButton");

            await WorkViewBooruChecks.EnterAsync(window);
            BooruPage booruPage = window.BooruPageForTests!;
            await booruPage.ActivateAsync();
            // The watcher tab supplies a catalog action for the page menu in Barebones.
            booruPage.View.ApplyWorkView(WorkView.Barebones, viewChanged: true);
            booruPage.View.ShowWatchers();
            await CheckSizesAsync(window, "booru", "BooruMore", BooruWorkbenchView.SearchHelpName);
        }
    }

    private static async Task CheckSizesAsync(MainWindow window, string page, string moreId, string helpId)
    {
        await Program.WaitUntilAsync(() => window.GetVisualDescendants().OfType<Button>()
            .Any(button => button.IsEffectivelyVisible && button.IsEffectivelyEnabled && HasAutomationId(button, moreId)),
            () => $"{page}: More did not become usable.");
        foreach (double width in new[] { 1380, Math.Ceiling(window.MinWidth) })
        {
            await WorkViewCaptures.ResizeAsync(window, width, Math.Max(600, Math.Ceiling(window.MinHeight)));
            window.UpdateLayout();
            Check(window, page, moreId, helpId);
            Program.CaptureWindow(window, $"smoke-header-help-{page}-{Texts.Language}-{width:0}.png");
        }
    }

    private static void Check(MainWindow window, string page, string moreId, string helpId)
    {
        HelpButton help = window.GetVisualDescendants().OfType<HelpButton>()
            .Single(button => button.IsEffectivelyVisible && HasAutomationId(button, helpId));
        bool booru = page == "booru";
        Panel header = booru
            ? help.GetVisualAncestors().OfType<Panel>().First(panel => panel.Name == "BooruPageToolbar")
            : help.GetVisualAncestors().OfType<PageHeader>().First();
        Button[] buttons = header.GetVisualDescendants().OfType<Button>().ToArray();
        Button more = buttons.Single(button => HasAutomationId(button, moreId));
        Panel actions = booru ? (Panel)help.GetVisualParent()!
            : header.Children.OfType<Panel>().Single(panel => PageHeader.GetRole(panel) == PageHeaderRole.Actions);
        Rect helpBounds = BoundsIn(help, header);
        Rect moreBounds = BoundsIn(more, header);
        Require(helpBounds.Width > 0, $"{page}: Help has no width.");
        Require(more.IsEffectivelyVisible && moreBounds.Width > 0 && Math.Abs(header.Bounds.Width - moreBounds.Right) <= 0.5,
            $"{page}: More {moreBounds} is off the right edge of the {header.Bounds.Width} dip header.");
        Button lastAction = booru ? more : help;
        Require(ReferenceEquals(actions.Children[^1], lastAction), $"{page}: {lastAction.Name} is no longer the final action.");
        Require(Array.IndexOf(buttons, help) < Array.IndexOf(buttons, more), $"{page}: Help and More are out of keyboard order.");
        Require(helpBounds.Right <= moreBounds.Left + 0.5 && Math.Abs(helpBounds.Center.Y - moreBounds.Center.Y) <= 0.5,
            $"{page}: Help {helpBounds} and More {moreBounds} are out of visual order.");
        if (booru)
        {
            Button watchers = buttons.Single(button => HasAutomationId(button, BooruWorkbenchView.OpenWatchersName));
            Rect watchersBounds = BoundsIn(watchers, header);
            Require(Array.IndexOf(buttons, watchers) < Array.IndexOf(buttons, help)
                && watchersBounds.Right <= helpBounds.Left && Math.Abs(watchersBounds.Center.Y - helpBounds.Center.Y) <= 0.5,
                $"{page}: Watchers and Help are out of visual or keyboard order.");
        }

        IFocusManager focus = window.FocusManager!;
        IInputElement? previous = focus.GetFocusedElement();
        try
        {
            Require(help.Focus() && focus.TryMoveFocus(NavigationDirection.Next) && more.IsFocused,
                $"{page}: Tab from Help did not reach More.");
            Require(focus.TryMoveFocus(NavigationDirection.Previous) && help.IsFocused,
                $"{page}: Shift+Tab from More did not reach Help.");
        }
        finally { previous?.Focus(); }
    }

    private static bool HasAutomationId(Control control, string id) =>
        ControlAutomationPeer.CreatePeerForElement(control)?.GetAutomationId() == id;

    private static Rect BoundsIn(Control control, Panel header) => new(
        control.TranslatePoint(default, header) ?? throw new InvalidOperationException($"{control.Name} is outside the header."),
        control.Bounds.Size);

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
