using Avalonia.Controls;
using Avalonia.Interactivity;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopSmoke;

internal static class PauseChecks
{
    internal static async Task RunAsync(MainWindow window)
    {
        Button button = window.FindControl<Button>("PauseButton")!;
        MenuItem menu = window.FindControl<MenuItem>("PauseMenuItem")!;
        if (window.SessionHost.IsPaused) await window.SessionHost.SetPausedAsync(false);
        foreach (string language in new[] { "en", "de" })
        {
            Texts.SetLanguage(language);
            await Program.WaitUntilAsync(() => Avalonia.Automation.AutomationProperties.GetName(button) == Texts.T("action.pause") && button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Program.WaitUntilAsync(() => window.SessionHost.IsPaused && button.IsEnabled);
            if (ToolTip.GetTip(window.FindControl<Button>("TitleBarActiveDownloads")!) is not string status
                || status.Split(Environment.NewLine)[0] != Texts.T("shell.paused"))
                throw new InvalidOperationException("The workspace does not show its paused state.");
            if (!Config.LoadConfig().DownloadsPaused || Avalonia.Automation.AutomationProperties.GetName(button) != Texts.T("action.resume")
                || menu.Header?.ToString() != Texts.T("action.resume"))
                throw new InvalidOperationException("Pause is not durably and visibly reflected by the actual shell controls.");
            menu.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Program.WaitUntilAsync(() => !window.SessionHost.IsPaused && button.IsEnabled);
            if (Config.LoadConfig().DownloadsPaused) throw new InvalidOperationException("Resume was not persisted.");
        }
        Texts.SetLanguage("en");
        await PowerUserCommandChecks.RunAsync(window);
    }
}
