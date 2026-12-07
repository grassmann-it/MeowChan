using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop;

namespace MeowChan.DesktopSmoke;

internal static class SmokeActionClick
{
    internal static MenuItem ArchiveViewChoice(ArchivePage page, string layout)
    {
        Button menu = ArchiveMenu(page);
        if (menu.ContextMenu is not { IsOpen: true }) Execute(menu);
        string id = "archive.view." + layout.ToLowerInvariant();
        return menu.ContextMenu!.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, id));
    }

    internal static Button ArchiveMenu(ArchivePage page)
    {
        Button listMenu = page.FindControl<Button>("ArchivePageMenu")!;
        if (listMenu.IsEffectivelyVisible) return listMenu;
        Button readerMenu = page.FindControl<Button>("ArchiveReaderPageMenu")!;
        ActionToolBar bar = page.FindControl<ActionToolBar>("ReaderToolbar")!;
        if (bar.OverflowHost?.Children.Contains(readerMenu) == true)
            bar.More!.IsChecked = true;
        return readerMenu;
    }

    internal static void SetArchiveView(ArchivePage page, string layout) => Execute(ArchiveViewChoice(page, layout));

    // Synthetic routed Click does not run Button.OnClick's ICommand dispatch.
    internal static void Execute(Control control)
    {
        if (control is Button { Command: { } command } button)
        {
            if (button.IsEnabled && command.CanExecute(button.CommandParameter)) command.Execute(button.CommandParameter);
        }
        else if (control is MenuItem { Command: { } itemCommand } item)
        {
            if (item.IsEnabled && itemCommand.CanExecute(item.CommandParameter)) itemCommand.Execute(item.CommandParameter);
        }
        else control.RaiseEvent(new RoutedEventArgs(control switch
        {
            MenuItem => MenuItem.ClickEvent,
            SplitButton => SplitButton.ClickEvent, // the main part of a split button (AP2 saved searches)
            _ => Button.ClickEvent
        }));
    }
}
