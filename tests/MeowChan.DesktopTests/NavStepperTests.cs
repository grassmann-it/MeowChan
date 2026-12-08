using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class NavStepperTests
{
    [Fact]
    public void PageFieldKeepsItsWidthAndSendsOnlyAcceptedValues() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        PageStepper pages = new("Test", "TestPrevious", "TestNext");
        pages.PresentLabel("Page");
        pages.Reserve("1,000", "of 1,000", "/1,000");
        List<int> jumps = [];
        pages.Jump += jumps.Add;
        pages.EvaluateJump = text => text == "7" ? (7, null) : (null, "Enter a whole page number.");
        Window window = new() { Content = pages, Width = 480, Height = 140 };
        try
        {
            window.Show();
            window.Activate();
            Present("1", known: false);
            TextBlock total = Assert.Single(pages.GetVisualDescendants().OfType<TextBlock>(), block => block.Name == "TestPageTotal");
            Assert.False(total.IsVisible);
            Assert.True(pages.First.IsVisible);
            double width = pages.DesiredSize.Width;
            Present("1000", known: true);
            Assert.Equal(width, pages.DesiredSize.Width);
            Assert.Equal("of 1,000", total.Text);
            pages.Compact = true;
            ContextGestures.Settle(window);
            Assert.False(pages.First.IsVisible);
            Assert.Equal("/1,000", total.Text);
            Assert.True(pages.DesiredSize.Width < width);
            Assert.True(pages.Number.Focus());
            ContextGestures.Settle(window);
            Assert.Equal("1000", pages.Number.SelectedText);

            pages.Number.Text = "abc";
            Send(Key.Enter, PhysicalKey.Enter);
            Assert.Empty(jumps);
            Assert.Equal("Enter a whole page number.", AutomationProperties.GetHelpText(pages.Number));
            Assert.True(pages.Number.Classes.Contains("workspace-invalid"));
            Send(Key.Escape, PhysicalKey.Escape);
            Assert.Equal("1000", pages.Number.Text);
            Assert.False(pages.Number.Classes.Contains("workspace-invalid"));
            pages.Number.Text = "7";
            Send(Key.Enter, PhysicalKey.Enter);
            Assert.Equal(7, Assert.Single(jumps));

            void Present(string number, bool known)
            {
                pages.Present(number, known ? "of 1,000" : null, known ? "/1,000" : null, "Page number", "Press Enter");
                ContextGestures.Settle(window);
            }

            void Send(Key key, PhysicalKey physicalKey) => ContextGestures.KeyStroke(pages.Number, key, physicalKey, RawInputModifiers.None);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void ItemValueSupportsMoreAndBothValueIconsAreRegistered() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ItemStepper items = new("TestItems", "TestPrevious", "TestNext");
        items.PresentLabel("Item");
        items.Reserve("40/40+");
        items.Present(3, 40, "Item 3 of 40 or more", marked: true, more: true);
        TextBlock value = Assert.Single(items.GetVisualDescendants().OfType<TextBlock>(), block => block.Name == "TestItemsValue");
        Assert.Equal("3/40+", value.Text);
        Assert.True(value.Classes.Contains("nav-stepper-marked"));
        Assert.Equal(AutomationLiveSetting.Off, AutomationProperties.GetLiveSetting(value));
        Assert.Contains("3 of 40", AutomationProperties.GetName(value));
        foreach (string role in new[] { "image", "file-text" })
        {
            Assert.True(IconCatalog.Contains(role));
            Assert.NotNull(IconCatalog.FindGlyph(role));
        }
    });
}
