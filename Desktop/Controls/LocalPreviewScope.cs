using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Gallery;
using MeowChan.Persistence;
using MeowChan.Storage;

namespace MeowChan.Desktop.Controls;

internal enum LocalPreviewArea { Downloads, Archive, Media, Tagging, GalleryFilmstrip }

internal readonly record struct LocalPreviewVersion(string Sha256, long Length);

/// <summary>Identity of the bytes actually delivered to one picture slot. Unknown versions stay slot-local.</summary>
internal readonly record struct LocalPreviewIdentity(GalleryAssetKey? Asset, LocalPreviewVersion? Version)
{
    internal static LocalPreviewIdentity FromEntry(GalleryEntry? entry) => entry is null ? default
        : new(entry.Key, new(entry.Asset.Sha256, entry.Asset.Length));

    internal bool IsVirtualDirectory { get; } = Asset is { Directory: { } path } && VirtualMediaManifests.OwnsDirectory(path);

    internal bool IsShareable => Asset is { } asset && !string.IsNullOrEmpty(asset.AssetId)
        && !string.IsNullOrEmpty(asset.Directory) && Version is { Sha256.Length: 64, Length: > 0 };
}

/// <summary>One local window session. All methods and reveal callbacks run on the UI thread.</summary>
internal sealed class LocalPreviewScope : IDisposable
{
    private sealed class IdentityComparer : IEqualityComparer<LocalPreviewIdentity>
    {
        private static StringComparer DirectoryComparer(LocalPreviewIdentity identity) =>
            identity.IsVirtualDirectory ? StringComparer.Ordinal : ProfileSnapshot.PathComparer;

        public bool Equals(LocalPreviewIdentity x, LocalPreviewIdentity y) =>
            x.Asset!.Thread == y.Asset!.Thread && x.Asset.AssetId == y.Asset.AssetId
            && x.IsVirtualDirectory == y.IsVirtualDirectory
            && DirectoryComparer(x).Equals(x.Asset.Directory, y.Asset.Directory)
            && StringComparer.OrdinalIgnoreCase.Equals(x.Version!.Value.Sha256, y.Version!.Value.Sha256)
            && x.Version.Value.Length == y.Version.Value.Length;

        public int GetHashCode(LocalPreviewIdentity key) => HashCode.Combine(key.Asset!.Thread, key.Asset.AssetId,
            DirectoryComparer(key).GetHashCode(key.Asset.Directory),
            StringComparer.OrdinalIgnoreCase.GetHashCode(key.Version!.Value.Sha256), key.Version.Value.Length);
    }

    private readonly Dictionary<LocalPreviewIdentity, BooruPreviewReveal> _reveals = new(new IdentityComparer());
    private readonly Dictionary<TopLevel, int> _inputRoots = new();
    private readonly HashSet<Key> _heldKeys = new();
    private readonly Dictionary<Key, Action> _keyOwners = new();
    private readonly WeakReference<KeyEventArgs> _initialPress = new(null!);
    private bool _disposed;
    private bool _enabled, _downloads, _archive, _media, _tagging, _filmstrip;
    private bool _paused;
    private bool _trackingInput;

    internal event Action? Changed;
    internal event Action? InputReset;

    internal LocalPreviewPolicy For(LocalPreviewArea area, string? shortcutContext = null) =>
        new(this, area, shortcutContext ?? (area switch
        {
            LocalPreviewArea.Downloads => "downloads",
            LocalPreviewArea.Archive => "archive",
            LocalPreviewArea.Media => "media",
            LocalPreviewArea.Tagging => "tagging",
            _ => "gallery"
        }));

