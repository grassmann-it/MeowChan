using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Gallery;
using Texts = MeowChan.Desktop.Localization.Texts;

namespace MeowChan.Desktop;

internal sealed partial class GalleryVideoPlayer
{
    private readonly MenuItem _playerMenuVideoMarks = new() { IsVisible = false };
    private GalleryFileMetadataStore? _videoMarkStore;
    private GalleryEntry? _videoMarkEntry;
    private bool _videoMarksDialogOpen;

    internal void ConfigureVideoMarks(GalleryFileMetadataStore? store)
    {
        if (store == null) return;
        _videoMarkStore = store;
        _playerMenuVideoMarks.Icon = CommandBindings.IconFromKey("list", deferMask: true);
        _playerMenuVideoMarks.Click += async (_, _) => await ShowVideoMarksAsync();
        _playerMenu.Items.Add(_playerMenuVideoMarks);
    }

    private async Task ShowVideoMarksAsync()
    {
        if (_videoMarksDialogOpen || !CanSeekNow || _ownerWindow is not { } owner
            || _videoMarkStore is not { } store || _videoMarkEntry is not { } entry
            || _playback is not { } playback || !IsCurrent(playback.Generation)) return;

        long generation = playback.Generation;
        bool Current() => IsCurrent(generation) && ReferenceEquals(_playback, playback);
        long? addPosition = PlaybackMode == VideoPlaybackMode.Paused && !_isPlaying && !IsSeekInteracting
            ? Math.Clamp(PositionMs, 0, _length)
            : null;

        _videoMarksDialogOpen = true;
        long? jump;
        try
        {
            jump = await ShowVideoMarksDialogAsync(owner, store, entry, addPosition, playback.Token);
        }
        finally { _videoMarksDialogOpen = false; }

        if (jump is not { } position || !Current() || !CanSeekNow
            || _timeline.RequestPosition(generation, position, _length, seekable: true) is not { } request) return;

        // B is the loop's return point, so jumping there exits it just like jumping past it.
        _loopJumpTimer.Stop();
        if (_abLoop.IsActive && (position < _abLoop.Start || position >= _abLoop.End)) ClearAbLoop();
        QueueUserSeek(request);
    }

