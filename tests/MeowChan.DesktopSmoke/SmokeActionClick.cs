using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopSmoke;

internal static class SmokeActionClick
{
    internal static MenuItem ArchiveViewChoice(ArchivePage page, string layout) => ArchiveViewChoice(OpenArchiveMenu(page), layout);

    private static MenuItem ArchiveViewChoice(ItemsControl menu, string layout)
    {
        string id = "archive.view." + layout.ToLowerInvariant();
        return menu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, id));
    }

    internal static ItemsControl OpenArchiveMenu(ArchivePage page)
    {
        Button listMenu = page.FindControl<Button>("ArchivePageMenu")!;
        Button readerMenu = page.FindControl<Button>("ArchiveReaderPageMenu")!;
        if (listMenu.IsEffectivelyVisible) return OpenButtonMenu(listMenu);
        ActionToolBar bar = page.FindControl<ActionToolBar>("ReaderToolbar")!;
        return bar.IsInOverflow(readerMenu) ? OpenToolbarSubmenu(bar, readerMenu) : OpenButtonMenu(readerMenu);
    }

    internal static MenuItem OpenToolbarSubmenu(ActionToolBar bar, Control source)
    {
        bar.More!.IsChecked = true;
        var submenu = (CascadingMenu)bar.OverflowPresentation(source);
        submenu.ApplyTemplate();
        submenu.Row.ApplyTemplate();
        submenu.Row.Open();
        return submenu.Row;
    }

    internal static bool IsOpen(ItemsControl menu) => menu is ContextMenu { IsOpen: true } or MenuItem { IsSubMenuOpen: true };

    internal static void Close(ItemsControl menu)
    {
        if (menu is ContextMenu context) context.Close();
        if (menu is MenuItem row)
        {
            row.Close();
            if (row.GetLogicalAncestors().OfType<ActionToolBar>().FirstOrDefault()?.More is { } more)
                more.IsChecked = false;
        }
    }

    private static ContextMenu OpenButtonMenu(Button button)
    {
        if (button.ContextMenu is not { IsOpen: true }) Execute(button);
        return button.ContextMenu!;
    }

    internal static void SetArchiveView(ArchivePage page, string layout)
    {
        ItemsControl menu = OpenArchiveMenu(page);
        // A real click closes the menu it was made in; a synthetic one leaves its light-dismiss layer over the page.
        try { Execute(ArchiveViewChoice(menu, layout)); }
        finally { Close(menu); }
    }

    // Synthetic routed Click does not run Button.OnClick's ICommand dispatch.
    internal static void Execute(Control control)
    {
        if (control is Button { Command: { } command } button)
        {
            if (button.IsEnabled && command.CanExecute(button.CommandParameter)) command.Execute(button.CommandParameter);
        }
        else control.RaiseEvent(new RoutedEventArgs(control switch
        {
            MenuItem => MenuItem.ClickEvent,
            SplitButton => SplitButton.ClickEvent, // the main part of a split button (AP2 saved searches)
            _ => Button.ClickEvent
        }));
    }
}