    internal void Apply(Config config)
    {
        if (_disposed) return;
        var before = (Enabled: _enabled, _downloads, _archive, _media, _tagging, _filmstrip);
        (_enabled, _downloads, _archive, _media, _tagging, _filmstrip) =
            (config.LocalMediaPreviewPrivacyEnabled, config.LocalMediaPreviewPrivacyDownloads,
             config.LocalMediaPreviewPrivacyArchive, config.LocalMediaPreviewPrivacyMedia,
             config.LocalMediaPreviewPrivacyTagging, config.LocalMediaPreviewPrivacyFilmstrip);
        if (before == (_enabled, _downloads, _archive, _media, _tagging, _filmstrip)) return;
        if (before.Enabled != _enabled) _paused = false;
        UpdateInputTracking(_enabled && (_downloads || _archive || _media || _tagging || _filmstrip));
        Changed?.Invoke();
    }

    internal bool IsConfigured(LocalPreviewArea area) => !_disposed && _enabled && (area switch
    {
        LocalPreviewArea.Downloads => _downloads,
        LocalPreviewArea.Archive => _archive,
        LocalPreviewArea.Media => _media,
        LocalPreviewArea.Tagging => _tagging,
        LocalPreviewArea.GalleryFilmstrip => _filmstrip,
        _ => false
    });

    internal bool IsActive(LocalPreviewArea area) => IsConfigured(area) && !_paused;

    internal void ToggleSession(LocalPreviewArea area)
    {
        if (!IsConfigured(area)) return;
        _paused = !_paused;
        Changed?.Invoke();
    }

    internal BooruPreviewReveal Subscribe(LocalPreviewIdentity identity, Action changed)
    {
        BooruPreviewReveal reveal;
        if (!identity.IsShareable) reveal = new();
        else if (!_reveals.TryGetValue(identity, out reveal!)) _reveals.Add(identity, reveal = new());
        reveal.Changed += changed;
        return reveal;
    }

    internal void Unsubscribe(LocalPreviewIdentity identity, BooruPreviewReveal reveal, Action changed, BooruPreviewPresentation owner)
    {
        reveal.Changed -= changed;
        if (identity.IsShareable && !reveal.HasListeners) _reveals.Remove(identity);
        reveal.Update(owner, pointer: false, keyboard: false);
    }

    internal void TrackInput(TopLevel topLevel)
    {
        if (_disposed) return;
        if (_inputRoots.TryGetValue(topLevel, out int users))
        {
            _inputRoots[topLevel] = users + 1;
            return;
        }
        _inputRoots.Add(topLevel, 1);
        if (_trackingInput) SubscribeInput(topLevel);
    }

    private void SubscribeInput(TopLevel topLevel)
    {
        topLevel.AddHandler(InputElement.KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        topLevel.AddHandler(InputElement.KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        if (topLevel is Window window) window.Deactivated += OnDeactivated;
    }

    internal void UntrackInput(TopLevel topLevel)
    {
        if (!_inputRoots.TryGetValue(topLevel, out int users)) return;
        if (users > 1) _inputRoots[topLevel] = users - 1;
        else
        {
            _inputRoots.Remove(topLevel);
            if (_trackingInput) UnsubscribeInput(topLevel);
        }
    }

    private void UnsubscribeInput(TopLevel topLevel)
    {
        topLevel.RemoveHandler(InputElement.KeyDownEvent, OnKeyDown);
        topLevel.RemoveHandler(InputElement.KeyUpEvent, OnKeyUp);
        if (topLevel is Window window) window.Deactivated -= OnDeactivated;
    }

    private void UpdateInputTracking(bool track)
    {
        if (_trackingInput == track) return;
        _trackingInput = track;
        foreach (TopLevel topLevel in _inputRoots.Keys)
        {
            if (track) SubscribeInput(topLevel);
            else UnsubscribeInput(topLevel);
        }
        if (track) return;
        _heldKeys.Clear();
        _keyOwners.Clear();
    }

    internal bool IsInitialPress(KeyEventArgs e) => _initialPress.TryGetTarget(out var press) && ReferenceEquals(press, e);

    internal void TrackKeyboardOwner(Key key, Action release) => _keyOwners[key] = release;

    internal void UntrackKeyboardOwner(Key key, Action release)
    {
        if (_keyOwners.TryGetValue(key, out var owner) && owner == release) _keyOwners.Remove(key);
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (_heldKeys.Add(e.Key)) _initialPress.SetTarget(e);
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        _heldKeys.Remove(e.Key);
        if (_keyOwners.Remove(e.Key, out var release)) release();
    }

    private void OnDeactivated(object? sender, EventArgs e)
    {
        // The key may be released while another application has focus.
        _heldKeys.Clear();
        _initialPress.SetTarget(null!);
        ResetInput();
    }

    // Explicit presentation resets keep the latch. A repeat must not reveal a different slot during a fullscreen change.
    internal void ResetInput() => InputReset?.Invoke();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Changed?.Invoke();
        ResetInput();
        UpdateInputTracking(false);
        _inputRoots.Clear();
        _reveals.Clear();
        Changed = null;
        InputReset = null;
    }
}

/// <summary>Install only on local roots. Detached popups and separate windows need their own attachment.</summary>
internal sealed class LocalPreviewPolicy(LocalPreviewScope scope, LocalPreviewArea area, string shortcutContext)
{
    internal static readonly AttachedProperty<LocalPreviewPolicy?> ActiveProperty =
        AvaloniaProperty.RegisterAttached<LocalPreviewPolicy, Control, LocalPreviewPolicy?>("Active", inherits: true);

