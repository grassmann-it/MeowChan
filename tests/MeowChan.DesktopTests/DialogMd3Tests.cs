using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

// Modals plan MD3: the ad-hoc windows, the XAML dialogs and the tool windows on the dialog factory, the footer and the
// Escape policy. The Settings behavior runs with the headless window platform.
[Collection("Localization")]
public sealed class DialogMd3Tests
{
    [Fact]
    public void FillTakesTheXamlButtonsOutOfTheirPanelsAndOrdersThemPrimaryLast()
    {
        using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
        Button reload = new() { Name = "Reload" }, close = new() { Name = "Close" }, save = new() { Name = "Save" };
        TextBlock status = new() { Name = "Status" };
        ScrollViewer statusHost = new() { Name = "StatusHost", Content = status };
        WrapPanel declared = new() { Children = { save, reload, close } };
        StackPanel oldFooter = new() { Children = { statusHost, declared } };
        Border host = new() { Name = "DialogFrameFooter", Child = oldFooter };
        host.Classes.Add("workspace-dialog-footer");

        DialogFooter.Fill(host, save, new Control[] { reload, close }, statusHost, statusAbove: true);

        Assert.Contains("workspace-dialog-footer", host.Classes);
        StackPanel stack = Assert.IsType<StackPanel>(host.Child);
        Assert.Same(statusHost, stack.Children[0]);
        WrapPanel actions = Assert.IsType<WrapPanel>(stack.Children[1]);
        Assert.NotSame(declared, actions);
        Assert.Equal(new Control[] { reload, close, save }, actions.Children.ToArray());
        Assert.Empty(declared.Children);
        Assert.Equal("Reload", reload.Name); // names stay, so the smokes and the code still find the buttons
        Assert.Equal("StatusHost", statusHost.Name);
        Assert.Equal(DialogFooter.ActionsName, actions.Name);
    }

    [Fact]
    public void FillWithoutAStatusLeavesOnlyTheActions()
    {
        using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
        Button close = new(), save = new();
        Border host = new() { Child = new WrapPanel { Children = { close, save } } };
        DialogFooter.Fill(host, save, new Control[] { close });
        WrapPanel actions = Assert.IsType<WrapPanel>(host.Child);
        Assert.Equal(new Control[] { close, save }, actions.Children.ToArray());
    }

    [Fact]
    public void ThePromptAsksWithTheKeepActionFirstAndTheAcceptActionRightMost()
    {
        string source = File.ReadAllText(Source("Desktop/Controls/DialogPrompt.cs"));
        Assert.Contains("DialogWindow.Create(title, DialogSize.S, modal: true, heightToContent: true)", source);
        Assert.Contains("DialogFooter.Build(accept, others)", source);
        Assert.Contains("DialogEscape.Attach(window, close: () => window.Close(false));", source);
        Assert.Contains("cancel.Focus()", source);
        Assert.DoesNotContain("Key.Escape", source);
    }

    // The ad-hoc windows: factory window, no repeated title heading in the body, footer through the factory.
    [Theory]
    [InlineData("Desktop/Shell/MainWindow.ArchiveDeletion.cs", "DialogSize.M")]
    [InlineData("Desktop/Views/Archive/ArchivePage.Favorites.cs", "DialogSize.L")]
    [InlineData("Desktop/Views/Archive/ArchivePage.Favorites.cs", "DialogSize.M")]
    [InlineData("Desktop/Views/Plugins/PluginsPage.Migration.cs", "DialogSize.L")]
    public void AdHocWindowsTakeTheirSizeStepFromTheFactory(string path, string step)
    {
        string source = File.ReadAllText(Source(path));
        Assert.Contains("DialogWindow.Create(", source);
        Assert.Contains(step + ", modal: true", source);
        Assert.Contains("DialogFooter.Build(", source);
        Assert.Contains("DialogEscape.Attach(", source);
        Assert.DoesNotContain("Key.Escape", source);
        Assert.DoesNotContain("new Window", source);
        Assert.DoesNotContain("WindowChromeKind.Dialog", source);
        Assert.DoesNotContain("TextBlock heading", source);
        Assert.DoesNotContain("TextBlock title = new() { Text = dialog.Title", source);
    }

    [Fact]
    public void ArchiveDeletionKeepsCancelBeforeTheDestructiveActionAndNeverClosesWhileDeleting()
    {
        string source = File.ReadAllText(Source("Desktop/Shell/MainWindow.ArchiveDeletion.cs"));
        Assert.Contains("DialogFooter.Build(delete, new Control[] { cancel }, status, statusAbove: true,", source);
        // The retries are managing actions (rule 2.1): leading, never between Cancel and the destructive action.
        Assert.Contains("leading: new Control[] { ratingRetry, tagRetry, galleryRetry }", source);
        Assert.Contains("maximize: false", source);
        Assert.Contains("DialogEscape.Attach(dialog, isBusy: () => executing);", source);
        Assert.Contains("dialog.Closing += (_, e) => { if (executing) e.Cancel = true; };", source);
    }

