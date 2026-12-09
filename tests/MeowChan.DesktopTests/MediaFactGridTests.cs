using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class MediaFactGridTests
{
    [Theory]
    [InlineData(280)]
    [InlineData(460)]
    public void CompactFactsOmitUnknownFieldsForFolderMedia(int width) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        MediaSidebarFacts facts = new() { Width = width };
        Window window = new() { Width = 560, Height = 300, Content = facts };
        try
        {
            window.Show();
            facts.Show("Folder: fixtures", "Poster", "25.11.", "file.png", "2 KiB", "99 × 50", null);
            ContextGestures.Settle(window);
            var author = SidePanelDesignTests.ById<SelectableTextBlock>(facts, "ReaderMediaSidebarFactAuthor");
            var posted = SidePanelDesignTests.ById<SelectableTextBlock>(facts, "ReaderMediaSidebarFactPosted");
            var dimensions = SidePanelDesignTests.ById<SelectableTextBlock>(facts, "ReaderMediaSidebarFactDimensions");
            Assert.True(author.IsEffectivelyVisible);
            Assert.True(posted.IsEffectivelyVisible);

            facts.Show("Folder: fixtures", null, null, "file.png", null, "1600 × 900", null);
            ContextGestures.Settle(window);
            Assert.False(author.IsEffectivelyVisible);
            Assert.False(posted.IsEffectivelyVisible);
            Assert.False(SidePanelDesignTests.ById<SelectableTextBlock>(facts, "ReaderMediaSidebarFactSize").IsEffectivelyVisible);
            Assert.Equal("1600 × 900", dimensions.Text);
            Assert.True(dimensions.IsEffectivelyVisible);
            Assert.DoesNotContain(facts.GetVisualDescendants().OfType<TextBlock>(),
                text => text.IsEffectivelyVisible && (text.Text == "—" || text.Text == "·"));

            facts.Show("", null, "25.11.", "", null, null, null);
            ContextGestures.Settle(window);
            Assert.Single(facts.RowDefinitions);
            Assert.True(posted.IsEffectivelyVisible);
            Assert.Equal(0, Grid.GetRow(Assert.IsAssignableFrom<Grid>(posted.Parent)));
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("en", 384, 2)]
    [InlineData("de", 384, 2)]
    [InlineData("ru", 384, 2)]
    [InlineData("ko", 384, 2)]
    [InlineData("ru", 560, 3)]
    public void LateDimensionsUseTheFullLocalizedLabelAndFillTheNextCell(string language, int width, int columns) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            string previous = Texts.Language;
            Texts.SetLanguage(language);
            MediaSidebarFacts facts = new() { Width = width };
            Window window = new() { Width = 600, Height = 300, Content = facts };
            try
            {
                window.Show();
                Assert.Equal(language, Texts.Language);
                facts.Show("Board", " ", null, "reader.png", null, null, null);
                ContextGestures.Settle(window);
                AssertPackedFacts(facts, 2, "Location", "File");

                facts.Show("Board", " ", null, "reader.png", null, "1800 × 1000", null);
                ContextGestures.Settle(window);
                AssertPackedFacts(facts, columns, "Location", "File", "Dimensions");
                var dimensions = SidePanelDesignTests.ById<SelectableTextBlock>(facts, "ReaderMediaSidebarFactDimensions");
                Assert.Equal("1800 × 1000", dimensions.Text);
                Assert.Equal(Texts.T("media.fact.dimensions"), FactLabel(dimensions).Text);
                Assert.All(facts.GetVisualDescendants().OfType<SelectableTextBlock>().Where(value => value.IsEffectivelyVisible),
                    value => Assert.Single(FactLabel(value).TextLayout.TextLines));
            }
            finally
            {
                window.Close();
                Texts.SetLanguage(previous);
            }
        });

    [Fact]
    public void LargerLabelsReduceColumnCountAndCanWrapAboveTheirValues() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        Texts.Initialize();
        string previous = Texts.Language;
        Texts.SetLanguage("de");
        MediaSidebarFacts facts = new() { Width = 384 };
        Window window = new() { Width = 600, Height = 400, Content = facts };
        try
        {
            window.Show();
            facts.Show("Board", null, null, "reader.png", "2 KiB", "1800 × 1000", null);
            ContextGestures.Settle(window);
            AssertPackedFacts(facts, 2, "Location", "File", "Size", "Dimensions");
            var dimensions = SidePanelDesignTests.ById<SelectableTextBlock>(facts, "ReaderMediaSidebarFactDimensions");
            TextBlock label = FactLabel(dimensions);
            double initialSize = label.FontSize;
            double initialWidth = label.TextLayout.Width;

            label.FontSize = initialSize * 240 / initialWidth;
            ContextGestures.Settle(window);
            AssertPackedFacts(facts, 1, "Location", "File", "Size", "Dimensions");
            Assert.True(facts.ShowsFileAndSize);
            Assert.Single(label.TextLayout.TextLines);
            Assert.Equal(label.Bounds.Top, dimensions.Bounds.Top, 0.5);

            label.FontSize = initialSize * 480 / initialWidth;
            ContextGestures.Settle(window);
            AssertPackedFacts(facts, 1, "Location", "File", "Size", "Dimensions");
            Assert.True(label.TextLayout.TextLines.Count > 1);
            Assert.Equal(label.Bounds.Bottom, dimensions.Bounds.Top, 0.5);

            label.FontSize = initialSize;
            ContextGestures.Settle(window);
            AssertPackedFacts(facts, 2, "Location", "File", "Size", "Dimensions");
        }
        finally
        {
            window.Close();
            Texts.SetLanguage(previous);
        }
    });

    private static void AssertPackedFacts(MediaSidebarFacts facts, int columns, params string[] ids)
    {
        Assert.Equal(columns, facts.ColumnDefinitions.Count);
        Assert.Equal((ids.Length + columns - 1) / columns, facts.RowDefinitions.Count);
        SelectableTextBlock[] values = facts.GetVisualDescendants().OfType<SelectableTextBlock>()
            .Where(value => value.IsEffectivelyVisible).ToArray();
        Assert.Equal(ids.Select(id => "ReaderMediaSidebarFact" + id), values.Select(AutomationProperties.GetAutomationId));
        for (int i = 0; i < values.Length; i++)
        {
            Grid field = Assert.IsAssignableFrom<Grid>(values[i].Parent);
            Assert.Equal(i / columns, Grid.GetRow(field));
            Assert.Equal(i % columns, Grid.GetColumn(field));
            TextBlock label = FactLabel(values[i]);
            Assert.True(label.IsEffectivelyVisible);
            Assert.DoesNotContain(label.TextLayout.TextLines, line => line.HasCollapsed || line.HasOverflowed);
            Assert.InRange(label.TextLayout.Width, 1, label.Bounds.Width + 1);
            Assert.InRange(label.TextLayout.Height, 1, label.Bounds.Height + 1);
        }
    }

    private static TextBlock FactLabel(SelectableTextBlock value) =>
        Assert.Single(Assert.IsAssignableFrom<Grid>(value.Parent).Children.OfType<TextBlock>(), label => label != value);

    [Theory]
    [InlineData("en", 206)]
    [InlineData("de", 246)]
    [InlineData("en", 259)]
    [InlineData("de", 260)]
    [InlineData("en", 326)]
    [InlineData("de", 446)]
    public void FactsStackAtNarrowWidthsAndFileNamesRetainTheExtension(string language, int width) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            Texts.Initialize();
            Texts.SetLanguage(language);
            const string longName = "A-very-long-file-name-that-keeps-going-without-spaces-and-has-a-long-ending.png";
            MediaFactGrid facts = new("Facts") { Width = width };
            facts.Add(Texts.T("media.fact.file"), longName, fileName: true);
            facts.Add(Texts.T("media.fact.saved"), SizeText.Format(1476233));
            facts.Add(Texts.T("media.fact.source"), SizeText.Format(1476233));
            facts.Add(Texts.T("media.fact.author"), "");
            Window window = new() { Width = 520, Height = 320, Content = facts };
            try
            {
                window.Show();
                ContextGestures.Settle(window);
                SelectableTextBlock[] values = facts.Children.OfType<SelectableTextBlock>().ToArray();
                Assert.Equal(3, values.Length);
                Control[] labels = facts.Children.Where((_, index) => index % 2 == 0).ToArray();
                Assert.Equal(3, labels.Length);
                foreach ((SelectableTextBlock value, Control label) in values.Zip(labels))
                {
                    Assert.Equal(values[0].FontSize, value.FontSize);
                    Assert.Equal(values[0].FontWeight, value.FontWeight);
                    Assert.Equal(values[0].Bounds.Left, value.Bounds.Left, 0.5);
                    if (width < 260)
                    {
                        Assert.Equal(label.Bounds.Left, value.Bounds.Left, 0.5);
                        Assert.Equal(label.Bounds.Bottom + 2, value.Bounds.Top, 0.5);
                    }
                    else
                    {
                        Assert.InRange(label.Bounds.Width, 0, 120);
                        Assert.Equal(label.Bounds.Top, value.Bounds.Top, 0.5);
                    }
                }
                Assert.Contains("…", values[0].Text);
                Assert.EndsWith(".png", values[0].Text);
                Assert.Equal(longName, ToolTip.GetTip(values[0]));
                ContextGestures.RightClick(values[0]);
                ContextMenu menu = Assert.IsType<ContextMenu>(values[0].ContextMenu);
                Assert.True(menu.IsOpen);
                Assert.Equal(Texts.T("diagnostics.copy"), Assert.IsType<MenuItem>(Assert.Single(menu.Items)).Header);
                Assert.Single(MenuProbe.Entries(menu)).Activate();
                Assert.Equal(longName, BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));
            }
            finally
            {
                window.Close();
                Texts.SetLanguage("en");
            }
        });

    [Fact]
    public void SelectingAndCopyingTheExpandedFileNameIncludesItsHiddenMiddle() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string name = "expanded-file-name-with-a-long-middle-that-does-not-fit-in-the-panel.png";
        MediaFactGrid facts = new("ExpandedFacts") { Width = 206 };
        facts.Add(Texts.T("media.fact.file"), name, "ExpandedFile", fileName: true);
        Window window = new() { Width = 480, Height = 320, Content = facts };
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            var value = SidePanelDesignTests.ById<SelectableTextBlock>(facts, "ExpandedFile");
            AssertFullSelectionAndCopy(window, value, name);
        }
        finally { window.Close(); }
    });

    internal static void AssertFullSelectionAndCopy(Window window, SelectableTextBlock value, string name)
    {
        foreach (bool macOS in new[] { false, true })
        {
            KeyModifiers command = macOS ? KeyModifiers.Meta : KeyModifiers.Control;
            RawInputModifiers modifier = macOS ? RawInputModifiers.Meta : RawInputModifiers.Control;
            AvaloniaLocator.CurrentMutable.Bind<PlatformHotkeyConfiguration>().ToConstant(new PlatformHotkeyConfiguration(command));
            value.ClearSelection();
            ContextGestures.KeyStroke(value, Key.A, PhysicalKey.A, modifier);
            Assert.Equal(name, value.SelectedText);
            BooruComponentDispatcher.Wait(window.Clipboard!.SetTextAsync("before copy"));
            ContextGestures.KeyStroke(value, Key.C, PhysicalKey.C, modifier);
            Assert.Equal(name, BooruComponentDispatcher.Wait(window.Clipboard.TryGetTextAsync()));
        }
    }

    [Fact]
    public void TheFullLocationAndHashAreReachableFromTheKeyboardAndMacControlClick() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        const string location = "日本語 /研究/ · 123 · #456 ― 保存された投稿の保存場所";
        string hash = new('a', 64);
        MediaFactGrid facts = new("Facts") { Width = 206 };
        facts.Add(Texts.T("media.fact.location"), location, "FactLocation");
        facts.Add("SHA-256", hash, "FactHash");
        Window window = new() { Width = 480, Height = 320, Content = facts };
        ContextClick.MacOSForTests = true;
        try
        {
            window.Show();
            ContextGestures.Settle(window);
            VerifyCopy("FactLocation", location, ContextGestures.ShiftF10);
            VerifyCopy("FactHash", hash, target => ContextGestures.ControlClick(target));
        }
        finally { ContextClick.MacOSForTests = null; window.Close(); }

        void VerifyCopy(string id, string expected, Action<Control> open)
        {
            var value = Assert.Single(facts.Children.OfType<SelectableTextBlock>(), item => AutomationProperties.GetAutomationId(item) == id);
            Assert.Equal(expected, AutomationProperties.GetName(value));
            open(value);
            ContextMenu menu = Assert.IsType<ContextMenu>(value.ContextMenu);
            Assert.True(menu.IsOpen);
            Assert.Single(MenuProbe.Entries(menu), entry => entry.Id == "panel.copy-value").Activate();
            Assert.Equal(expected, BooruComponentDispatcher.Wait(window.Clipboard!.TryGetTextAsync()));
            menu.Close();
            ContextGestures.Settle(window);
        }
    });
}
