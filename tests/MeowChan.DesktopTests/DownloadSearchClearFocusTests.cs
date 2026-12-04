using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using Semi.Avalonia.DataGrid;
using static MeowChan.DesktopTests.DownloadWindowFixture;

namespace MeowChan.DesktopTests;

// A folded download search that still filters shows a "Clear" button. The keyboard reaches it, Space or Enter clears the search, and the
// focus then goes back to the search toggle instead of being lost with the button.
[Collection("Localization")]
public sealed class DownloadSearchClearFocusTests
{
    [Fact]
    public void TheFoldedSearchClearButtonIsReachedByTabAndClearingReturnsTheFocusToTheToggle() =>
        Run(async fixture =>
        {
            MainWindow window = fixture.Window;
            fixture.ShowThreads([Thread(1), Thread(2)]);
            fixture.Select(1);
            var toggle = ById<ToggleButton>(window, "DownloadSearchButton");
            var field = ById<TextBox>(window, "DownloadSearchInput");
            var clear = fixture.Find<Button>("DownloadSearchClear");
            Assert.True(clear.Focusable);

            foreach (Key key in new[] { Key.Space, Key.Enter })
            {
                window.FocusDownloadSearch();
                fixture.Layout();
                field.Text = "Thread 1";
                using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(5));
                while (window.VisibleThreads.Count != 1) await Task.Delay(10, deadline.Token);
                Press(fixture, window, Key.Escape);
                Assert.False(field.IsVisible);
                Assert.True(clear.IsVisible && clear.IsEffectivelyEnabled);

                // From the toggle, Tab walks the visible stops until it reaches the clear button.
                Assert.True(toggle.Focus());
                int steps = 0;
                while (!clear.IsFocused)
                {
                    Assert.True(++steps < 80, "Tab never reached the clear button; focused " + window.FocusManager!.GetFocusedElement());
                    Press(fixture, window, Key.Tab);
                }

                Press(fixture, window, key);
                using CancellationTokenSource cleared = new(TimeSpan.FromSeconds(5));
                while (window.VisibleThreads.Count != 2) await Task.Delay(10, cleared.Token);
                fixture.Layout();
                Assert.Equal(string.Empty, field.Text);
                Assert.False(clear.IsVisible);
                Assert.True(toggle.IsFocused, "Focus should return to the search toggle, but is on " + window.FocusManager!.GetFocusedElement());
                Assert.False(field.IsVisible); // a folded search stays folded
            }
        }, () => Application.Current!.Styles.Insert(1, new DataGridSemiTheme()));

    private static T ById<T>(Visual root, string id) where T : Control =>
        Assert.Single(root.GetVisualDescendants().OfType<T>(), control => AutomationProperties.GetAutomationId(control) == id);

    private static void Press(DownloadWindowFixture fixture, TopLevel target, Key key)
    {
        PhysicalKey physical = key switch { Key.Tab => PhysicalKey.Tab, Key.Space => PhysicalKey.Space, Key.Enter => PhysicalKey.Enter, _ => PhysicalKey.Escape };
        target.KeyPress(key, RawInputModifiers.None, physical, null);
        target.KeyRelease(key, RawInputModifiers.None, physical, null);
        fixture.Layout();
    }
}
