using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopSmoke;

internal static class BrandNavigationChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        // Every main page button (also the ones the footer setting hides, Booru by default) plus Settings and More; the page names come from
        // MainPageOrder (Status and Plugins are merged pages, there is no Diagnostics or separate Plugins button any more).
        string[] names = MeowChan.Desktop.Commands.MainPageOrder.CommandIds.Select(MeowChan.Desktop.Commands.MainPageOrder.ControlStem)
            .Concat(new[] { "Settings", "Tools" }).ToArray();
        foreach (string name in names)
        {
            Button button = window.FindControl<Button>(name + "NavigationButton")!;
            bool labeledIcon = button.Content is IconLabel { Icon: Border { OpacityMask: not null }, Text.Length: > 0 };
            // QW-A: a narrow footer shows every page as its icon (tooltip and accessible name stay), not only Downloads, Settings and More.
            bool compactIcon = button.Content is Border { OpacityMask: not null };
            if ((!labeledIcon && !compactIcon) || string.IsNullOrWhiteSpace(AutomationProperties.GetName(button)))
                throw new InvalidOperationException(name + " navigation lacks an icon, visible label or accessible name.");
        }

        Button resume = window.FindControl<Button>("ContinueReadingButton")!;
        if (resume.Content is not Border { OpacityMask: not null }
            || string.IsNullOrWhiteSpace(AutomationProperties.GetName(resume)))
            throw new InvalidOperationException("The header reading action lacks its book icon or accessible name.");
        Button brand = window.FindControl<Button>("BrandAboutButton")!;
        if (!brand.IsEffectivelyVisible || window.FindControl<Image>("WorkspaceLogo")!.Source is not Bitmap)
            throw new InvalidOperationException("The clickable theme-specific header logo is not visible.");
        brand.Focus();
        brand.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Program.WaitUntilAsync(() => window.OwnedWindows.OfType<AboutWindow>().Any(about => about.IsVisible));
        AboutWindow about = window.OwnedWindows.OfType<AboutWindow>().Single();
        about.Close();
        await Program.WaitUntilAsync(() => !about.IsVisible);
        Console.WriteLine("SMOKE brand navigation: " + names.Length + " accessible footer icons, separate accessible header book icon and header-logo About entry passed.");
    }
}