    [Fact]
    public void OriginalExportHasItsPrimaryActionRightMostAndEscapeStopsARunningCopyFirst()
    {
        string source = File.ReadAllText(Source("Desktop/Views/Archive/ArchivePage.Favorites.cs"));
        Assert.Contains("DialogFooter.Build(start, new Control[] { cancel },", source);
        Assert.Contains("leading: new Control[] { openFolder }", source);
        Assert.Contains("DialogEscape.Attach(dialog, tryCancelLocal: () =>", source);
        Assert.Contains("run.Cancel();", source);
    }

    // The XAML dialogs keep their named frame parts, but sizes, startup location and taskbar entry come from the factory.
    [Theory]
    [InlineData("Desktop/Views/Collections/PostBookmarksDialog.axaml", "DialogSize.L", false)]
    [InlineData("Desktop/Views/Collections/ReaderGroupsDialog.axaml", "DialogSize.L", true)]
    [InlineData("Desktop/Views/Collections/SavedArchiveSearchesDialog.axaml", "DialogSize.L", true)]
    [InlineData("Desktop/Views/Settings/FirstRunSetupWindow.axaml", "DialogSize.L", true)]
    [InlineData("Desktop/Views/About/AboutWindow.axaml", "DialogSize.L", true)]
    [InlineData("Desktop/Views/Settings/SettingsWindow.axaml", "DialogSize.XL", false)]
    [InlineData("Desktop/Views/Admission/ExperimentalActivationDialog.axaml", "DialogSize.M", true)]
    public void XamlDialogsHaveNoLiteralSizesAndTakeTheStepFromTheFactory(string path, string step, bool modal)
    {
        string markup = File.ReadAllText(Source(path));
        foreach (string literal in new[] { " Width=\"", " Height=\"", "MinWidth=\"", "MinHeight=\"", "WindowStartupLocation=", "ShowInTaskbar=" })
            Assert.DoesNotContain(literal, markup.Split("<Window.Styles>")[0].Split("<!--")[0]);
        string code = File.ReadAllText(Source(path + ".cs"));
        string configurePrefix = "DialogWindow.Configure(this, " + step + ", modal: " + (modal ? "true" : "false");
        Assert.True(code.Contains(configurePrefix + ");", StringComparison.Ordinal) || code.Contains(configurePrefix + ", maximize: ", StringComparison.Ordinal),
            path + ".cs does not configure the expected DialogWindow step.");
        Assert.Contains("DialogEscape.Attach(this", code);
    }

    [Theory]
    [InlineData("Desktop/Views/Collections/PostBookmarksDialog.axaml.cs")]
    [InlineData("Desktop/Views/Collections/ReaderGroupsDialog.axaml.cs")]
    [InlineData("Desktop/Views/Collections/SavedArchiveSearchesDialog.axaml.cs")]
    public void ManagerDialogsFillTheirFooterThroughTheFactoryWithThePrimaryActionRightMost(string path)
    {
        string source = File.ReadAllText(Source(path));
        Assert.Contains("DialogFooter.Fill(", source);
        Assert.DoesNotContain("Key.Escape", source);
    }

    [Fact]
    public void SavedSearchesUseTheStepMinimumWithLeanFooterAndApplyPrimaryRightMost()
    {
        string source = File.ReadAllText(Source("Desktop/Views/Collections/SavedArchiveSearchesDialog.axaml.cs"));
        Assert.Contains("DialogWindow.Configure(this, DialogSize.L, modal: true);", source);
        Assert.DoesNotContain("MinHeight = Math.Max", source);
        // Apply (primary) right-most, Close left of it; Reload/Recover lead on the left while list management sits by the list.
        int fill = source.IndexOf("DialogFooter.Fill(", StringComparison.Ordinal);
        int close = source.IndexOf("Button(\"SavedSearchClose\")", fill, StringComparison.Ordinal);
        Assert.True(fill >= 0 && close > fill);
        Assert.Contains("DialogFooter.Fill(this.FindControl<Border>(\"DialogFrameFooter\")!, Button(\"SavedSearchApply\"),", source);
        Assert.Contains("leading: [Button(\"SavedSearchReload\"), Button(\"SavedSearchRecover\")]", source);
    }

