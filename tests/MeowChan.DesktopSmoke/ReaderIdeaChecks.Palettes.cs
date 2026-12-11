using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Theming;
using MeowChan.Interfaces;

namespace MeowChan.DesktopSmoke;

internal static partial class ReaderIdeaChecks
{
    internal static async Task CheckPalettesAsync(MainWindow owner, string scheme, string themeTag)
    {
        await using Fixture fixture = await OpenAsync(owner, "430", _ =>
        [
            new("430", 0, PostFieldPresence.All, Author: "Opening author", Html: "Opening post"),
            new("431", 1, PostFieldPresence.All, Author: "Reply author", Html: "Reply post",
                Attachments: [new CapturedAttachment(0, "palette-image", "original", "https://offline.invalid/palette.png", "palette.png")]),
            new("432", 2, PostFieldPresence.All, PostedAt: new DateTimeOffset(2026, 1, 1, 12, 0, 0, TimeSpan.Zero),
                Author: "Reader author", Subject: "Reader palette",
                Html: "Ordinary text<br>&gt;greentext<br><a href='#p430' class='quotelink'>&gt;&gt;430</a> "
                    + "<a href='#p433' class='quotelink'>&gt;&gt;433</a><br>https://example.test/reader<br>"
                    + "<code>sample code</code> and <s>sample spoiler</s>"),
            new("433", 3, PostFieldPresence.All, Html: "<a href='#p432' class='quotelink'>&gt;&gt;432</a> Reply card sample")
        ], classifier: new PaletteWarning());
        fixture.Window.Activate();
        using MediaNativeInput native = new(fixture.Window);
        await Program.WaitUntilAsync(() => fixture.Window.IsActive);
        ArchivePostRow row = fixture.List.Items.Cast<ArchivePostRow>().Single(post => post.Id == "432");
        ArchiveQuoteRow quote = row.Quotes.Single(candidate => candidate.Quote.Label == ">>430");
        fixture.List.SelectedItem = row;
        fixture.List.ScrollIntoView(row);
        await Program.WaitUntilAsync(() => fixture.List.ContainerFromItem(row) is ListBoxItem { IsSelected: true });
        await fixture.Page.SetRepliesExpandedAsync(row, true);
        await Program.WaitUntilAsync(() => row.RepliesExpanded && row.Replies.Count == 1 && !row.RepliesLoading);
        await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
        ListBoxItem card = Container(fixture, "432");
        ContentPresenter presenter = Presenter(card);
        ReaderBodyTextBlock body = Body(fixture, "432");
        Color shell = ThemePresetChecks.Solid(owner.Background);
        Color appCard = ThemePresetChecks.Solid(presenter.Background);

        string prefix = $"smoke-r1d-{themeTag}-reader";
        await CheckColorsAsync(fixture, native, row, quote, prefix + "-app");

        fixture.Page.ApplyReaderColorScheme(scheme);
        ReaderPalette preset = ReaderPalette.Find(scheme)!;
        await Program.WaitUntilAsync(() => ThemePresetChecks.Solid(presenter.Background) == Color.Parse(preset.Selected));
        Require(ThemePresetChecks.Solid(fixture.List.Background) == Color.Parse(preset.Canvas)
            && ThemePresetChecks.Solid(owner.Background) == shell && ReferenceEquals(body, Body(fixture, "432"))
            && ReferenceEquals(row, fixture.List.SelectedItem), "Changing the reader scheme lost its scope, selection or post visual.");
        await CheckColorsAsync(fixture, native, row, quote, prefix + "-classic");
        await CheckLiveThemeAsync(fixture, row, presenter, body, prefix);

        fixture.Page.ApplyReaderColorScheme(ReaderPalette.AppTheme);
        await Program.WaitUntilAsync(() => ThemePresetChecks.Solid(presenter.Background) == appCard);
        Require(ThemePresetChecks.Solid(owner.Background) == shell, "Resetting the reader scheme changed the shell.");
    }

