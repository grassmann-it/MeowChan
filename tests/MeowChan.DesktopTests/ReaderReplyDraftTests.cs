using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Archive;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Persistence;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class ReaderReplyDraftTests : IDisposable
{
    private const string Quote = "post.quote-in-draft";
    private const string Open = "post.open-reply-draft";

    public ReaderReplyDraftTests() { Texts.Initialize(); Texts.SetLanguage("en"); }
    public void Dispose() => Texts.SetLanguage("en");

    [Fact]
    public async Task PostMenuAppendsFullPostAndSelectedTextInInvocationOrder()
    {
        using ReaderArchiveTestFixture fixture = new();
        ArchivedThreadView view = await CaptureAsync(fixture, "a");
        fixture.Run(page =>
        {
            ReaderArchiveTestFixture.Load(page, view);
            TextBox editor = Editor(page);
            Assert.False(Panel(page).IsVisible);
            Assert.False(CopyButton(page).IsEnabled);
            Invoke(PostMenu(page, "101"), Open);
            Assert.True(Panel(page).IsVisible);
            Assert.True(string.IsNullOrEmpty(editor.Text));

            Invoke(PostMenu(page, "102"), Quote);
            Assert.Equal(">>102\n> Subject\n> Second body\n\n", editor.Text);
            Invoke(PostMenu(page, "101", "chosen <text>\r\n\r\nlast line"), Quote);
            Assert.Equal(">>102\n> Subject\n> Second body\n\n>>101\n> chosen <text>\n>\n> last line\n\n", editor.Text);
            Assert.Equal(editor.Text!.Length, editor.CaretIndex);
            Assert.True(CopyButton(page).IsEnabled);
        });
    }

    [Fact]
    public async Task ClipboardFailurePreservesEditedTextAndRetryCopiesItVerbatim()
    {
        using ReaderArchiveTestFixture fixture = new();
        ArchivedThreadView view = await CaptureAsync(fixture, "a");
        fixture.Run(page =>
        {
            ReaderArchiveTestFixture.Load(page, view);
            Invoke(PostMenu(page, "101"), Quote);
            TextBox editor = Editor(page);
            Button copy = CopyButton(page);
            string edited = editor.Text!.Replace("> First body", "> trimmed", StringComparison.Ordinal) + "My reply  \n";
            editor.Text = edited;
            List<string> attempts = new();
            page.CopyTextForTests = text =>
            {
                attempts.Add(text);
                return attempts.Count == 1
                    ? Task.FromException(new InvalidOperationException("Clipboard unavailable"))
                    : Task.CompletedTask;
            };

            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            TextBlock status = Control<TextBlock>(page, "ReaderReplyDraftStatus");
            Assert.True(status.IsVisible);
            Assert.Equal(Texts.T("post.copy.failed"), status.Text);
            Assert.Equal(edited, editor.Text);
            Assert.True(Panel(page).IsVisible);
            Assert.True(copy.IsEnabled);

            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new[] { edited, edited }, attempts);
            Assert.True(status.IsVisible);
            Assert.Equal(Texts.T("reader.replyDraft.copied"), status.Text);
            Assert.DoesNotContain("workspace-error", status.Classes);
            Assert.Equal(edited, editor.Text);
            editor.Text = " \n ";
            Assert.False(copy.IsEnabled);
            Assert.False(status.IsVisible);
            copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(2, attempts.Count);
        });
    }

    [Fact]
    public async Task PendingClipboardWriteKeepsTheCopyButtonEnabledAndIgnoresRepeatedActivation()
    {
        using ReaderArchiveTestFixture fixture = new();
        ArchivedThreadView view = await CaptureAsync(fixture, "a");
        fixture.Run(page =>
        {
            ReaderArchiveTestFixture.Load(page, view);
            Invoke(PostMenu(page, "101"), Quote);
            Button copy = CopyButton(page);
            AvaloniaSynchronizationContext.InstallIfNeeded();
            TaskCompletionSource pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int writes = 0;
            page.CopyTextForTests = _ => { writes++; return pending.Task; };
            try
            {
                copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, writes);
                Assert.True(copy.IsEnabled);
                copy.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, writes);
            }
            finally
            {
                pending.SetResult();
            }
            TextBlock status = Control<TextBlock>(page, "ReaderReplyDraftStatus");
            BooruComponentDispatcher.WaitUntil(() => status.IsVisible, "reply draft clipboard feedback");
            Assert.True(copy.IsEnabled);
        });
    }

    [Fact]
    public async Task DraftsSurviveSameThreadReloadAndRejectMenusFromAnotherThreadWithTheSamePostId()
    {
        using ReaderArchiveTestFixture fixture = new();
        ArchivedThreadView first = await CaptureAsync(fixture, "a");
        ArchivedThreadView second = await CaptureAsync(fixture, "b");
        fixture.Run(page =>
        {
            ReaderArchiveTestFixture.Load(page, first);
            ContextMenu oldMenu = PostMenu(page, "101");
            Invoke(oldMenu, Quote);
            TextBox editor = Editor(page);
            const string firstDraft = ">>101\n\nFirst reply";
            const string secondDraft = ">>101\n\nSecond reply";
            editor.Text = firstDraft;

            ReaderArchiveTestFixture.Load(page, first, resetPage: false);
            Assert.True(Panel(page).IsVisible);
            Assert.Equal(firstDraft, editor.Text);

            ReaderArchiveTestFixture.Load(page, second);
            Assert.False(Panel(page).IsVisible);
            Assert.True(string.IsNullOrEmpty(editor.Text));
            foreach (string tag in new[] { Quote, Open })
            {
                var command = MenuItem(oldMenu, tag).Command!;
                Assert.False(command.CanExecute(null));
                command.Execute(null);
            }
            Assert.False(Panel(page).IsVisible);
            Assert.True(string.IsNullOrEmpty(editor.Text));

            Invoke(PostMenu(page, "101"), Open);
            editor.Text = secondDraft;
            ReaderArchiveTestFixture.Load(page, first);
            Invoke(PostMenu(page, "101"), Open);
            Assert.Equal(firstDraft, editor.Text);
            ReaderArchiveTestFixture.Load(page, second);
            Invoke(PostMenu(page, "101"), Open);
            Assert.Equal(secondDraft, editor.Text);
        });
    }

    [Fact]
    public async Task PlaceholderAndStalePostMenusCannotCopyOrQuoteUntilThePostIsShown()
    {
        using ReaderArchiveTestFixture fixture = new();
        ArchivedThreadView view = await CaptureAsync(fixture, "a");
        fixture.Run(page =>
        {
            AvaloniaSynchronizationContext.InstallIfNeeded();
            ReaderArchiveTestFixture.Load(page, view);
            ListBox posts = Control<ListBox>(page, "ArchivePosts");
            List<string> copied = new();
            page.CopyTextForTests = text => { copied.Add(text); return Task.CompletedTask; };
            ContextMenu stale = PostMenu(page, "102", "previous selection");

            PostFilterRule rule = new(Guid.NewGuid(), true, PostFilterField.Text, PostFilterMatch.Contains,
                "Second body", PostFilterAction.Stub, false, null, null);
            page.PostFilter.Update(new(1, HiddenPostsAction.Stub, [rule], [], PostFilterStoreState.Ready));
            page.RequestProjectionRebuild();
            AssertBlocked(stale); // New filter, old visible row.
            Assert.Empty(copied);
            Assert.True(string.IsNullOrEmpty(Editor(page).Text));

            BooruComponentDispatcher.Wait(page.WaitForReaderViewAsync());
            ArchivePostRow stub = Assert.Single(posts.Items.OfType<ArchivePostRow>(), post => post.Id == "102");
            Assert.True(stub.IsStub);
            Assert.Empty(stub.Subject);
            Assert.Empty(stub.Body);
            ContextMenu concealed = page.BuildPostMenu(stub, posts, "stale selection");
            Assert.DoesNotContain(concealed.Items.OfType<MenuItem>(), item =>
                item.Tag is "post.copy-text" or "post.copy-selection" or Quote);
            Invoke(concealed, "post.copy-number");
            Assert.Equal(new[] { ">>102" }, copied);
            Invoke(concealed, Open);
            Assert.True(string.IsNullOrEmpty(Editor(page).Text));

            page.SetPostRevealed("102", true);
            ContextMenu revealed = PostMenu(page, "102", "chosen excerpt");
            Invoke(revealed, "post.copy-text");
            Invoke(revealed, "post.copy-selection");
            Invoke(revealed, Quote);
            Assert.Equal(new[] { ">>102", "Subject" + Environment.NewLine + "Second body", "chosen excerpt" }, copied);
            Assert.Equal(">>102\n> chosen excerpt\n\n", Editor(page).Text);

            page.SetPostRevealed("102", false);
            AssertBlocked(revealed);
            Assert.Equal(3, copied.Count);
            Assert.Equal(">>102\n> chosen excerpt\n\n", Editor(page).Text);
        });

        static void AssertBlocked(ContextMenu menu)
        {
            foreach (string tag in new[] { "post.copy-text", "post.copy-selection", Quote })
            {
                var command = MenuItem(menu, tag).Command!;
                Assert.False(command.CanExecute(null));
                command.Execute(null);
            }
        }
    }

    [Fact]
    public async Task EscapeFromTheDraftHidesItWhileNativeEditorKeysAndDraftTextArePreserved()
    {
        using ReaderArchiveTestFixture fixture = new();
        ArchivedThreadView view = await CaptureAsync(fixture, "a");
        fixture.Run(page =>
        {
            ReaderArchiveTestFixture.Load(page, view);
            Invoke(PostMenu(page, "101"), Quote);
            TextBox editor = Editor(page);
            string draft = editor.Text!;
            Assert.True(ArchivePage.KeyBelongsToNativeEditor(new KeyEventArgs { Source = editor, Key = Key.Enter }));
            Assert.False(page.TryDismissOverlay(Control<ListBox>(page, "ArchivePosts")));
            Assert.True(Panel(page).IsVisible);
            Assert.True(page.TryDismissOverlay(editor));
            Assert.False(Panel(page).IsVisible);

            Invoke(PostMenu(page, "101"), Open);
            Assert.Equal(draft, editor.Text);
        });
    }

    [Fact]
    public void DraftHasASeparatePostsRowWithABoundedMultilineEditorAndWrappingActions()
    {
        XNamespace avalonia = "https://github.com/avaloniaui";
        XNamespace xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
        XElement source = XDocument.Load(ArchivePageXaml()).Root!;
        XElement Named(string name) => Assert.Single(source.Descendants(), element => (string?)element.Attribute(xaml + "Name") == name);

        XElement pane = Named("ArchiveReaderPane");
        XElement posts = Named("ArchivePosts");
        XElement tab = Named("ArchivePostsTab");
        XElement panel = Named("ReaderReplyDraftPanel");
        XElement editor = Named("ReaderReplyDraftText");
        Assert.Contains(pane, panel.Ancestors());
        Assert.Contains(tab, panel.Ancestors());
        Assert.DoesNotContain(posts, panel.Ancestors());
        Assert.Equal("Auto,*,Auto", (string?)panel.Parent!.Attribute("RowDefinitions"));
        Assert.Equal("2", (string?)panel.Attribute("Grid.Row"));
        Assert.Equal("True", (string?)editor.Attribute("AcceptsReturn"));
        Assert.Equal("Wrap", (string?)editor.Attribute("TextWrapping"));
        Assert.NotNull(editor.Attribute("MaxHeight"));
        Assert.Equal(avalonia + "WrapPanel", Named("ReaderReplyDraftCopy").Parent!.Name);
    }

    private static ContextMenu PostMenu(ArchivePage page, string postId, string? selection = null)
    {
        ListBox posts = Control<ListBox>(page, "ArchivePosts");
        ArchivePostRow row = Assert.Single(posts.Items.OfType<ArchivePostRow>(), post => post.Id == postId);
        return page.BuildPostMenu(row, posts, selection);
    }

    private static MenuItem MenuItem(ContextMenu menu, string tag) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => item.Tag is string id && id == tag);

    private static void Invoke(ContextMenu menu, string tag)
    {
        MenuItem item = MenuItem(menu, tag);
        Assert.True(item.Command!.CanExecute(null));
        item.Command.Execute(null);
    }

    private static TextBox Editor(ArchivePage page) => Control<TextBox>(page, "ReaderReplyDraftText");
    private static Border Panel(ArchivePage page) => Control<Border>(page, "ReaderReplyDraftPanel");
    private static Button CopyButton(ArchivePage page) => Control<Button>(page, "ReaderReplyDraftCopy");
    private static T Control<T>(ArchivePage page, string name) where T : Control => page.FindControl<T>(name)!;

    private static Task<ArchivedThreadView> CaptureAsync(ReaderArchiveTestFixture fixture, string thread) =>
        fixture.CaptureAsync(new ResourceId("synthetic", "board", thread), "Reply draft",
        [
            new("101", 0, PostFieldPresence.All, Html: "First body"),
            new("102", 1, PostFieldPresence.All, Subject: "Subject", Html: "Second body"),
        ]);

    private static string ArchivePageXaml([CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../../Desktop/Views/Archive/ArchivePage.axaml"));
}