    private static async Task<long?> ShowVideoMarksDialogAsync(Window owner, GalleryFileMetadataStore store,
        GalleryEntry entry, long? addPosition, CancellationToken playbackToken)
    {
        if (playbackToken.IsCancellationRequested) return null;
        Window dialog = DialogWindow.Create(Texts.T("gallery.video.timeMarks.title"), DialogSize.S, modal: true, maximize: true);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(playbackToken);
        CancellationToken token = lifetime.Token;

        ListBox list = new() { MinHeight = 100 };
        AutomationProperties.SetName(list, Texts.T("gallery.video.timeMarks.list"));
        WorkspaceEmptyState empty = WorkspaceEmptyState.Create("GalleryVideoMarksEmpty", Texts.T("gallery.video.timeMarks.empty"));
        empty.IsVisible = false;
        TextBox name = new()
        {
            PlaceholderText = Texts.T("gallery.video.timeMarks.name"),
            MaxLength = GalleryFileMetadataStore.MaximumMarkNameLength
        };
        AutomationProperties.SetName(name, Texts.T("gallery.video.timeMarks.name"));
        Button add = new()
        {
            Content = addPosition is { } capturedPosition
                ? Texts.T("gallery.video.timeMarks.addAt", FormatVideoMarkTime(capturedPosition))
                : null
        };
        Button jump = new() { Content = Texts.T("gallery.video.timeMarks.jump"), Classes = { "primary" } };
        Button remove = new() { Content = Texts.T("gallery.video.timeMarks.remove") };
        Button undo = new() { Content = Texts.T("watch.undo"), IsVisible = false };
        Button close = new() { Content = Texts.T("action.close") };
        TextBlock error = new();
        TextBlock pause = new()
        {
            Text = Texts.T("gallery.video.timeMarks.pause"),
            TextWrapping = TextWrapping.Wrap,
            Classes = { "workspace-help" },
            IsVisible = addPosition == null
        };
        // Name and Add side by side: the name takes the width, Add stays at its natural size.
        Grid addForm = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8, IsVisible = addPosition.HasValue };
        Grid.SetColumn(add, 1);
        addForm.Children.Add(name);
        addForm.Children.Add(add);
        Grid body = new() { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = 8 };
        body.Children.Add(list);
        body.Children.Add(empty);
        StackPanel editor = new() { Spacing = 8, Children = { addForm, pause } };
        Grid.SetRow(editor, 1);
        body.Children.Add(editor);
        // Remove and Undo manage the list: they stand at the left edge (rule 2.1), Close and Jump keep the platform order.
        DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(body),
            DialogFooter.Build(jump, new Control[] { close }, leading: new Control[] { remove, undo }),
            DialogFrame.ErrorStrip(error), fillBody: true), modal: true);
        DialogEscape.Attach(dialog, close: () => dialog.Close(null));

        IReadOnlyList<GalleryVideoMark> marks = Array.Empty<GalleryVideoMark>();
        (Guid Id, UndoVideoMarkRemoval Restore)? removedMark = null;
        bool busy = true;
        GalleryVideoMark? Selected()
        {
            int index = list.SelectedIndex;
            return index >= 0 && index < marks.Count ? marks[index] : null;
        }

        void RefreshActions()
        {
            add.IsEnabled = !busy && addPosition.HasValue && !string.IsNullOrWhiteSpace(name.Text);
            remove.IsEnabled = jump.IsEnabled = !busy && Selected() != null;
            undo.IsVisible = removedMark.HasValue;
            undo.IsEnabled = !busy && removedMark.HasValue;
        }

        async Task ApplyAsync(Func<Task<IReadOnlyList<GalleryVideoMark>>> operation, string errorKey, bool selectAdded = false, Guid? selectId = null)
        {
            Guid? selectedId = selectId ?? Selected()?.Id;
            int previousIndex = Math.Max(0, list.SelectedIndex);
            HashSet<Guid>? previousIds = selectAdded ? marks.Select(mark => mark.Id).ToHashSet() : null;
            busy = true;
            RefreshActions();
            error.Text = string.Empty;
            try
            {
                marks = await operation();
                if (token.IsCancellationRequested) return;
                list.ItemsSource = marks.Select(mark => $"{FormatVideoMarkTime(mark.PositionMs)}  {mark.Name}").ToArray();
                empty.IsVisible = marks.Count == 0;
                for (int index = 0; index < marks.Count; index++)
                {
                    if (previousIds is not null ? previousIds.Contains(marks[index].Id) : marks[index].Id != selectedId) continue;
                    list.SelectedIndex = index;
                    return;
                }
                list.SelectedIndex = Math.Min(previousIndex, marks.Count - 1);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                if (!token.IsCancellationRequested)
                {
                    Serilog.Log.Warning("Video time marks operation failed ({ExceptionType})", exception.GetType().Name);
                    error.Text = Texts.T(errorKey);
                }
            }
            finally
            {
                busy = false;
                if (!token.IsCancellationRequested) RefreshActions();
            }
        }

        async Task AddAsync()
        {
            if (!add.IsEnabled || addPosition is not { } position || token.IsCancellationRequested
                || name.Text?.Trim() is not { Length: > 0 } label) return;
            await ApplyAsync(() => store.AddVideoMarkAsync(entry, position, label, token),
                "gallery.video.timeMarks.writeError", selectAdded: true);
            if (!token.IsCancellationRequested && string.IsNullOrEmpty(error.Text)) name.Text = string.Empty;
        }

        add.Click += async (_, _) => await AddAsync();
        name.TextChanged += (_, _) => RefreshActions();
        name.KeyDown += async (_, e) =>
        {
            if (e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
            e.Handled = true;
            await AddAsync();
        };
        list.SelectionChanged += (_, _) => RefreshActions();
        jump.Click += (_, _) =>
        {
            if (!busy && !token.IsCancellationRequested && Selected() is { } mark) dialog.Close(mark.PositionMs);
        };
        void FocusAfterEdit(Button action, bool wasFocused)
        {
            if (!wasFocused || token.IsCancellationRequested
                || dialog.FocusManager?.GetFocusedElement() is { } focused && !ReferenceEquals(focused, action)) return;
            if (marks.Count > 0) list.Focus();
            else if (undo.IsEnabled) undo.Focus();
            else close.Focus();
        }

        remove.Click += async (_, _) =>
        {
            if (busy || token.IsCancellationRequested || Selected() is not { } mark) return;
            bool wasFocused = remove.IsKeyboardFocusWithin;
            await ApplyAsync(async () =>
            {
                var result = await store.RemoveVideoMarkAsync(entry, mark.Id, token);
                if (result.Undo is { } restore) removedMark = (mark.Id, restore);
                return result.Marks;
            }, "gallery.video.timeMarks.writeError");
            FocusAfterEdit(remove, wasFocused);
        };
        undo.Click += async (_, _) =>
        {
            if (busy || token.IsCancellationRequested || removedMark is not { } mark) return;
            bool wasFocused = undo.IsKeyboardFocusWithin;
            await ApplyAsync(async () =>
            {
                IReadOnlyList<GalleryVideoMark> restored = await mark.Restore(token);
                removedMark = null;
                return restored;
            }, "gallery.video.timeMarks.writeError", selectId: mark.Id);
            FocusAfterEdit(undo, wasFocused);
        };
        close.Click += (_, _) => dialog.Close(null);
        dialog.Closed += (_, _) => lifetime.Cancel();
        dialog.Opened += async (_, _) =>
        {
            list.Focus();
            await ApplyAsync(() => store.ReadVideoMarksAsync(entry, token), "gallery.video.timeMarks.readError");
            if (!token.IsCancellationRequested && marks.Count == 0 && addPosition.HasValue && list.IsKeyboardFocusWithin)
                name.Focus();
        };

        // Native playback can be retired independently of the dialog, including on profile close.
        using CancellationTokenRegistration closeOnStop = playbackToken.Register(() =>
            Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(null); }));
        RefreshActions();
        return await DialogWindow.ShowActiveDialogAsync<long?>(dialog, owner);
    }

    private static string FormatVideoMarkTime(long positionMs)
    {
        long hours = positionMs / 3_600_000;
        long minutes = positionMs / 60_000 % 60;
        long seconds = positionMs / 1000 % 60;
        long milliseconds = positionMs % 1000;
        string time = hours > 0 ? $"{hours}:{minutes:00}:{seconds:00}" : $"{minutes}:{seconds:00}";
        return milliseconds == 0 ? time : time + Texts.T("gallery.video.timeMarks.fraction", $"{milliseconds:000}");
    }
}
