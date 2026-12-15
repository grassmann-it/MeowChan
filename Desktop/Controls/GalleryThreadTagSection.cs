using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Tags;

namespace MeowChan.Desktop.Controls;

/// <summary>
/// The "Thread tags" section of the gallery tag panel (Ctrl+T): the tags of the thread the shown medium belongs to, each a removable
/// chip, and a field that adds one (own tags suggested, Enter or comma adds, a new name creates the tag). It is the content of
/// <see cref="QuickTagSurface.ExtraContent"/>; the panel switches its <see cref="Model"/> when the gallery moves to another thread.
/// A thread tag is assigned to the thread itself.
/// </summary>
internal sealed class GalleryThreadTagSection : StackPanel, IDisposable
{
    private readonly string _name;
    private readonly TextBlock _hint = new() { Classes = { "workspace-help" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly WrapPanel _chips = new() { ItemSpacing = WorkspaceMetrics.Space8, LineSpacing = WorkspaceMetrics.Space8 };
    private readonly IdentitySuggestionBox _input = new() { ProtectComposition = true };
    private readonly TextBlock _error = new() { Classes = { "workspace-error" }, TextWrapping = Avalonia.Media.TextWrapping.Wrap, IsVisible = false };
    private readonly List<(Button Chip, TagId Tag)> _built = new();
    private GalleryThreadTagModel? _model;
    private ResourceId? _thread;
    private CancellationToken _panelWriteToken;
    private CancellationTokenSource? _binding;
    private bool _disposed;

    internal GalleryThreadTagSection(string name = "GalleryThreadTags")
    {
        _name = name;
        Name = name;
        Spacing = WorkspaceMetrics.Space8;
        _chips.Name = name + "Chips"; _input.Name = name + "Input"; _error.Name = name + "Error"; _hint.Name = name + "Hint";
        Children.Add(_chips);
        Children.Add(_hint);
        Children.Add(_input);
        Children.Add(_error);
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
        TagSuggestionInput.Attach(_input, () => _model is { Busy: false } model ? model.Snapshot : null,
            () => _model?.AssignedIds() ?? new HashSet<TagId>(), () => _ = AddTypedAsync());
        _input.AddHandler(InputElement.KeyDownEvent, OnInputKey, RoutingStrategies.Tunnel);
        _chips.AddHandler(InputElement.KeyDownEvent, OnChipKey, RoutingStrategies.Tunnel);
        Texts.Changed += OnLanguageChanged;
        Localize();
        Refresh();
    }

    internal IdentitySuggestionBox Input => _input;
    internal bool HasFocusedChip => _chips.IsKeyboardFocusWithin;
    internal IReadOnlyList<Button> ChipButtons => _built.Select(item => item.Chip).ToArray();
    internal TextBlock Error => _error;
    internal event Action? Refreshed;

    internal GalleryThreadTagModel? Model => _model;

    internal void BindThread(ResourceId thread, CancellationToken panelWriteToken,
        Func<CancellationToken, GalleryThreadTagModel>? open)
    {
        // Moving between attachments of one thread leaves its editor and draft intact.
        bool changedThread = _thread != thread;
        if (!changedThread && _panelWriteToken == panelWriteToken && (_model != null) == (open != null)) return;
        ReleaseBinding();
        _thread = thread;
        _panelWriteToken = panelWriteToken;
        _input.InvalidateIdentityContext();
        if (changedThread) _input.Text = string.Empty;
        if (open != null)
        {
            _binding = CancellationTokenSource.CreateLinkedTokenSource(panelWriteToken);
            _model = open(_binding.Token);
            _model.Updated += OnModelUpdated;
        }
        Refresh();
    }

    private void ReleaseBinding()
    {
        if (_model != null) _model.Updated -= OnModelUpdated;
        _model = null;
        _binding?.Cancel();
        _binding?.Dispose();
        _binding = null;
    }

    internal void FocusInput() => _input.Focus();

    private void OnModelUpdated()
    {
        if (_disposed) return;
        Dispatcher.UIThread.Post(() => { if (!_disposed) Refresh(); });
    }

    internal void Refresh()
    {
        if (_disposed) return;
        foreach ((Button chip, _) in _built) chip.Click -= OnChipClick;
        _built.Clear();
        _chips.Children.Clear();
        IReadOnlyList<PrivateTagDefinition> tags = _model?.Assigned ?? Array.Empty<PrivateTagDefinition>();
        foreach (PrivateTagDefinition tag in tags)
        {
            Button chip = new() { Name = _name + "Chip" + (_built.Count + 1), Content = WorkspaceChips.RemovableContent(tag.Name.Display) };
            WorkspaceChips.MarkTagPill(WorkspaceChips.MarkOwn(chip), WorkspaceChips.TagPillAssigned);
            string remove = Texts.T("tags.quick.thread.remove", tag.Name.Display);
            AutomationProperties.SetName(chip, remove);
            ToolTip.SetTip(chip, remove);
            QuickTagSurface.KeepFocusOnPointer(chip);
            chip.Click += OnChipClick;
            _built.Add((chip, tag.Id));
            _chips.Children.Add(chip);
        }
        _chips.IsVisible = tags.Count > 0;
        _hint.Text = Texts.T("tags.quick.dock.threadEmpty");
        _hint.IsVisible = tags.Count == 0;
        _input.IsEnabled = _model?.Snapshot != null;
        _error.Text = _model?.MessageKey is { } key ? Texts.T(key) : _model != null && _model.Snapshot == null ? Texts.T("tags.unavailable") : string.Empty;
        _error.IsVisible = _error.Text.Length > 0;
        Refreshed?.Invoke();
    }

    private void Localize()
    {
        TagSuggestionInput.Localize(_input);
        string name = Texts.T("tags.quick.thread.field");
        AutomationProperties.SetName(_input, name);
        _input.PlaceholderText = name;
        AutomationProperties.SetName(_chips, Texts.T("tags.quick.thread.chips"));
    }

    // On the UI thread at once (a post leaves the open section, and its accessible names, in the old language for a few frames).
    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) { Relocalize(); return; }
        Dispatcher.UIThread.Post(Relocalize);
    }