    private static async Task CheckColorsAsync(Fixture fixture, MediaNativeInput native, ArchivePostRow row, ArchiveQuoteRow quote, string capture)
    {
        ListBoxItem card = Container(fixture, row.Id);
        ContentPresenter presenter = Presenter(card);
        ReaderBodyTextBlock body = Body(fixture, row.Id);
        await native.MoveAsync(fixture.Window, new Point(fixture.Window.ClientSize.Width - 12, 12));
        Require(card.Focus(NavigationMethod.Tab), "Could not apply keyboard focus to the selected reader card.");
        await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
        Require(presenter.BorderThickness.Top == 2, "The selected reader card has no keyboard focus edge.");
        ThemePresetChecks.Readable(presenter.BorderBrush, presenter.Background, $"{capture} focus on selected post", 3);
        ThemePresetChecks.Readable(body.Foreground, presenter.Background, $"{capture} body on selected post");
        TextBlock author = card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == "Reader author");
        CheckText(author, presenter.Background, "Reader.Author", "author");
        TextBlock posted = card.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == row.Posted && text.IsEffectivelyVisible);
        CheckText(posted, ThemePresetChecks.Backdrop(posted), "Reader.Muted", "post timestamp");
        Run GetRun(string text) => body.Inlines!.OfType<Run>().Single(run => run.Text?.Contains(text, StringComparison.Ordinal) == true);
        foreach (string text in new[] { ">>430", ">>433", ">greentext", "https://example.test/reader" })
            ThemePresetChecks.Readable(GetRun(text).Foreground, presenter.Background, $"{capture} {text}");
        foreach (string reference in new[] { ">>430", ">>433" })
            Require(ThemePresetChecks.Solid(GetRun(reference).Foreground) == Token(body, "Reader.Link"),
                "A quote did not resolve to the selected reader link color.");

        Button replyButton = card.GetVisualDescendants().OfType<Button>()
            .Single(button => button.IsEffectivelyVisible && button.Classes.Contains("reader-reply-card"));
        var replyFace = replyButton.GetVisualDescendants().OfType<ContentPresenter>().Single();
        Require(replyFace.BorderThickness == new Thickness(2, 0, 0, 0)
            && ThemePresetChecks.Solid(replyFace.BorderBrush) == Token(replyFace, "Workspace.Accent"),
            "The selected post's reply must have a 2 DIP accent bar.");
        IBrush railBackdrop = ThemePresetChecks.Backdrop(replyFace);
        ThemePresetChecks.Readable(replyFace.BorderBrush, railBackdrop, $"{capture} reply rail", 3);
        ArchiveQuoteRow reply = row.Replies.Single();
        TextBlock replyNumber = replyButton.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Text == reply.ReplyNumber && text.IsEffectivelyVisible);
        CheckText(replyNumber, railBackdrop, "Workspace.Accent", "reply number");
        TextBlock replyByline = replyButton.GetVisualDescendants().OfType<TextBlock>()
            .Single(text => text.Text == reply.ReplyByline && text.IsEffectivelyVisible);
        CheckText(replyByline, railBackdrop, "Workspace.Muted", "reply byline");

        Run spoiler = GetRun("sample spoiler");
        Require(body.HasHiddenSpoilers && body.SpoilerOutlineAreas.Count > 0
            && ThemePresetChecks.Solid(body.SpoilerOutlineBrush) == Token(body, "Reader.Border")
            && ThemePresetChecks.Solid(spoiler.Background) == Token(body, "Reader.Spoiler")
            && ThemePresetChecks.Solid(spoiler.Foreground) == ThemePresetChecks.Solid(spoiler.Background),
            "The hidden spoiler lost its masking or outline.");
        ThemePresetChecks.Readable(body.SpoilerOutlineBrush, presenter.Background, $"{capture} spoiler outline on card", 3);
        ThemePresetChecks.Readable(body.SpoilerOutlineBrush, spoiler.Background, $"{capture} spoiler outline on its fill", 3);
        Program.CaptureWindow(fixture.Window, capture + ".png");

        body.SpoilersRevealed = true;
        await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
        Require(!body.HasHiddenSpoilers && body.SpoilerOutlineAreas.Count == 0, "The revealed spoiler kept its hidden outline.");
        foreach (string text in new[] { "sample code", "sample spoiler" })
        {
            Run run = GetRun(text);
            ThemePresetChecks.Readable(run.Foreground ?? body.Foreground, run.Background, $"{capture} {text}");
        }
        Require(body.Focus(NavigationMethod.Tab), "Could not focus the post text for selection.");
        body.SelectionStart = 0;
        body.SelectionEnd = "Ordinary text".Length;
        ThemePresetChecks.Readable(body.SelectionForegroundBrush, body.SelectionBrush, $"{capture} selected text");
        await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
        Program.CaptureWindow(fixture.Window, capture + "-selection.png");
        body.SelectionStart = body.SelectionEnd = 0;
        body.SpoilersRevealed = false;

        await CheckAttachmentAsync(fixture, native, capture);
        fixture.Page.RequestQuotePreview(quote, body, default, immediate: true, pointer: false);
        Popup popup = fixture.Page.FindControl<Popup>("QuotePreviewPopup")!;
        Border preview = fixture.Page.FindControl<Border>("QuotePreviewCard")!;
        await Program.WaitUntilAsync(() => fixture.Page.IsQuotePreviewOpen && preview.Bounds is { Width: > 0, Height: > 0 });
        TextBlock textBody = fixture.Page.FindControl<TextBlock>("QuotePreviewBody")!;
        Require(ThemePresetChecks.Solid(preview.Background) == Token(body, "Reader.Card"), "The quote popup ignored the reader scheme.");
        ThemePresetChecks.Readable(textBody.Foreground, preview.Background, $"{capture} quote preview text");
        TextBlock previewHeader = fixture.Page.FindControl<TextBlock>("QuotePreviewHeader")!;
        CheckText(previewHeader, preview.Background, "Reader.Author", "quote preview header");
        SavePopup(popup, fixture.Window, capture + "-quote-popup.png");
        fixture.Page.CloseQuotePreview();

        void CheckText(TextBlock text, IBrush? backdrop, string token, string state)
        {
            ThemePresetChecks.Readable(text.Foreground, backdrop, $"{capture} {state}");
            Require(ThemePresetChecks.Solid(text.Foreground) == Token(body, token), $"{state} ignored the reader palette.");
        }
    }

    private static async Task CheckAttachmentAsync(Fixture fixture, MediaNativeInput native, string capture)
    {
        ListBoxItem card = Container(fixture, "431");
        ContentPresenter presenter = Presenter(card);
        ArchiveAttachmentView attachment = card.GetVisualDescendants().OfType<ArchiveAttachmentView>().Single();
        string missing = Texts.T("archive.notSaved");
        await Program.WaitUntilAsync(() => attachment.PreviewStatus == missing);
        TextBlock status = attachment.GetVisualDescendants().OfType<TextBlock>().Single(text => text.IsEffectivelyVisible && text.Text == missing);
        // The placeholder is behind the status in the preview button, outside the text's ancestor chain.
        Border placeholder = ((LetterboxPanel)attachment.PreviewButton.Content!).Children.OfType<Border>().Single();
        Require(placeholder.IsEffectivelyVisible && placeholder.Bounds is { Width: > 0, Height: > 0 }, "The missing attachment has no visible placeholder.");
        ThemePresetChecks.Readable(status.Foreground, placeholder.Background, $"{capture} missing attachment");
        Require(ThemePresetChecks.Solid(status.Foreground) == Token(card, "Reader.Text")
            && ThemePresetChecks.Solid(placeholder.Background) == Token(card, "Reader.Card"), "The missing attachment ignored the reader palette.");

        ArchiveFavoriteButton button = attachment.GetVisualDescendants().OfType<ArchiveFavoriteButton>().Single();
        ArchiveAttachmentRow media = (ArchiveAttachmentRow)attachment.DataContext!;
        bool marked = false;
        // Set only the fixture's favorite inputs. The card, template and heart use their production bindings.
        media.FavoriteAvailable = () => true;
        media.IsFavorite = () => marked;
        attachment.RefreshFavorite();
        await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
        Require(!card.IsSelected && presenter.BorderThickness.Left == 3 && presenter.BorderThickness.Top == 1,
            "The unselected highlight lost its warning edge.");
        ThemePresetChecks.Readable(presenter.BorderBrush, presenter.Background, $"{capture} warning on card", 3);
        ThemePresetChecks.Readable(presenter.BorderBrush, fixture.List.Background, $"{capture} warning on canvas", 3);
        CheckHeart(false, presenter.Background);
        Program.CaptureWindow(fixture.Window, capture + "-favorite-off.png");
        marked = true;
        attachment.RefreshFavorite();
        await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
        CheckHeart(true, presenter.Background);
        await native.MoveAsync(button);
        await Program.WaitUntilAsync(() => button.IsPointerOver);
        ContentPresenter heartSurface = button.GetVisualDescendants().OfType<ContentPresenter>().First();
        Require(ThemePresetChecks.Solid(heartSurface.Background) == Token(button, "Reader.Hover"), "The hovered heart ignored the reader palette.");
        CheckHeart(true, heartSurface.Background);
        Program.CaptureWindow(fixture.Window, capture + "-favorite-hover.png");
        await native.MoveAsync(fixture.Window, new Point(fixture.Window.ClientSize.Width - 12, 12));

        void CheckHeart(bool filled, IBrush? backdrop)
        {
            Require(button.IsEnabled && FavoriteStar.MarkOf(button.Content) == filled && button.IsChecked == filled, "The heart state did not render.");
            var icon = (Avalonia.Controls.Shapes.Path)((Border)button.Content!).Child!;
            Require(ThemePresetChecks.Solid(icon.Stroke) == Token(button, filled ? "Reader.Favorite" : "Reader.Text"),
                "The heart inherited the shell's color.");
            ThemePresetChecks.Readable(icon.Stroke, backdrop, $"{capture} {(filled ? "filled" : "outline")} heart", 3);
            if (filled) ThemePresetChecks.Readable(icon.Fill, backdrop, $"{capture} filled heart interior", 3);
        }
    }

    private static async Task CheckLiveThemeAsync(Fixture fixture, ArchivePostRow row, ContentPresenter presenter,
        ReaderBodyTextBlock body, string capture)
    {
        Application app = Application.Current!;
        ThemeVariant? saved = app.RequestedThemeVariant;
        ThemeVariant other = fixture.Window.ActualThemeVariant == ThemeVariant.Dark
            ? ThemePreference.SepiaVariant : ThemeVariant.Dark;
        Color classicCard = ThemePresetChecks.Solid(presenter.Background);
        Color classicSelection = ThemePresetChecks.Solid(body.SelectionBrush);
        await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
        double scrollBefore = ListScroll(fixture).Offset.Y;
        try
        {
            app.RequestedThemeVariant = other;
            await Program.WaitUntilAsync(() => fixture.Window.ActualThemeVariant == other);
            Require(ThemePresetChecks.Solid(presenter.Background) == classicCard
                && ThemePresetChecks.Solid(body.SelectionBrush) == classicSelection, "The app theme changed the classic card or selection brush.");
            Program.CaptureWindow(fixture.Window, capture + "-classic-live.png");
            fixture.Page.ApplyReaderColorScheme(ReaderPalette.AppTheme);
            await Program.WaitUntilAsync(() => ThemePresetChecks.Solid(presenter.Background) == Token(fixture.Window, "Reader.Selected")
                && ThemePresetChecks.Solid(body.SelectionBrush) == Token(fixture.Window, "Reader.Link"));
            await Dispatcher.UIThread.InvokeAsync(fixture.Window.UpdateLayout, DispatcherPriority.Background);
            Require(ReferenceEquals(fixture.List.SelectedItem, row) && ReferenceEquals(body, Body(fixture, row.Id))
                && Math.Abs(ListScroll(fixture).Offset.Y - scrollBefore) <= 1,
                "Live theme switching changed the post or reading position.");
            Program.CaptureWindow(fixture.Window, capture + "-app-live.png");
        }
        finally { app.RequestedThemeVariant = saved; }
    }

    private static ContentPresenter Presenter(ListBoxItem card) => card.GetVisualDescendants().OfType<ContentPresenter>().First();

    private sealed class PaletteWarning : IReaderPostClassifier
    {
        public bool IsActive(ResourceId thread) => true;
        public bool UsesQuoteGraph => false;
        public long Revision => 0;

        public void Classify(ArchivedThreadView thread, ReaderQuoteGraph? graph, ReaderPostVerdict[] verdicts, CancellationToken token)
        {
            int index = thread.FindPostIndex("431");
            if (index >= 0) verdicts[index] = new(ReaderPostVisibility.Shown, ReaderPostMarks.Highlight, null);
        }
    }
}