    [Fact]
    public void FirstRunHasNoRepeatedHeadingAndIsAModalDialog()
    {
        string markup = File.ReadAllText(Source("Desktop/Views/Settings/FirstRunSetupWindow.axaml"));
        string code = File.ReadAllText(Source("Desktop/Views/Settings/FirstRunSetupWindow.axaml.cs"));
        Assert.DoesNotContain("SetupHeading", markup);
        Assert.DoesNotContain("SetupHeading", code);
        Assert.Contains("AppCaption.Kind = MeowChan.Desktop.Controls.DialogWindow.KindFor(modal: true);", code);
        Assert.Contains("isBusy: () => _committing", code);
    }

    [Fact]
    public void SettingsEscapeAsksBeforeDiscardingUnsavedChangesAndIsSwallowedWhileSaving() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory downloads = new();
        Config config = new() { DownloadPath = downloads.Path };
        SettingsWindow clean = new(config);
        clean.Show();
        try
        {
            Assert.False(clean.Editor.HasUnsavedChanges);
            PressEscape(clean);
            Assert.False(clean.IsVisible);
        }
        finally { if (clean.IsVisible) clean.CloseWithoutAsking(); }

        TaskCompletionSource save = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Config> saving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SettingsWindow window = new(config, candidate => { saving.SetResult(candidate); return save.Task; });
        window.Show();
        try
        {
            int draft = config.RecheckTimer + 1;
            window.Editor.RecheckTimer = draft;
            Assert.True(window.Editor.HasUnsavedChanges);
            PressEscape(window);
            Assert.True(window.IsVisible);
            await BooruTestSupport.WaitAsync(() => window.OwnedWindows.Any(candidate => candidate.IsVisible), "discard confirmation");
            Window prompt = Assert.Single(window.OwnedWindows, candidate => candidate.IsVisible);
            Assert.Contains(prompt.GetVisualDescendants().OfType<TextBlock>(), text => text.Text == Texts.T("settings.discardQuestion"));
            Button keep = Assert.Single(prompt.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, Texts.T("dialog.keepEditing")));
            keep.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => window.IsEnabled && !prompt.IsVisible, "return to the Settings draft");
            Assert.True(window.Editor.HasUnsavedChanges);
            Assert.Equal(draft, window.Editor.RecheckTimer);

            window.Editor.FindControl<Button>("SaveSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await BooruTestSupport.WaitAsync(() => saving.Task.IsCompleted, "the in-flight Settings save");
            Assert.Equal(draft, (await saving.Task).RecheckTimer);
            Assert.True(window.Editor.IsBusy);
            int closeRequests = 0;
            window.Closing += (_, _) => closeRequests++;
            PressEscape(window);
            Assert.Equal(0, closeRequests);
            Assert.True(window.IsVisible);
            Assert.Empty(window.OwnedWindows);
            Assert.True(window.Editor.IsBusy);
            save.SetResult();
            await BooruTestSupport.WaitAsync(() => !window.IsVisible, "Settings closing after save");
            Assert.Equal(draft, config.RecheckTimer);
        }
        finally
        {
            save.TrySetResult();
            if (window.Editor.IsBusy)
                await BooruTestSupport.WaitAsync(() => !window.Editor.IsBusy, "the Settings save to finish");
            if (window.IsVisible) window.CloseWithoutAsking();
        }
    });

    private static void PressEscape(Window window)
    {
        KeyEventArgs escape = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Escape };
        window.RaiseEvent(escape);
        Dispatcher.UIThread.RunJobs();
        Assert.True(escape.Handled);
    }

    [Fact]
    public void ToolWindowsStayModelessWithoutARepeatedTitle()
    {
        // The Booru workbench host is goal's (BP2 split it into BooruWorkbenchView and a thin host whose Escape and frame Codex's
        // contract tests pin); its move onto the factory is left to that owner (wave3 integration note).
        string startup = File.ReadAllText(Source("Desktop/StartupErrorWindow.cs"));
        Assert.Contains("DialogWindow.Configure(this, DialogSize.S, modal: false);", startup);
        Assert.DoesNotContain("_heading", startup);
        Assert.DoesNotContain("IsCancel", startup);

        string admission = File.ReadAllText(Source("Desktop/Views/Admission/BoardAdmissionWindow.cs"));
        Assert.Contains("DialogWindow.Configure(this, DialogSize.XL, modal: true);", admission);
        Assert.Contains("DialogFooter.Build(_apply, new Control[] { cancel }, footer, statusAbove: true)", admission);
        // Escape is no longer a close shortcut of its own: the one remaining mention only keeps it away from the command router.
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(admission, "Key\\.Escape"));
        Assert.Contains("e.Key != Avalonia.Input.Key.Escape", admission);
    }

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