    private void Relocalize()
    {
        if (_disposed) return;
        Localize();
        Refresh();
    }

    private async void OnChipClick(object? sender, RoutedEventArgs e)
    {
        if (_model is not { } model || _built.FirstOrDefault(item => ReferenceEquals(item.Chip, sender)) is not { Chip: not null } found) return;
        await Guard(() => model.RemoveAsync(found.Tag), "tags.quick.thread.remove");
    }

    private async Task AddTypedAsync()
    {
        string name = _input.Text ?? string.Empty;
        if (_model is not { Busy: false } model || string.IsNullOrWhiteSpace(name)) return;
        await Guard(() => model.AddAsync(name), "tags.quick.thread.add");
        if (ReferenceEquals(model, _model) && model.MessageKey == null && _input.Text == name) _input.Text = string.Empty;
    }

    // Enter adds the draft, unless the field takes it (TagSuggestionInput.FieldTakesEnter).
    private void OnChipKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || ShortcutService.IsCapturing || !HasFocusedChip) return;
        if (TagKeyScope.ChipOwnsCharacter(e, ShortcutService.Current.Platform) && e.Key != Key.Space)
        { e.Handled = true; return; }
        if (e.KeyModifiers != KeyModifiers.None) return;
        int from = _built.FindIndex(item => item.Chip.IsKeyboardFocusWithin);
        if (from < 0) return;
        int to = e.Key switch
        {
            Key.Left => Math.Max(0, from - 1),
            Key.Right => Math.Min(_built.Count - 1, from + 1),
            Key.Home => 0,
            Key.End => _built.Count - 1,
            _ => -1
        };
        if (to < 0) return;
        _built[to].Chip.Focus(NavigationMethod.Directional);
        e.Handled = true;
    }

    private async void OnInputKey(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.KeyModifiers != KeyModifiers.None) return;
        // Added after the field's own handler, so it runs before it: a highlighted suggestion is the field's to accept.
        if (e.Key == Key.Enter && !TagSuggestionInput.FieldTakesEnter(_input, e))
        {
            e.Handled = true;
            _input.Dismiss();
            await AddTypedAsync();
        }
    }

    private static async Task Guard(Func<Task> action, string context)
    {
        try { await action(); }
        catch (Exception error) when (UnhandledErrors.TryRecover(error, context)) { /* Logged and shown. */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Texts.Changed -= OnLanguageChanged;
        ReleaseBinding();
        _input.Dispose();
        foreach ((Button chip, _) in _built) chip.Click -= OnChipClick;
        _input.RemoveHandler(InputElement.KeyDownEvent, OnInputKey);
    }
}
