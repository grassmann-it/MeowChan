using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Motion;

namespace MeowChan.DesktopTests;

// Rule 2.1 (polish plan 04.12.2026, X1/X4): feedback and managing actions at the left of the footer, the ways out
// on the right in platform order, and Tab walking the footer in that visual order through the real keyboard path.
[Collection("Avalonia global state")]
public sealed class DialogFooterLeadingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManagingActionsAndFeedbackStandLeftAndTheWayOutRightInTheVisualAndTabOrder(bool primaryFirst) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable desktop = PlatformManners.OverrideForTests(primaryFirst ? PlatformDesktop.Windows : PlatformDesktop.LinuxGnome);
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button rename = new() { Name = "Rename", Content = "Rename…" };
            Button delete = new() { Name = "Delete", Content = "Delete…", Classes = { "danger" } };
            Button close = new() { Name = "Close", Content = "Close" };
            Button save = new() { Name = "Save", Content = "Save", Classes = { "primary" } };
            TextBlock status = new() { Text = "Saved." };
            Border footer = DialogFooter.Build(save, [close], status, leading: [rename, delete]);
            Grid frame = DialogFrame.Build(null, new TextBox { Name = "Body", Text = "Body" }, footer);
            Window window = new() { Width = 760, Height = 300, Content = frame, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();
                DialogFooterRow row = Assert.IsType<DialogFooterRow>(footer.Child);
                Assert.False(row.Stacked);
                double X(Control control) => control.TranslatePoint(default, window)!.Value.X;
                Button first = primaryFirst ? save : close;
                Button last = primaryFirst ? close : save;
                Assert.True(X(rename) < X(delete) && X(delete) < X(status) && X(status) < X(first) && X(first) < X(last),
                    $"order {X(rename)} {X(delete)} {X(status)} {X(close)} {X(save)}");
                Assert.Equal(X(footer) + footer.Bounds.Width - footer.Padding.Right, X(last) + last.Bounds.Width, 1);
                Assert.Equal(save.TranslatePoint(default, window)!.Value.Y, rename.TranslatePoint(default, window)!.Value.Y, 1);
                Assert.Equal(DialogFooter.StatusName, status.Name);
                Assert.Contains("danger", delete.Classes); // the footer never changes a button's classes

                TextBox body = Assert.Single(frame.GetVisualDescendants().OfType<TextBox>());
                body.Focus();
                Dispatcher.UIThread.RunJobs();
                List<string?> visited = new() { FocusedName(window) };
                for (int step = 0; step < 4; step++)
                {
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Dispatcher.UIThread.RunJobs();
                    visited.Add(FocusedName(window));
                }
                Assert.Equal(new string?[] { "Body", "Rename", "Delete", first.Name, last.Name }, visited);
                window.KeyPress(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
                window.KeyRelease(Key.Tab, RawInputModifiers.Shift, PhysicalKey.Tab, null);
                Dispatcher.UIThread.RunJobs();
                Assert.Equal(first.Name, FocusedName(window));
            }
            finally { window.Close(); }
        });

    // R15: on Windows and KDE the primary action stands left of Cancel; the managing actions and the status stay at the left edge,
    // and Tab still walks left to right.
    [Fact]
    public void WithThePrimaryActionLeftTheManagingActionsStillStandFirstAndTabFollowsTheVisualOrder() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button rename = new() { Name = "Rename", Content = "Rename…" };
            Button close = new() { Name = "Close", Content = "Close" };
            Button save = new() { Name = "Save", Content = "Save", Classes = { "primary" } };
            TextBlock status = new() { Text = "Saved." };
            Border footer = DialogFooter.Build(save, [close], status, leading: [rename], order: DialogButtonOrder.PrimaryLeft);
            Grid frame = DialogFrame.Build(null, new TextBox { Name = "Body", Text = "Body" }, footer);
            Window window = new() { Width = 760, Height = 300, Content = frame, Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();
                double X(Control control) => control.TranslatePoint(default, window)!.Value.X;
                Assert.True(X(rename) < X(status) && X(status) < X(save) && X(save) < X(close),
                    $"order {X(rename)} {X(status)} {X(save)} {X(close)}");
                Assert.Equal(X(footer) + footer.Bounds.Width - footer.Padding.Right, X(close) + close.Bounds.Width, 1);

                TextBox body = Assert.Single(frame.GetVisualDescendants().OfType<TextBox>());
                body.Focus();
                Dispatcher.UIThread.RunJobs();
                List<string?> visited = new() { FocusedName(window) };
                for (int step = 0; step < 3; step++)
                {
                    window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    window.KeyRelease(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
                    Dispatcher.UIThread.RunJobs();
                    visited.Add(FocusedName(window));
                }
                Assert.Equal(new string?[] { "Body", "Rename", "Save", "Close" }, visited);
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ANarrowDialogPutsTheLeftGroupAboveTheActionsAndKeepsTheOrder() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Button rename = new() { Content = "Rename…", Width = 120 }, delete = new() { Content = "Delete…", Width = 120 };
            Button close = new() { Content = "Close", Width = 120 }, save = new() { Content = "Save", Width = 120 };
            TextBlock status = new() { Text = "The collection was saved.", TextWrapping = TextWrapping.Wrap };
            Border footer = DialogFooter.Build(save, [close], status, leading: [rename, delete]);
            Window window = new() { Width = 420, Height = 300, Content = DialogFrame.Build(null, new TextBlock(), footer), Classes = { MotionPolicy.OffClass } };
            try
            {
                window.Show();
                window.UpdateLayout();
                DialogFooterRow row = Assert.IsType<DialogFooterRow>(footer.Child);
                Assert.True(row.Stacked);
                double Y(Control control) => control.TranslatePoint(default, window)!.Value.Y;
                Assert.True(Y(rename) + rename.Bounds.Height <= Y(save), "the managing actions stand above the way out");
                Assert.True(save.TranslatePoint(default, window)!.Value.X > close.TranslatePoint(default, window)!.Value.X);
                Assert.InRange(status.Bounds.Width, 1, double.MaxValue);
                ContextGestures.KeyStroke(rename, Key.Tab, PhysicalKey.Tab);
                Assert.Same(delete, window.FocusManager?.GetFocusedElement());
                ContextGestures.KeyStroke(delete, Key.Tab, PhysicalKey.Tab);
                Assert.Same(close, window.FocusManager?.GetFocusedElement());
                ContextGestures.KeyStroke(close, Key.Tab, PhysicalKey.Tab);
                Assert.Same(save, window.FocusManager?.GetFocusedElement());
            }
            finally { window.Close(); }
        });

    [Fact]
    public void FillTakesLeadingActionsOutOfTheirXamlPanelAndWithoutThemTheFooterIsUnchanged()
    {
        using IDisposable desktop = PlatformManners.OverrideForTests(PlatformDesktop.LinuxGnome);
        Button rename = new(), save = new(), close = new();
        StackPanel xamlRow = new() { Children = { rename, close, save } };
        Border host = new();
        DialogFooter.Fill(host, save, [close], leading: [rename]);
        Assert.Empty(xamlRow.Children);
        DialogFooterRow row = Assert.IsType<DialogFooterRow>(host.Child);
        WrapPanel actions = Assert.IsType<WrapPanel>(row.Children[0]);
        Assert.Equal(new Control[] { close, save }, actions.Children.ToArray());
        WrapPanel lead = Assert.IsType<WrapPanel>(row.Children[1]);
        Assert.Equal(DialogFooter.LeadingName, lead.Name);
        Assert.Equal(new Control[] { rename }, lead.Children.ToArray());

        // A control given both as leading and as an action stays an action (one parent); no leading keeps the old shape.
        Button twice = new();
        Border both = DialogFooter.Build(twice, leading: [twice]);
        Assert.Empty(Assert.IsType<WrapPanel>(Assert.IsType<DialogFooterRow>(both.Child).Children[1]).Children);
        Assert.IsType<WrapPanel>(DialogFooter.Build(new Button(), leading: []).Child);
    }

    [Fact]
    public void LeadingActionsHaveTheirOwnWidthInTheStackingThreshold()
    {
        // The left group measures 218 DIP in total, including the 120 DIP of leading actions.
        Assert.True(DialogFooterRow.Stacks(437, 220, 218, 120));
        Assert.False(DialogFooterRow.Stacks(438, 220, 218, 120));
        Assert.False(DialogFooterRow.Stacks(437, 220, 218));
        Assert.False(DialogFooterRow.Stacks(420, 220, 0, 0));
    }

    private static string? FocusedName(Window window) => (window.FocusManager?.GetFocusedElement() as Control)?.Name;
}