    internal static LocalPreviewPolicy? Get(Control control) => control.GetValue(ActiveProperty);
    internal LocalPreviewScope Scope => scope;
    internal LocalPreviewArea Area => area;
    internal string ShortcutContext => shortcutContext;
    internal bool IsActive => scope.IsActive(area);

    /// <summary>Keep the lease with the host and dispose it when the host changes scope or closes.</summary>
    internal IDisposable AttachTo(Control root) => new RootAttachment(this, root);

    /// <summary>Build when the existing menu opens so availability, check state and language are current.</summary>
    internal MenuItem? CreateSessionMenuItem()
    {
        if (!scope.IsConfigured(area)) return null;
        MenuItem item = new()
        {
            Header = Texts.T("mediaPrivacy.session"),
            Icon = Commands.CommandBindings.NamedIcon("eye-off"),
            Classes = { "menu-choice-icon" },
            ToggleType = MenuItemToggleType.CheckBox,
            IsChecked = IsActive
        };
        item.Click += (_, _) => scope.ToggleSession(area);
        return item;
    }

    internal bool Protects(BooruPreviewTreatment baseDecision) => IsActive && baseDecision == BooruPreviewTreatment.Show;

    private sealed class RootAttachment : IDisposable
    {
        private readonly LocalPreviewPolicy _policy;
        private readonly Control _root;
        private TopLevel? _topLevel;
        private bool _active;

        internal RootAttachment(LocalPreviewPolicy policy, Control root)
        {
            _policy = policy;
            _root = root;
            _policy.Scope.Changed += Refresh;
            _root.AttachedToVisualTree += OnAttached;
            _root.DetachedFromVisualTree += OnDetached;
            TrackInput();
            Refresh();
        }

        private void Refresh()
        {
            bool active = _policy.IsActive;
            if (_active == active) return;
            _active = active;
            if (active) _root.SetValue(ActiveProperty, _policy);
            else _root.ClearValue(ActiveProperty);
        }
        private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) => TrackInput();
        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e) => UntrackInput();

        private void TrackInput()
        {
            if (_topLevel is null && TopLevel.GetTopLevel(_root) is { } topLevel)
            {
                _topLevel = topLevel;
                _policy.Scope.TrackInput(topLevel);
            }
        }

        private void UntrackInput()
        {
            if (_topLevel is { } topLevel) _policy.Scope.UntrackInput(topLevel);
            _topLevel = null;
        }

        public void Dispose()
        {
            _policy.Scope.Changed -= Refresh;
            _root.AttachedToVisualTree -= OnAttached;
            _root.DetachedFromVisualTree -= OnDetached;
            UntrackInput();
            if (!_active) return;
            _active = false;
            _root.ClearValue(ActiveProperty);
        }
    }
}
