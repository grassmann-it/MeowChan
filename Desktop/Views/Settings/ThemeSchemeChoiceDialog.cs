using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Views.Settings;

/// <summary>
/// TS-02: the small modal list shown when a theme file holds several color schemes (a Windows Terminal <c>settings.json</c>).
/// It lists the scheme names and answers the index of the chosen one, or null for Cancel, Escape and ×. Nothing is imported
/// until the person has chosen.
/// </summary>
internal static class ThemeSchemeChoiceDialog
{
    internal sealed record Parts(Window Window, ListBox List, Button Accept, Button Cancel);

    internal static Parts Build(IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        Window window = DialogWindow.Create(Texts.T("settings.userThemes.schemeTitle"), DialogSize.M, modal: true, heightToContent: true);
        TextBlock intro = new()
        {
            Text = Texts.T("settings.userThemes.schemeIntro", names.Count),
            TextWrapping = TextWrapping.Wrap,
            [!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogError")
        };
        intro.Classes.Add("workspace-help");
        ListBox list = new()
        {
            ItemsSource = names, SelectedIndex = 0, MaxHeight = 280,
            [!Layoutable.MarginProperty] = new DynamicResourceExtension("Workspace.Inset.DialogBody")
        };
        Button cancel = new() { Content = Texts.T("settings.cancel") };
        Button accept = new() { Content = Texts.T("settings.userThemes.schemeAccept") };
        accept.Classes.Add("primary");
        AutomationProperties.SetAutomationId(window, "ThemeSchemeChoice");
        AutomationProperties.SetAutomationId(list, "ThemeSchemeChoice.list");
        AutomationProperties.SetName(list, Texts.T("settings.userThemes.schemeTitle"));
        AutomationProperties.SetAutomationId(accept, "ThemeSchemeChoice.accept");
        StackPanel body = new() { Children = { intro, list } };
        DialogWindow.Frame(window, DialogFrame.Build(header: null, body, DialogFooter.Build(accept, new Control[] { cancel })), modal: true);
        accept.Click += (_, _) => Answer(window, list);
        cancel.Click += (_, _) => window.Close(null);
        list.DoubleTapped += (_, _) => Answer(window, list);
        window.Opened += (_, _) => list.Focus();
        DialogEscape.Attach(window, close: () => window.Close(null));
        return new Parts(window, list, accept, cancel);
    }

    private static void Answer(Window window, ListBox list)
    {
        int? index = list.SelectedIndex >= 0 ? list.SelectedIndex : null;
        window.Close(index);
    }

    /// <summary>Asks the person; the index of the chosen scheme, or null when they cancelled. Runs on the UI thread.</summary>
    internal static async Task<int?> ChooseAsync(Window owner, IReadOnlyList<string> names)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return await Build(names).Window.ShowDialog<int?>(owner);
    }
}
