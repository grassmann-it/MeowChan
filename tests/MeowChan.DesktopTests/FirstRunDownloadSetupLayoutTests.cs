using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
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
    public void FullSourceListsFormTwoColumnsAndClearTheFixedFooter() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using TempDirectory folder = new();
        Texts.Initialize();
        Texts.SetLanguage("de");
        string[] chanNames =
        [
            "2ch / Двач", "4chan", "7chan", "8chan.moe", "8kun", "BBW-Chan", "CapybaraChan",
            "Dobrochan Refuge", "Endchan", "Endchan Magrathea", "Fchan", "Kohlchan", "Lainchan",
            "Leftypol", "SushiChan", "Uboachan", "Wizchan"
        ];
        string[] booruNames =
        [
            "AIBooru", "Danbooru", "Derpibooru", "e621", "e926", "Gelbooru (gelbooru.com)",
            "Konachan (konachan.com)", "Safebooru (safebooru.org)", "yande.re"
        ];
        BundledSourceInfo[] sources =
        [
            .. chanNames.Select((name, index) => new BundledSourceInfo("chan", $"chan{index}", name,
                BundledSourceKind.Chan, index == 1, true, IsExperimental: index is 0 or 2 or 3 or 7 or 8 or 9 or 10 or 11 or 13)),
            .. booruNames.Select((name, index) => new BundledSourceInfo("booru", index == 5 ? "gelbooru" : $"booru{index}", name,
                BundledSourceKind.Booru, index == 1, true, RequiresAccount: index == 5))
        ];
        FirstRunSetupWindow window = new(new Config { DownloadPath = folder.Path },
            _ => throw new InvalidOperationException("The layout check must not commit."), bundledSources: sources,
            openContentSettings: _ => Task.CompletedTask);
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            Assert.Equal(WorkspaceMetrics.DialogPreferredSize(DialogSize.XL), window.ClientSize);
            ScrollViewer body = window.FindControl<ScrollViewer>("DialogFrameBody")!;
            var viewport = body.GetVisualDescendants().OfType<ScrollContentPresenter>()
                .Single(presenter => presenter.TemplatedParent == body);
            Assert.Equal(0d, body.Offset.Y);
            foreach (string listName in new[] { "SetupChanSourcesList", "SetupBooruSourcesList" })
            {
                Grid list = window.FindControl<Grid>(listName)!;
                var cells = list.Children.Select(choice => new Rect(choice.TranslatePoint(default, viewport)!.Value, choice.Bounds.Size)).ToArray();
                Assert.Equal(listName == "SetupChanSourcesList" ? chanNames.Length : booruNames.Length, cells.Length);
                Assert.True(cells[0].Right < cells[1].Left);
                Assert.InRange(cells[0].Width - cells[1].Width, -1, 1);
                for (int i = 0; i < cells.Length; i++)
                {
                    Rect cell = cells[i];
                    CheckBox toggle = Assert.IsType<CheckBox>(list.Children[i]);
                    TextBlock caption = Assert.IsType<TextBlock>(toggle.Content);
                    Assert.Single(caption.TextLayout.TextLines);
                    Assert.Equal(AutomationProperties.GetName(toggle), ToolTip.GetTip(toggle));
                    Assert.InRange(cell.Left - cells[i % 2].Left, -1, 1);
                    Assert.InRange(cell.Top, 0, viewport.Bounds.Height);
                    Assert.InRange(cell.Bottom, cell.Top, viewport.Bounds.Height);
                    if (i % 2 == 1) Assert.InRange(cell.Center.Y - cells[i - 1].Center.Y, -1, 1);
                }
            }
            var first = window.FindControl<Grid>("SetupChanSourcesList")!.Children.OfType<CheckBox>().First();
            var label = Assert.IsType<TextBlock>(first.Content);
            var maturity = Assert.IsType<Run>(label.Inlines![1]);
            Assert.Equal(" · " + Texts.T("sources.maturity.experimental"), maturity.Text);
            Assert.Contains(maturity.Text!, AutomationProperties.GetName(first));
        }
        finally
        {
            window.Close();
            Texts.SetLanguage("en");
        }
    });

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
