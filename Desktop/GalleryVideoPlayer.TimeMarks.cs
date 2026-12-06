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

        VideoMarksEditor state = new(
            addPosition,
            token,
            ct => store.ReadVideoMarksAsync(entry, ct),
            (position, label, ct) => store.AddVideoMarkAsync(entry, position, label, ct),
            (id, ct) => store.RemoveVideoMarkAsync(entry, id, ct));

        Grid addForm = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
            IsVisible = addPosition.HasValue, Children = { state.Name, state.Add }
        };
        Grid.SetColumn(state.Add, 1);
        Grid body = new() { RowDefinitions = new RowDefinitions("*,Auto"), RowSpacing = WorkspaceMetrics.Space8 };
        body.Children.Add(state.List);
        body.Children.Add(state.Empty);
        StackPanel editor = new() { Spacing = WorkspaceMetrics.Space8, Children = { addForm, state.Pause } };
        Grid.SetRow(editor, 1);
        body.Children.Add(editor);
        DialogWindow.Frame(dialog, DialogFrame.Build(null, DialogFrame.Body(body),
            DialogFooter.Build(state.Jump, new Control[] { state.Close }, leading: new Control[] { state.Remove, state.Undo }),
            DialogFrame.ErrorStrip(state.Error), fillBody: true), modal: true);
        DialogEscape.Attach(dialog, close: () => dialog.Close(null));

        state.Jump.Click += (_, _) =>
        {
            if (!state.IsBusy && !token.IsCancellationRequested && state.Selected() is { } mark) dialog.Close(mark.PositionMs);
        };
        void FocusAfterEdit(Button action, bool wasFocused)
        {
            if (!wasFocused || token.IsCancellationRequested
                || dialog.FocusManager?.GetFocusedElement() is { } focused && !ReferenceEquals(focused, action)) return;
            if (state.Marks.Count > 0) state.List.Focus();
            else if (state.Undo.IsEnabled) state.Undo.Focus();
            else state.Close.Focus();
        }

        state.Remove.Click += async (_, _) =>
        {
            if (state.IsBusy || token.IsCancellationRequested || state.Selected() is null) return;
            bool wasFocused = state.Remove.IsKeyboardFocusWithin;
            await state.RemoveSelectedAsync();
            FocusAfterEdit(state.Remove, wasFocused);
        };
        state.Undo.Click += async (_, _) =>
        {
            if (state.IsBusy || token.IsCancellationRequested || !state.HasUndo) return;
            bool wasFocused = state.Undo.IsKeyboardFocusWithin;
            await state.UndoRemoveAsync();
            FocusAfterEdit(state.Undo, wasFocused);
        };
        state.Close.Click += (_, _) => dialog.Close(null);
        dialog.Closed += (_, _) => lifetime.Cancel();
        dialog.Opened += async (_, _) =>
        {
            state.List.Focus();
            await state.LoadAsync();
            if (!token.IsCancellationRequested && state.Marks.Count == 0 && addPosition.HasValue && state.List.IsKeyboardFocusWithin)
                state.Name.Focus();
        };

        // Native playback can be retired independently of the dialog, including on profile close.
        using CancellationTokenRegistration closeOnStop = playbackToken.Register(() =>
            Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(null); }));
        return await DialogWindow.ShowActiveDialogAsync<long?>(dialog, owner);
    }

    internal sealed class VideoMarksEditor
    {
        private readonly long? _addPosition;
        private readonly CancellationToken _token;
        private readonly Func<CancellationToken, Task<IReadOnlyList<GalleryVideoMark>>> _readMarks;
        private readonly Func<long, string, CancellationToken, Task<IReadOnlyList<GalleryVideoMark>>> _addMark;
        private readonly Func<Guid, CancellationToken, Task<(IReadOnlyList<GalleryVideoMark> Marks, UndoVideoMarkRemoval? Undo)>> _removeMark;
        private IReadOnlyList<GalleryVideoMark> _marks = Array.Empty<GalleryVideoMark>();
        private (Guid Id, UndoVideoMarkRemoval Restore)? _removedMark;
        private bool _busy = true;

        internal VideoMarksEditor(
            long? addPosition,
            CancellationToken token,
            Func<CancellationToken, Task<IReadOnlyList<GalleryVideoMark>>> readMarks,
            Func<long, string, CancellationToken, Task<IReadOnlyList<GalleryVideoMark>>> addMark,
            Func<Guid, CancellationToken, Task<(IReadOnlyList<GalleryVideoMark> Marks, UndoVideoMarkRemoval? Undo)>> removeMark)
        {
            _addPosition = addPosition;
            _token = token;
            _readMarks = readMarks;
            _addMark = addMark;
            _removeMark = removeMark;

            List = new ListBox { MinHeight = 100 };
            AutomationProperties.SetName(List, Texts.T("gallery.video.timeMarks.list"));
            Empty = WorkspaceEmptyState.Create("GalleryVideoMarksEmpty", Texts.T("gallery.video.timeMarks.empty"));
            Empty.IsVisible = false;
            Name = new TextBox
            {
                PlaceholderText = Texts.T("gallery.video.timeMarks.name"),
                MaxLength = GalleryFileMetadataStore.MaximumMarkNameLength
            };
            AutomationProperties.SetName(Name, Texts.T("gallery.video.timeMarks.name"));
            Add = new Button
            {
                Content = addPosition is { } capturedPosition
                    ? Texts.T("gallery.video.timeMarks.addAt", FormatVideoMarkTime(capturedPosition))
                    : null
            };
            Jump = new Button { Content = Texts.T("gallery.video.timeMarks.jump"), Classes = { "primary" } };
            Remove = new Button { Content = Texts.T("gallery.video.timeMarks.remove") };
            Undo = new Button { Content = Texts.T("watch.undo"), IsVisible = false };
            Close = new Button { Content = Texts.T("action.close") };
            Error = new TextBlock();
            Pause = new TextBlock
            {
                Text = Texts.T("gallery.video.timeMarks.pause"),
                TextWrapping = TextWrapping.Wrap,
                IsVisible = addPosition == null
            };

            Add.Click += async (_, _) => await AddAsync();
            // TextProperty, not TextChanged: Avalonia defers TextChanged, so immediate button-state checks and Enter would see stale IsEnabled.
            Name.PropertyChanged += (_, e) =>
            {
                if (e.Property == TextBox.TextProperty) RefreshActions();
            };
            Name.KeyDown += async (_, e) =>
            {
                if (e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
                e.Handled = true;
                await AddAsync();
            };
            List.SelectionChanged += (_, _) => RefreshActions();

            RefreshActions();
        }

        internal ListBox List { get; }
        internal WorkspaceEmptyState Empty { get; }
        internal TextBox Name { get; }
        internal Button Add { get; }
        internal Button Jump { get; }
        internal Button Remove { get; }
        internal Button Undo { get; }
        internal Button Close { get; }
        internal TextBlock Error { get; }
        internal TextBlock Pause { get; }
        internal bool IsBusy => _busy;
        internal IReadOnlyList<GalleryVideoMark> Marks => _marks;
        internal bool HasUndo => _removedMark.HasValue;

        internal GalleryVideoMark? Selected()
        {
            int index = List.SelectedIndex;
            return index >= 0 && index < _marks.Count ? _marks[index] : null;
        }

        internal void RefreshActions()
        {
            Add.IsEnabled = !_busy && _addPosition.HasValue && !string.IsNullOrWhiteSpace(Name.Text);
            Remove.IsEnabled = Jump.IsEnabled = !_busy && Selected() != null;
            Undo.IsVisible = _removedMark.HasValue;
            Undo.IsEnabled = !_busy && _removedMark.HasValue;
        }

        internal Task LoadAsync() => ApplyAsync(() => _readMarks(_token), "gallery.video.timeMarks.readError");

        internal async Task AddAsync()
        {
            if (!Add.IsEnabled || _addPosition is not { } position || _token.IsCancellationRequested) return;
            string submittedDraft = Name.Text ?? string.Empty;
            string label = submittedDraft.Trim();
            if (label.Length == 0) return;
            await ApplyAsync(() => _addMark(position, label, _token),
                "gallery.video.timeMarks.writeError", selectAdded: true);
            if (!_token.IsCancellationRequested && string.IsNullOrEmpty(Error.Text)
                && string.Equals(Name.Text ?? string.Empty, submittedDraft, StringComparison.Ordinal))
            {
                Name.Text = string.Empty;
                RefreshActions();
            }
        }

        internal async Task RemoveSelectedAsync()
        {
            if (_busy || _token.IsCancellationRequested || Selected() is not { } mark) return;
            await ApplyAsync(async () =>
            {
                var result = await _removeMark(mark.Id, _token);
                if (result.Undo is { } restore) _removedMark = (mark.Id, restore);
                return result.Marks;
            }, "gallery.video.timeMarks.writeError");
        }

        internal async Task UndoRemoveAsync()
        {
            if (_busy || _token.IsCancellationRequested || _removedMark is not { } mark) return;
            await ApplyAsync(async () =>
            {
                IReadOnlyList<GalleryVideoMark> restored = await mark.Restore(_token);
                _removedMark = null;
                return restored;
            }, "gallery.video.timeMarks.writeError", selectId: mark.Id);
        }

        internal async Task ApplyAsync(Func<Task<IReadOnlyList<GalleryVideoMark>>> operation, string errorKey, bool selectAdded = false, Guid? selectId = null)
        {
            Guid? selectedId = selectId ?? Selected()?.Id;
            int previousIndex = Math.Max(0, List.SelectedIndex);
            HashSet<Guid>? previousIds = selectAdded ? _marks.Select(mark => mark.Id).ToHashSet() : null;
            _busy = true;
            RefreshActions();
            Error.Text = string.Empty;
            try
            {
                _marks = await operation();
                if (_token.IsCancellationRequested) return;
                List.ItemsSource = _marks.Select(mark => $"{FormatVideoMarkTime(mark.PositionMs)}  {mark.Name}").ToArray();
                Empty.IsVisible = _marks.Count == 0;
                for (int index = 0; index < _marks.Count; index++)
                {
                    if (previousIds is not null ? previousIds.Contains(_marks[index].Id) : _marks[index].Id != selectedId) continue;
                    List.SelectedIndex = index;
                    return;
                }
                List.SelectedIndex = Math.Min(previousIndex, _marks.Count - 1);
            }
            catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                if (!_token.IsCancellationRequested)
                {
                    Serilog.Log.Warning("Video time marks operation failed ({ExceptionType})", exception.GetType().Name);
                    Error.Text = Texts.T(errorKey);
                }
            }
            finally
            {
                _busy = false;
                if (!_token.IsCancellationRequested) RefreshActions();
            }
        }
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
