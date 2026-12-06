using Avalonia.Input;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class GalleryVideoTimeMarksTests
{
    [Fact]
    public void TypingNextMarkNameWhileSaveIsInFlightPreservesNewDraftAndReenablesAdd() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        List<(long PositionMs, string Label)> saved = [];
        TaskCompletionSource<IReadOnlyList<GalleryVideoMark>> firstWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<IReadOnlyList<GalleryVideoMark>> secondWrite = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GalleryVideoPlayer.VideoMarksEditor editor = CreateEditor((position, label, _) =>
        {
            saved.Add((position, label));
            return saved.Count == 1 ? firstWrite.Task : secondWrite.Task;
        });

        await editor.LoadAsync();
        Assert.False(editor.Add.IsEnabled);

        editor.Name.Text = "Intro";
        Assert.True(editor.Add.IsEnabled);

        Task firstSave = editor.AddAsync();
        Assert.False(firstSave.IsCompleted);
        Assert.True(editor.IsBusy);
        Assert.False(editor.Add.IsEnabled);
        (long PositionMs, string Label) firstSubmitted = Assert.Single(saved);
        Assert.Equal(12_345, firstSubmitted.PositionMs);
        Assert.Equal("Intro", firstSubmitted.Label);

        editor.Name.Text = "Refrain";
        Assert.False(editor.Add.IsEnabled);
        KeyEventArgs enterWhileBusy = new() { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter };
        editor.Name.RaiseEvent(enterWhileBusy);
        Assert.True(enterWhileBusy.Handled);
        Assert.Single(saved);

        GalleryVideoMark introMark = new(Guid.NewGuid(), 12_345, "Intro");
        firstWrite.SetResult([introMark]);
        await firstSave;

        Assert.Single(saved);
        Assert.Equal("Intro", Assert.Single(editor.Marks).Name);
        Assert.Equal("Refrain", editor.Name.Text);
        Assert.True(editor.Add.IsEnabled);
        Assert.False(editor.IsBusy);
        Assert.True(string.IsNullOrEmpty(editor.Error.Text));

        Task secondSave = editor.AddAsync();
        Assert.False(secondSave.IsCompleted);
        Assert.Equal(2, saved.Count);
        Assert.Equal((12_345L, "Refrain"), saved[1]);

        GalleryVideoMark refrainMark = new(Guid.NewGuid(), 12_345, "Refrain");
        secondWrite.SetResult([introMark, refrainMark]);
        await secondSave;

        Assert.Equal(string.Empty, editor.Name.Text);
        Assert.False(editor.Add.IsEnabled);
        Assert.Equal(2, editor.Marks.Count);
        Assert.True(string.IsNullOrEmpty(editor.Error.Text));
    });

    [Theory]
    [InlineData("Intro", "Intro")]
    [InlineData("  Intro  ", "Intro")]
    public void UnchangedDraftClearsInputAndDisablesAddAfterSuccessfulSave(string draft, string expectedLabel) => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        List<(long PositionMs, string Label)> saved = [];
        TaskCompletionSource<IReadOnlyList<GalleryVideoMark>> write = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GalleryVideoPlayer.VideoMarksEditor editor = CreateEditor((position, label, _) =>
        {
            saved.Add((position, label));
            return write.Task;
        });

        await editor.LoadAsync();
        editor.Name.Text = draft;
        Assert.True(editor.Add.IsEnabled);

        Task saveTask = editor.AddAsync();
        Assert.False(saveTask.IsCompleted);
        Assert.False(editor.Add.IsEnabled);

        write.SetResult([new GalleryVideoMark(Guid.NewGuid(), 12_345, expectedLabel)]);
        await saveTask;

        (long PositionMs, string Label) submitted = Assert.Single(saved);
        Assert.Equal(12_345, submitted.PositionMs);
        Assert.Equal(expectedLabel, submitted.Label);
        Assert.Equal(string.Empty, editor.Name.Text);
        Assert.False(editor.Add.IsEnabled);
        Assert.False(editor.IsBusy);
        Assert.True(string.IsNullOrEmpty(editor.Error.Text));
    });

    [Fact]
    public void EditingWhitespaceWhileSaveIsInFlightPreservesCurrentDraft() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TaskCompletionSource<IReadOnlyList<GalleryVideoMark>> write = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GalleryVideoPlayer.VideoMarksEditor editor = CreateEditor((_, _, _) => write.Task);

        await editor.LoadAsync();
        editor.Name.Text = "  Intro  ";
        Task saveTask = editor.AddAsync();

        editor.Name.Text = "Intro";
        write.SetResult([new GalleryVideoMark(Guid.NewGuid(), 12_345, "Intro")]);
        await saveTask;

        Assert.Equal("Intro", editor.Name.Text);
        Assert.True(editor.Add.IsEnabled);
        Assert.True(string.IsNullOrEmpty(editor.Error.Text));
    });

    [Fact]
    public void WriteFailureSetsErrorAndPreservesSubmittedDraft() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        TaskCompletionSource<IReadOnlyList<GalleryVideoMark>> write = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GalleryVideoPlayer.VideoMarksEditor editor = CreateEditor((_, _, _) => write.Task);

        await editor.LoadAsync();
        editor.Name.Text = "Intro";
        Assert.True(editor.Add.IsEnabled);

        Task saveTask = editor.AddAsync();
        Assert.False(saveTask.IsCompleted);
        Assert.False(editor.Add.IsEnabled);

        write.SetException(new IOException("Disk full."));
        await saveTask;

        Assert.Equal(Texts.T("gallery.video.timeMarks.writeError"), editor.Error.Text);
        Assert.False(string.IsNullOrEmpty(editor.Error.Text));
        Assert.Equal("Intro", editor.Name.Text);
        Assert.True(editor.Add.IsEnabled);
        Assert.False(editor.IsBusy);
        Assert.Empty(editor.Marks);
    });

    [Fact]
    public void CancelledDialogDoesNotClearDraftWhenSaveCompletes() => BooruComponentDispatcher.Run(async () =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        using CancellationTokenSource lifetime = new();
        TaskCompletionSource<IReadOnlyList<GalleryVideoMark>> write = new(TaskCreationOptions.RunContinuationsAsynchronously);
        GalleryVideoPlayer.VideoMarksEditor editor = CreateEditor((_, _, _) => write.Task, token: lifetime.Token);

        await editor.LoadAsync();
        editor.Name.Text = "Intro";
        Task saveTask = editor.AddAsync();

        lifetime.Cancel();
        write.SetCanceled(lifetime.Token);
        await saveTask;

        Assert.Equal("Intro", editor.Name.Text);
        Assert.True(string.IsNullOrEmpty(editor.Error.Text));
        Assert.False(editor.IsBusy);
    });

    private static GalleryVideoPlayer.VideoMarksEditor CreateEditor(
        Func<long, string, CancellationToken, Task<IReadOnlyList<GalleryVideoMark>>> addMark,
        long? addPosition = 12_345,
        CancellationToken token = default,
        Func<CancellationToken, Task<IReadOnlyList<GalleryVideoMark>>>? readMarks = null) =>
        new(
            addPosition,
            token,
            readMarks ?? (_ => Task.FromResult<IReadOnlyList<GalleryVideoMark>>(Array.Empty<GalleryVideoMark>())),
            addMark,
            (_, _) => Task.FromResult<(IReadOnlyList<GalleryVideoMark> Marks, UndoVideoMarkRemoval? Undo)>(
                (Array.Empty<GalleryVideoMark>(), null)));
}
