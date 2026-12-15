using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

// Modals plan MD1: the dialog factory's size steps, caption variant, Escape order, footer order and the optional frame
// header. A Window needs a platform backend, so the shown windows are DesktopSmoke's dialog-frame and window-chrome runs.
[Collection("Avalonia global state")]
public sealed class DialogWindowTests
{
    [Theory]
    [InlineData(DialogSize.S, 480, 360, 360, 300)]
    [InlineData(DialogSize.M, 640, 520, 420, 360)]
    [InlineData(DialogSize.L, 760, 640, 480, 400)]
    [InlineData(DialogSize.XL, 980, 720, 640, 560)]
    public void EachStepHasItsPreferredAndMinimumSize(DialogSize size, double width, double height, double minWidth, double minHeight)
    {
        Assert.Equal(new Size(width, height), WorkspaceMetrics.DialogPreferredSize(size));
        Assert.Equal(new Size(minWidth, minHeight), WorkspaceMetrics.DialogMinimumSize(size));
    }

    [Fact]
    public void StepsGrowAndTheirMinimumsKeepRoomForTitleBarBodyAndFooter()
    {
        DialogSize[] steps = Enum.GetValues<DialogSize>();
        Assert.Equal(new[] { DialogSize.S, DialogSize.M, DialogSize.L, DialogSize.XL }, steps);
        for (int index = 0; index < steps.Length; index++)
        {
            Size preferred = WorkspaceMetrics.DialogPreferredSize(steps[index]), minimum = WorkspaceMetrics.DialogMinimumSize(steps[index]);
            Assert.True(minimum.Width <= preferred.Width && minimum.Height <= preferred.Height, steps[index] + " minimum exceeds its size");
            // DialogMinimumHeightTests: title bar 40 + heading + footer + a usable body need 260 dip.
            Assert.True(minimum.Height >= 260, steps[index] + " minimum is too low for a framed window");
            if (index == 0) continue;
            Size smaller = WorkspaceMetrics.DialogPreferredSize(steps[index - 1]), smallerMinimum = WorkspaceMetrics.DialogMinimumSize(steps[index - 1]);
            Assert.True(preferred.Width > smaller.Width && preferred.Height > smaller.Height, steps[index] + " is not larger than " + steps[index - 1]);
            Assert.True(minimum.Width > smallerMinimum.Width && minimum.Height > smallerMinimum.Height, steps[index] + " minimum does not grow");
        }
        Assert.True(WorkspaceMetrics.DialogContentMinimumHeight > WorkspaceMetrics.TitleBarHeight
            && WorkspaceMetrics.DialogContentMinimumHeight <= WorkspaceMetrics.DialogMinimumSize(DialogSize.S).Height);
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkspaceMetrics.DialogPreferredSize((DialogSize)99));
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkspaceMetrics.DialogMinimumSize((DialogSize)99));
    }

    [Fact]
    public void AModalDialogHasNoMinimizeAndAModelessWindowKeepsIt()
    {
        Assert.Equal(WindowChromeKind.Dialog, DialogWindow.KindFor(modal: true));
        Assert.Equal(WindowChromeKind.Window, DialogWindow.KindFor(modal: false));
        Assert.False(WindowChromePolicy.ShowsMinimize(DialogWindow.KindFor(modal: true)));
        Assert.True(WindowChromePolicy.ShowsMinimize(DialogWindow.KindFor(modal: false)));
    }

    [Fact]
    public void TheFactoryCentresFitsAndKeepsModalsOutOfTheTaskbar()
    {
        string source = File.ReadAllText(Source("Desktop/Controls/DialogWindow.cs"));
        Assert.Contains("window.WindowStartupLocation = WindowStartupLocation.CenterOwner;", source);
        Assert.Contains("if (modal) window.ShowInTaskbar = false;", source);
        Assert.Contains("DialogFit.OnOpen(window);", source);
        Assert.Contains("WindowChrome.Frame(window, content, KindFor(modal), captionName)", source);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SuggestionBoxLeavesEscapeToItsOwnerOnlyWhenAllowedAndTheListIsClosed(bool releaseEscape)
    {
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            using IdentitySuggestionBox input = new() { ReleaseEscape = releaseEscape, Text = string.Empty };
            Window owner = new() { Width = 360, Height = 220, Content = input };
            int escapes = 0;
            owner.KeyDown += (_, e) => { if (e.Key == Key.Escape) escapes++; };
            owner.Show();
            owner.PlatformImpl!.Activated?.Invoke();
            try
            {
                owner.UpdateLayout();
                input.Focus();
                Dispatcher.UIThread.RunJobs();
                Assert.True(input.IsKeyboardFocusWithin);
                input.Candidates = (_, _) => Task.FromResult<IdentitySuggestion[]>([new("fixture", null, "fixture")]);
                input.ToggleExplicitList();
                Dispatcher.UIThread.RunJobs();
                Assert.True(input.IsDropDownOpen);
                Escape();
                Assert.False(input.HasSuggestionList);
                Assert.Equal(0, escapes);

                TaskCompletionSource<IdentitySuggestion[]> pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                input.Candidates = (_, _) => pending.Task;
                input.ToggleExplicitList();
                Dispatcher.UIThread.RunJobs();
                Assert.False(input.IsDropDownOpen);
                Assert.True(input.HasSuggestionList);
                Escape();
                Assert.False(input.HasSuggestionList);
                Assert.Equal(0, escapes);
                pending.SetResult([]);

                Escape();
                Assert.Equal(releaseEscape ? 1 : 0, escapes);
            }
            finally { owner.Close(); }

            void Escape()
            {
                owner.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
                owner.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            }
        });
    }

    [Fact]
    public void EscapeCancelsLocalWorkFirstThenClosesButNeverWhileBusy()
    {
        int local = 0;
        Func<bool> cancels = () => { local++; return true; };
        Func<bool> nothingToCancel = () => { local++; return false; };
        Assert.Equal(DialogEscapeOutcome.CancelledLocal, DialogEscape.Decide(Key.Escape, KeyModifiers.None, false, cancels, () => true));
        Assert.Equal(DialogEscapeOutcome.CancelledLocal, DialogEscape.Decide(Key.Escape, KeyModifiers.None, false, cancels, () => false));
        Assert.Equal(DialogEscapeOutcome.Busy, DialogEscape.Decide(Key.Escape, KeyModifiers.None, false, nothingToCancel, () => true));
        Assert.Equal(DialogEscapeOutcome.Close, DialogEscape.Decide(Key.Escape, KeyModifiers.None, false, nothingToCancel, () => false));
        Assert.Equal(4, local);
        Assert.Equal(DialogEscapeOutcome.Close, DialogEscape.Decide(Key.Escape, KeyModifiers.None, false, null, null));
        Assert.Equal(DialogEscapeOutcome.Busy, DialogEscape.Decide(Key.Escape, KeyModifiers.None, false, null, () => true));
    }

    [Theory]
    [InlineData(Key.Escape, KeyModifiers.None, true)]   // a drop-down, flyout or key recorder used it
    [InlineData(Key.Escape, KeyModifiers.Shift, false)]
    [InlineData(Key.Escape, KeyModifiers.Control, false)]
    [InlineData(Key.Enter, KeyModifiers.None, false)]
    [InlineData(Key.Back, KeyModifiers.None, false)]
    public void OnlyAPlainUnhandledEscapeCounts(Key key, KeyModifiers modifiers, bool handled)
    {
        int local = 0;
        Assert.Equal(DialogEscapeOutcome.Ignored, DialogEscape.Decide(key, modifiers, handled, () => { local++; return true; }, () => false));
        Assert.Equal(0, local);
    }

    [Fact]
    public void FooterPutsThePrimaryActionRightMostAndKeepsTheOtherOrder() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
        Button primary = new() { Name = "Primary", Content = "Apply" };
        Button first = new() { Name = "First", Content = "Reload" };
        Button second = new() { Name = "Second", Content = "Close" };
        primary.Classes.Add("danger");
        // Explicit order, so the contract holds on every platform; the defaults and the PrimaryLeft case are in PlatformMannersAndModalShellTests.
        Assert.Equal(new Control[] { first, second, primary }, DialogFooter.Order(primary, new Control[] { first, primary, second }, DialogButtonOrder.PrimaryRight));
        Assert.Equal(new Control[] { primary, first, second }, DialogFooter.Order(primary, new Control[] { first, primary, second }, DialogButtonOrder.PrimaryLeft));
        Assert.Equal(new Control[] { first }, DialogFooter.Order(null, new Control[] { first }, DialogButtonOrder.PrimaryRight));
        Assert.Equal(new Control[] { first }, DialogFooter.Order(null, new Control[] { first }, DialogButtonOrder.PrimaryLeft));
        Assert.Equal(new Control[] { primary }, DialogFooter.Order(primary, null, DialogButtonOrder.PrimaryRight));
        Assert.Equal(new Control[] { primary }, DialogFooter.Order(primary, null, DialogButtonOrder.PrimaryLeft));

        Border footer = DialogFooter.Build(primary, new Control[] { first, second });
        Window window = new() { Width = 620, Height = 200, Content = footer };
        try
        {
            window.Show();
            window.UpdateLayout();
            Assert.Contains("workspace-dialog-footer", footer.Classes);
            WrapPanel actions = Assert.IsType<WrapPanel>(footer.Child);
            Assert.Equal(DialogFooter.ActionsName, actions.Name);
            Assert.Equal(new Control[] { first, second, primary }, actions.Children.ToArray());
            Assert.Equal(8d, actions.ItemSpacing);
            Assert.Equal(HorizontalAlignment.Right, actions.HorizontalAlignment);
            foreach (Button button in new[] { first, second, primary })
            {
                Assert.True(button.IsEffectivelyVisible && button.IsEnabled && button.Focusable);
                Assert.True(button.Bounds.Width > 0 && button.Bounds.Height > 0 && new Rect(actions.Bounds.Size).Contains(button.Bounds),
                    $"{button.Name}: {button.Bounds}, actions: {actions.Bounds}, theme: {window.ActualThemeVariant}");
            }
            Assert.Equal(8d, second.Bounds.Left - first.Bounds.Right, 0.5);
            Assert.Equal(8d, primary.Bounds.Left - second.Bounds.Right, 0.5);
            Assert.Contains("danger", primary.Classes);
            Assert.DoesNotContain("primary", primary.Classes);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void FooterStatusStandsLeftOfTheActions()
    {
        TextBlock status = new() { Text = "3 of 5" };
        Button close = new();
        Border footer = DialogFooter.Build(close, status: status);
        DockPanel row = Assert.IsAssignableFrom<DockPanel>(footer.Child);
        WrapPanel actions = Assert.IsType<WrapPanel>(row.Children[0]);
        Assert.Equal(Dock.Right, DockPanel.GetDock(actions));
        Assert.Same(status, row.Children[1]);
        Assert.Equal(DialogFooter.StatusName, status.Name);
        Assert.Equal(new Control[] { close }, actions.Children.ToArray());
    }

    [Fact]
    public void FrameLeavesOutAnAbsentHeaderOrFooter()
    {
        Grid withAll = DialogFrame.Build(new TextBlock(), new TextBlock(), new Button());
        Assert.Contains(withAll.Children, child => child.Name == DialogFrame.HeaderName);
        Assert.Contains(withAll.Children, child => child.Name == DialogFrame.FooterName);
        Assert.Equal(default, withAll.Margin);

        Grid headerless = DialogFrame.Build(header: null, new TextBlock(), DialogFooter.Build(new Button()));
        Assert.DoesNotContain(headerless.Children, child => child.Name == DialogFrame.HeaderName);
        Assert.Contains(headerless.Children, child => child.Name == DialogFrame.FooterName);

        Grid bare = DialogFrame.Build(header: null, new TextBlock(), footer: null);
        Assert.DoesNotContain(bare.Children, child => child.Name == DialogFrame.FooterName);
        Assert.Single(bare.Children, child => child.Name == DialogFrame.BodyName);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void DialogBodyStartsAtTheFrameInset(bool withHeader, bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Border content = new() { Height = 24 };
        AutomationProperties.SetAutomationId(content, "DialogBodyContent");
        Border body = new() { Child = content, VerticalAlignment = VerticalAlignment.Top, Classes = { "workspace-dialog-body" } };
        Grid frame = DialogFrame.Build(withHeader ? new Border { Height = 24 } : null, body, footer: null);
        Window window = new() { Width = 420, Height = 360, Content = frame, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            window.Show();
            window.UpdateLayout();

            // The frame owns the 16 DIP top inset and the 8 DIP heading gap. Its scroll viewport also reserves a 10 DIP track.
            Assert.Equal(withHeader ? 0 : 16, frame.Margin.Top);
            Border laidOut = SidePanelDesignTests.ById<Border>(window, "DialogBodyContent");
            Assert.Equal(new Point(16, withHeader ? 16 + 24 + 8 : 16), laidOut.TranslatePoint(default, window)!.Value);
            Assert.Equal(16 + 10, window.ClientSize.Width - 16 - laidOut.Bounds.Width);
            Assert.Equal(16, body.Bounds.Height - laidOut.Bounds.Height);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReadingHistoryListKeepsClearOfTheWindowEdges(bool dark) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ListBox list = ReadingHistoryWindow.BuildList([], DateTimeOffset.UnixEpoch, _ => { });
        Grid frame = DialogFrame.Build(new Border { Height = 24 }, list, footer: null, fillBody: true);
        Window window = new() { Width = 420, Height = 360, Content = frame, RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light };
        try
        {
            window.Show();
            window.UpdateLayout();

            // Padding audit §2, rank 5: the list shares the heading's 16 dip side inset and keeps 16 dip below it.
            ListBox laidOut = SidePanelDesignTests.ById<ListBox>(window, "ReadingHistoryList");
            Point topLeft = laidOut.TranslatePoint(default, window)!.Value;
            Assert.Equal(new Point(16, 16 + 24 + 8), topLeft);
            Assert.Equal(16, window.ClientSize.Width - topLeft.X - laidOut.Bounds.Width);
            Assert.Equal(16, window.ClientSize.Height - topLeft.Y - laidOut.Bounds.Height);
        }
        finally { window.Close(); }
    });

    // The remaining reference dialogs of MD1: no title repeated in the body, Escape through the policy, the footer through the factory.
    [Theory]
    [InlineData("Desktop/Views/Media/MediaOccurrencesWindow.cs", null, false)]
    public void ReferenceDialogsUseTheFactoryAndShowTheTitleOnlyInTheTitleBar(string path, string? anchor, bool footer)
    {
        string source = File.ReadAllText(Source(path));
        string part = anchor == null ? source : source[source.IndexOf(anchor, StringComparison.Ordinal)..];
        Assert.Contains("DialogEscape.Attach(", part);
        Assert.DoesNotContain("Key.Escape", part);
        Assert.DoesNotContain("_heading", part);
        Assert.DoesNotContain("Text = Title", part);
        Assert.Equal(footer, part.Contains("DialogFooter.Build(", StringComparison.Ordinal));
        Assert.Matches(@"DialogWindow\.(Configure|Create)\(", part);
    }

    // R15 modal pass: PostBookmarksDialog and ReaderGroupsDialog delegate confirmations to DialogPrompt
    // instead of building their own S-step confirmation windows.
    [Theory]
    [InlineData("Desktop/Views/Collections/PostBookmarksDialog.axaml.cs", "private async Task<bool> ConfirmAsync(", "DialogPrompt.ConfirmAsync(")]
    [InlineData("Desktop/Views/Collections/ReaderGroupsDialog.axaml.cs", "internal static class ReaderGroupsPrompt", "DialogPrompt.Build(")]
    public void CollectionConfirmPromptsDelegateToDialogPrompt(string path, string anchor, string promptCall)
    {
        string source = File.ReadAllText(Source(path));
        string part = source[source.IndexOf(anchor, StringComparison.Ordinal)..];
        Assert.Contains(promptCall, part);
        Assert.DoesNotContain("DialogWindow.Create(", part);
        Assert.DoesNotContain("DialogFooter.Build(", part);
        Assert.DoesNotContain("Key.Escape", part);
    }

    // MD2: the class-based dialogs of the archive, transfer, search, tag and media groups. Each takes its size step and its
    // modal or modeless kind from the factory, frames through it, answers Escape through the policy, shows its title only in
    // the title bar (no duplicated _heading) and spells Close as action.close. A lone footer Close is left out where × suffices.
    [Theory]
    [InlineData("Desktop/ArchiveCleanupDialog.cs", true, true)]
    [InlineData("Desktop/MediaRatingsManagerDialog.cs", true, true)]
    [InlineData("Desktop/Views/Archive/FilenameSearchDialog.cs", true, true)]
    [InlineData("Desktop/Views/Archive/InterruptedTransfersDialog.cs", true, true)]
    [InlineData("Desktop/Views/Archive/MediaConflictsDialog.cs", true, true)]
    [InlineData("Desktop/Views/Archive/MediaHashSearchDialog.cs", true, true)]
    [InlineData("Desktop/Views/Archive/NativeTransferImportDialog.cs", true, true)]
    [InlineData("Desktop/Views/Archive/NativeTransferPreviewDialog.cs", true, true)]
    [InlineData("Desktop/Views/Archive/PostFilterDialog.cs", true, true)]
    [InlineData("Desktop/Views/Archive/UrlTextExportDialog.cs", true, true)]
    [InlineData("Desktop/Views/Collections/MediaTagDialog.cs", true, true)]
    [InlineData("Desktop/Views/Collections/TagManagerDialog.cs", true, true)]
    [InlineData("Desktop/Views/Media/MediaSelectionTagDialog.cs", true, true)]
    [InlineData("Desktop/Views/Media/ManualImportDialog.cs", false, true)]
    // Read-only details dialogs: no footer at all.
    [InlineData("Desktop/Views/Media/BooruMediaDetailsDialog.cs", true, false)]
    public void ClassDialogsOfMd2UseTheFactoryTheFooterAndTheEscapePolicy(string path, bool modal, bool footer)
    {
        string source = File.ReadAllText(Source(path));
        string kind = modal ? "true" : "false";
        Assert.Matches(@"DialogWindow\.Configure\(this, DialogSize\.(?:[SML]|XL), modal: " + kind + @"(, (heightToContent|maximize): (true|false))*\)", source);
        Assert.Matches(@"DialogWindow\.Frame\(this, [^;]*modal: " + kind + @"[,)]", source);
        Assert.Contains("DialogEscape.Attach(this", source);
        // The tag dialogs and the import dialog keep one Escape rule of their own: the first press closes an open suggestion list.
        bool listEscape = path.Contains("MediaTagDialog", StringComparison.Ordinal) || path.Contains("MediaSelectionTagDialog", StringComparison.Ordinal)
            || path.Contains("ManualImportDialog", StringComparison.Ordinal);
        if (!listEscape) Assert.DoesNotContain("Key.Escape", source);
        // The suggestion box consumes every Escape unless its owner opts out; without ReleaseEscape the dialog's Escape policy
        // (DialogEscape, a bubbling handler that ignores handled keys) would never see an Escape typed in the tag field.
        if (listEscape) Assert.Contains("ReleaseEscape = true", source);
        Assert.DoesNotContain("_heading", source);
        Assert.DoesNotContain("WindowChrome.Apply", source);
        Assert.DoesNotContain("WindowChromeBar _chrome", source);
        Assert.DoesNotContain("WindowStartupLocation", source);
        Assert.Equal(footer, source.Contains("DialogFooter.Build(", StringComparison.Ordinal));
        foreach (string obsolete in new[] { "archive.cleanup.close", "transfer.import.close", "mediahash.close", "postFilter.close", "tags.media.close",
            "tags.manage.close", "import.close", "urltext.export.close", "filename.search.close", "media.rating.close" })
            Assert.DoesNotContain("\"" + obsolete + "\"", source);
    }

    [Theory]
    [InlineData("Desktop/Shell/MainWindow.GalleryActions.cs", "Name = \"GalleryDetailsDialog\"")]
    [InlineData("Desktop/Views/Archive/ArchivePage.Commands.cs", "private async Task ShowArchiveMetadataAsync(")]
    public void ReadOnlyDetailsDialogsHaveNeitherHeadingNorLoneCloseButton(string path, string anchor)
    {
        string source = File.ReadAllText(Source(path));
        int start = source.IndexOf(anchor, StringComparison.Ordinal);
        Assert.True(start >= 0, anchor);
        string part = source[start..Math.Min(source.Length, start + 1800)];
        Assert.Contains("DialogWindow.Create(", source[(path.EndsWith("GalleryActions.cs", StringComparison.Ordinal) ? start - 400 : start)..Math.Min(source.Length, start + 1800)]);
        Assert.Contains("DialogEscape.Attach(dialog)", part);
        Assert.Contains("footer: null", part);
        Assert.DoesNotContain("heading", part, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Button close", part);
    }

    [Fact]
    public void TheAboutWindowHasNoLoneCloseButtonAndClosesOnEscapeThroughThePolicy()
    {
        string xaml = File.ReadAllText(Source("Desktop/Views/About/AboutWindow.axaml"));
        string code = File.ReadAllText(Source("Desktop/Views/About/AboutWindow.axaml.cs"));
        Assert.DoesNotContain("CloseButton", xaml);
        Assert.DoesNotContain("DialogFrameFooter", xaml);
        Assert.DoesNotContain("CloseButton", code);
        Assert.Contains("DialogEscape.Attach(this);", code);
    }

    [Fact]
    public void AStatusAboveTheActionsKeepsTheFullWidthAndTheActionOrder()
    {
        using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
        TextBlock status = new() { Name = "Outcome" };
        Button first = new(), primary = new();
        Border footer = DialogFooter.Build(primary, new Control[] { first }, status, statusAbove: true);
        Assert.Contains("workspace-dialog-footer", footer.Classes);
        StackPanel stack = Assert.IsType<StackPanel>(footer.Child);
        Assert.Same(status, stack.Children[0]);
        Assert.Equal("Outcome", status.Name); // an existing name is kept
        WrapPanel actions = Assert.IsType<WrapPanel>(stack.Children[1]);
        Assert.Equal(new Control[] { first, primary }, actions.Children.ToArray());
        Assert.Equal(default, status.Margin);
    }

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
