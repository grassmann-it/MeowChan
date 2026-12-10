using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class FirstRunDownloadSetupLayoutTests
{
    [Fact]
    public void TheDefaultWindowShowsSourceChoicesInEveryLanguageAndDetailsCanBeOpenedByKeyboard() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        Texts.Initialize();
        Texts.SetLanguage("en");
        BundledSourceInfo[] sources =
        [
            .. Enumerable.Range(1, 6).Select(index => new BundledSourceInfo("chan", $"chan{index}", $"Chan {index}", BundledSourceKind.Chan, index != 1, true)),
            .. Enumerable.Range(1, 10).Select(index => new BundledSourceInfo("booru", $"booru{index}", $"Booru {index}", BundledSourceKind.Booru, true, true))
        ];
        FirstRunSetupWindow window = new(new Config { DownloadPath = folder.Path },
            _ => throw new InvalidOperationException("The layout check must not commit."), bundledSources: sources,
            openContentSettings: _ => Task.CompletedTask);
        try
        {
            window.Show();
            window.PlatformImpl!.Activated?.Invoke();
            window.UpdateLayout();
            Assert.False(window.CanMaximize);
            Expander details = window.FindControl<Expander>("SetupDetails")!;
            TextBlock preview = window.FindControl<TextBlock>("SetupNormalizedPath")!;
            Assert.Null(window.FindControl<TextBlock>("SetupBandwidthUnlimited"));
            TextBlock bandwidthHint = window.FindControl<TextBlock>("SetupBandwidthHint")!;
            ScrollViewer body = window.FindControl<ScrollViewer>("DialogFrameBody")!;
            var viewport = body.GetVisualDescendants().OfType<ScrollContentPresenter>()
                .Single(presenter => presenter.TemplatedParent == body);
            Control[] choices =
            [
                window.FindControl<TextBlock>("SetupSourcesHeading")!,
                window.FindControl<Button>("SetupSourcesAllButton")!,
                window.FindControl<Button>("SetupSourcesSkipButton")!,
                .. window.GetVisualDescendants().OfType<CheckBox>().Where(box =>
                    AutomationProperties.GetAutomationId(box) is "SetupSourceToggle:chan1" or "SetupSourceToggle:booru1")
            ];
            Assert.Equal(5, choices.Length);
            foreach (var language in Texts.Languages)
            {
                Texts.SetLanguage(language.Code);
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Assert.Contains(Texts.T("settings.bandwidthUnlimited"), bandwidthHint.Text ?? string.Empty);
                Assert.False(details.IsExpanded);
                Assert.DoesNotContain(preview, viewport.GetVisualDescendants().Where(control => control.IsEffectivelyVisible));
                Assert.Equal(0, body.Offset.Y);
                foreach (Control choice in choices.Append(bandwidthHint))
                {
                    Assert.True(choice.IsEffectivelyVisible);
                    Point origin = choice.TranslatePoint(default, viewport)!.Value;
                    Assert.True(origin.Y >= 0 && origin.Y + choice.Bounds.Height <= viewport.Bounds.Height,
                        $"{language.Code}: {choice.Name ?? AutomationProperties.GetAutomationId(choice)} is outside the initial viewport ({origin.Y} + {choice.Bounds.Height} of {viewport.Bounds.Height}).");
                }
            }

            Texts.SetLanguage("en");
            Dispatcher.UIThread.RunJobs();
            TextBox parallelInput = window.FindControl<TextBox>("SetupParallelInput")!;
            Assert.True(parallelInput.Focus());
            Assert.Same(parallelInput, window.FocusManager?.GetFocusedElement());
            Control sourceSection = window.FindControl<Border>("SetupSourcesSection")!;
            var sourceTabStops = sourceSection.GetVisualDescendants().OfType<Control>()
                .Where(control => control is Button && control.IsEffectivelyVisible && control.IsEffectivelyEnabled && control.IsTabStop)
                .ToHashSet();
            Assert.Equal(sources.Length + 3, sourceTabStops.Count);
            for (int step = 0; step < sources.Length + 3; step++)
            {
                Press(Key.Tab, PhysicalKey.Tab);
                Control focused = Assert.IsAssignableFrom<Control>(window.FocusManager?.GetFocusedElement());
                Assert.True(sourceTabStops.Remove(focused), $"Tab visited {focused.Name ?? AutomationProperties.GetAutomationId(focused)}.");
            }
            Assert.Empty(sourceTabStops);
            Press(Key.Tab, PhysicalKey.Tab);
            Assert.True(details.IsKeyboardFocusWithin);
            Press(Key.Space, PhysicalKey.Space);
            Assert.True(details.IsExpanded);
            Assert.Contains(preview, viewport.GetVisualDescendants().Where(control => control.IsEffectivelyVisible));
            Assert.Equal(Texts.T("setup.folderPreview", folder.Path), preview.Text);
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }

        void Press(Key key, PhysicalKey physicalKey)
        {
            window.KeyPress(key, RawInputModifiers.None, physicalKey, null);
            window.KeyRelease(key, RawInputModifiers.None, physicalKey, null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
        }
    });
}
