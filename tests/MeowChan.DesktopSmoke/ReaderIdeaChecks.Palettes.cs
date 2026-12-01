using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopSmoke;

internal static partial class ReaderIdeaChecks
{
    internal static async Task CheckPalettesAsync(MainWindow owner, string scheme, string themeTag)
    {
        await using Fixture fixture = await OpenAsync(owner, "430", _ =>
        [
            new("430", 0, PostFieldPresence.All, Author: "Opening author", Html: "Opening post"),
            new("431", 1, PostFieldPresence.All, Author: "Reply author", Html: "Reply post"),
            new("432", 2, PostFieldPresence.All, Author: "Reader author", Subject: "Reader palette",
                Html: "Ordinary text<br>&gt;greentext<br><a href='#p430' class='quotelink'>&gt;&gt;430</a> "
                    + "<a href='#p431' class='quotelink'>&gt;&gt;431</a><br>https://example.test/reader<br>"
                    + "<code>sample code</code> and <s>sample spoiler</s>")
        ]);
        ArchivePostRow row = fixture.List.ItemsSource!.Cast<ArchivePostRow>().Single(post => post.Id == "432");
        fixture.List.SelectedItem = row;
        fixture.List.ScrollIntoView(row);
        await Program.WaitUntilAsync(() => fixture.List.ContainerFromItem(row) is ListBoxItem { IsSelected: true });
        await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
        ListBoxItem card = Container(fixture, "432");
        ContentPresenter presenter = card.GetVisualDescendants().OfType<ContentPresenter>().First();
        ReaderBodyTextBlock body = Body(fixture, "432");
        Color shell = ThemePresetChecks.Solid(owner.Background);
        Color appCard = ThemePresetChecks.Solid(presenter.Background);
        fixture.Window.Activate();
        await Program.WaitUntilAsync(() => fixture.Window.IsActive);
        Require(card.Focus(NavigationMethod.Tab), "Could not apply keyboard focus to the selected reader card.");
        await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
        Program.CaptureWindow(fixture.Window, $"smoke-r1d-{themeTag}-reader-app.png");

        fixture.Page.ApplyReaderColorScheme(scheme);
        await Program.WaitUntilAsync(() => ThemePresetChecks.Solid(presenter.Background) != appCard);
        ReaderPalette preset = ReaderPalette.Find(scheme)!;
        Require(ThemePresetChecks.Solid(presenter.Background) == Color.Parse(preset.Selected)
            && ThemePresetChecks.Solid(fixture.List.Background) == Color.Parse(preset.Canvas)
            && ThemePresetChecks.Solid(owner.Background) == shell && ReferenceEquals(body, Body(fixture, "432"))
            && ReferenceEquals(row, fixture.List.SelectedItem), "Changing the reader scheme lost its scope, selection or existing post visual.");
        await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
        Require(presenter.BorderThickness.Top == 2, "The selected reader card has no keyboard focus edge.");
        ThemePresetChecks.Readable(presenter.BorderBrush, presenter.Background, $"{scheme} focus on selected post", 3);
        ThemePresetChecks.Readable(body.Foreground, presenter.Background, $"{scheme} body on selected post");
        TextBlock author = card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Reader author");
        ThemePresetChecks.Readable(author.Foreground, presenter.Background, $"{scheme} author");

        ArchiveQuoteRow quote = row.Quotes.Single(candidate => candidate.Quote.Label == ">>430");
        Run GetRun(string text) => body.Inlines!.OfType<Run>().Single(run => run.Text?.Contains(text, StringComparison.Ordinal) == true);
        foreach (string text in new[] { ">>430", ">>431", ">greentext", "https://example.test/reader" })
            ThemePresetChecks.Readable(GetRun(text).Foreground, presenter.Background, $"{scheme} {text}");
        foreach (string reference in new[] { ">>430", ">>431" })
            Require(ThemePresetChecks.Solid(GetRun(reference).Foreground) == Color.Parse(preset.Link),
                "A quote did not use the reader link color.");
        body.SpoilersRevealed = true;
        foreach (string text in new[] { "sample code", "sample spoiler" })
        {
            Run run = GetRun(text);
            ThemePresetChecks.Readable(run.Foreground ?? body.Foreground, run.Background, $"{scheme} {text}");
        }
        ThemePresetChecks.Readable(body.SelectionForegroundBrush, body.SelectionBrush, $"{scheme} selected text");
        Program.CaptureWindow(fixture.Window, $"smoke-r1d-{themeTag}-reader-classic.png");

        fixture.Page.RequestQuotePreview(quote, body, default, immediate: true, pointer: false);
        await Program.WaitUntilAsync(() => fixture.Page.IsQuotePreviewOpen);
        Border preview = fixture.Page.FindControl<Border>("QuotePreviewCard")!;
        TextBlock textBody = fixture.Page.FindControl<TextBlock>("QuotePreviewBody")!;
        Require(ThemePresetChecks.Solid(preview.Background) == Color.Parse(preset.Card), "The quote popup ignored the reader scheme.");
        ThemePresetChecks.Readable(textBody.Foreground, preview.Background, $"{scheme} quote preview text");

        fixture.Page.ApplyReaderColorScheme(ReaderPalette.AppTheme);
        await Program.WaitUntilAsync(() => ThemePresetChecks.Solid(presenter.Background) == appCard);
        Require(ThemePresetChecks.Solid(owner.Background) == shell, "Resetting the reader scheme changed the shell.");
    }
}
