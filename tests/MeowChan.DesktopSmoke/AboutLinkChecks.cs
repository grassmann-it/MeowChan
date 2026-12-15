using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan;
using MeowChan.Desktop;

namespace MeowChan.DesktopSmoke;

internal static class AboutLinkChecks
{
    internal const int BrowserHandoffLines = 6;

    internal static async Task RunAsync(MainWindow window)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("MEOWCHAN_DESKTOP_SMOKE_XVFB") != "1")
            throw new InvalidOperationException("About link checks require the private Linux Xvfb desktop.");

        string profile = Environment.GetEnvironmentVariable("MEOWCHAN_PROFILE")
            ?? throw new InvalidOperationException("The smoke profile is missing.");
        string fixture = Path.Combine(profile, "about-link-fixture");
        Directory.CreateDirectory(fixture);
        string capture = Path.Combine(fixture, "captured.txt");
        string launcher = Path.Combine(fixture, "xdg-open");
        await File.WriteAllTextAsync(launcher, "#!/bin/sh\nexit 91\n");
        File.SetUnixFileMode(launcher, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string settings = Path.Combine(fixture, "xdg-settings");
        await File.WriteAllTextAsync(settings, "#!/bin/sh\nprintf '%s\\n' firefox.desktop\n");
        File.SetUnixFileMode(settings, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string browser = Path.Combine(fixture, "firefox");
        await File.WriteAllTextAsync(browser, """
            #!/bin/sh
            printf '%s\n' "$#" "$1" "${GIO_MODULE_DIR-unset}" "${GTK_PATH-unset}" "${XDG_DATA_DIRS-unset}" "${LD_LIBRARY_PATH-unset}" >> "$MEOWCHAN_ABOUT_CAPTURE"
            """ + "\n");
        File.SetUnixFileMode(browser, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        string[] keys = ["PATH", "MEOWCHAN_ABOUT_CAPTURE", "GIO_MODULE_DIR", "GTK_PATH", "XDG_DATA_DIRS", "LD_LIBRARY_PATH"];
        Dictionary<string, string?> original = keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        AboutWindow? about = null;
        try
        {
            Environment.SetEnvironmentVariable("PATH", fixture + Path.PathSeparator + original["PATH"]);
            Environment.SetEnvironmentVariable("MEOWCHAN_ABOUT_CAPTURE", capture);
            Environment.SetEnvironmentVariable("GIO_MODULE_DIR", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "snap/code/common/.cache/gio-modules"));
            Environment.SetEnvironmentVariable("GTK_PATH", "/snap/code/271/usr/lib/gtk-3.0:/custom/gtk");
            Environment.SetEnvironmentVariable("XDG_DATA_DIRS", "/snap/code/271/usr/share:/usr/share:/var/lib/snapd/desktop");
            Environment.SetEnvironmentVariable("LD_LIBRARY_PATH", "/snap/code/271/usr/lib:/usr/lib");

            if (Environment.GetEnvironmentVariable("MEOWCHAN_SPLASH_LINKS_ONLY") == "1")
            {
                await CheckSplashLinksAsync(window, launcher, capture);
                return;
            }

            window.FindControl<MenuItem>("AboutMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            await Program.WaitUntilAsync(() => window.OwnedWindows.OfType<AboutWindow>().Any(candidate => candidate.IsVisible));
            about = window.OwnedWindows.OfType<AboutWindow>().Single();

            await ClickAndVerifyAsync(about.FindControl<Button>("ProjectLink")!, capture, 0,
                "https://github.com/grassmann-it/MeowChan");
            await ClickAndVerifyAsync(about.FindControl<Button>("DonationLink")!, capture, 1,
                "https://www.paypal.com/donate/?hosted_button_id=YZEZM64SX7GVN");
            await ClickAndVerifyAsync(about.FindControl<Button>("ContributeLink")!, capture, 2,
                "https://github.com/grassmann-it/MeowChan/pulls");
            await ClickAndVerifyAsync(about.FindControl<Button>("ReportIssueLink")!, capture, 3,
                "https://github.com/grassmann-it/MeowChan/issues/new");
            await ClickAndVerifyAsync(about.FindControl<Button>("TranslationLink")!, capture, 4,
                "https://github.com/grassmann-it/MeowChan/blob/main/Desktop/Localization/README.md");
            if (!string.IsNullOrEmpty(about.FindControl<SelectableTextBlock>("LinkErrorText")!.Text))
                throw new InvalidOperationException("About reported a launcher failure despite the successful fixture handoff.");
            about.Close();
            about = null;
            await UpdateGuiChecks.RunAsync(window, capture);
            Console.WriteLine("SMOKE About support, contribution, issue and translation buttons handed exact URLs to the selected fake Firefox with sanitized Snap paths.");
        }
        finally
        {
            if (about?.IsVisible == true)
                about.Close();
            foreach (string key in keys)
                Environment.SetEnvironmentVariable(key, original[key]);
        }
    }

    private static async Task CheckSplashLinksAsync(MainWindow owner, string launcher, string capture)
    {
        string desktopCapture = capture + ".desktop";
        await File.WriteAllTextAsync(launcher, """
            #!/bin/sh
            [ -f "$MEOWCHAN_ABOUT_CAPTURE.fail" ] && exit 91
            printf '%s\n' "$#" "$1" >> "$MEOWCHAN_ABOUT_CAPTURE.desktop"
            """ + "\n");

        ProfileCopyWindow splash = new("MeowChan", modal: false);
        try
        {
            splash.Show(owner);
            using MediaNativeInput input = new(splash);
            await Program.WaitUntilAsync(() => splash.IsActive);
            Button support = splash.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "SplashSupportLink");
            Button report = splash.GetVisualDescendants().OfType<Button>().Single(button => button.Name == "SplashReportBugLink");
            if (File.Exists(desktopCapture) || File.Exists(capture))
                throw new InvalidOperationException("The startup splash launched a link before any click.");

            await input.ClickButtonAsync(support);
            await Program.WaitUntilAsync(() => File.Exists(desktopCapture) && File.ReadAllLines(desktopCapture).Length >= 2);
            if (!File.ReadAllLines(desktopCapture).SequenceEqual(["1", AboutWindow.DonationUrl]) || File.Exists(capture))
                throw new InvalidOperationException("The Support button did not pass its exact URL to the desktop launcher once.");

            await File.WriteAllTextAsync(capture + ".fail", "");
            splash.BeginShellHandoff();
            await input.ClickButtonAsync(report);
            await VerifyBrowserHandoffAsync(capture, 0, AboutWindow.ReportIssueUrl);
            Console.WriteLine("SMOKE startup splash sent Support to the desktop launcher and Report a bug to the fallback browser during shell handoff.");
        }
        finally { splash.FinishStartup(); }
    }

    internal static async Task ClickAndVerifyAsync(Button button, string capture, int clickIndex, string expectedUrl)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await VerifyBrowserHandoffAsync(capture, clickIndex, expectedUrl);
    }

    private static async Task VerifyBrowserHandoffAsync(string capture, int clickIndex, string expectedUrl)
    {
        int expectedLines = (clickIndex + 1) * BrowserHandoffLines;
        await Program.WaitUntilAsync(() => File.Exists(capture) && File.ReadAllLines(capture).Length >= expectedLines);
        string[] values = File.ReadAllLines(capture);
        string[] expected = ["1", expectedUrl, "unset", "/custom/gtk", "/usr/share:/var/lib/snapd/desktop", "/usr/lib"];
        if (values.Length != expectedLines || !values.Skip(clickIndex * BrowserHandoffLines).SequenceEqual(expected))
            throw new InvalidOperationException($"Link {clickIndex + 1} reached the launcher with incorrect URL or runtime environment: {string.Join(" | ", values)}");
    }
}
