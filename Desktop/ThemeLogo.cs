using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Styling;
using Avalonia.Threading;

namespace MeowChan.Desktop;

/// <summary>
/// The one place that chooses the cat logo: the orange cat in the light theme, the grey cat in the dark
/// theme. Window icons, the tray, dialog icons and the header logo follow the effective (resolved) variant
/// and switch live; an unresolved variant, such as before any theme exists, shows the orange cat. The
/// executable and package icons cannot follow the app theme and stay orange outside this class. The About
/// window is the documentation/credits exception: both cats belong to the identity there, so it shows the
/// pair side by side in either theme (<see cref="ShowPair"/>) instead of following a variant.
/// TS-30 adds the own mascot: <see cref="MascotStore"/> supplies the picture of a slot, a slot that is not
/// filled falls back per slot to the built-in cat, and <see cref="Changed"/> lets every follower (header,
/// every open window, the tray) re-apply at once without a restart.
/// </summary>
internal static class ThemeLogo
{
    internal const string LightAsset = "avares://MeowChan/Assets/meowchan.png";
    internal const string DarkAsset = "avares://MeowChan/Assets/meowchan-dark.png";

    private static readonly ConditionalWeakTable<StyledElement, Follower> s_followed = new();
    private static readonly List<WeakReference<Follower>> s_followers = [];
    private static Bitmap? s_lightBitmap, s_darkBitmap;
    private static WindowIcon? s_lightIcon, s_darkIcon;
    private static bool s_allWindows;

    static ThemeLogo() => MascotStore.Changed += OnMascotChanged;

    /// <summary>
    /// Raised on the UI thread after every mascot change (mode switch, import, reset). Followers re-apply by themselves;
    /// code that resolved a picture once reads it again here.
    /// </summary>
    internal static event Action? Changed;

    internal static string AssetFor(ThemeVariant? variant) => Theming.ThemePreference.IsDark(variant) ? DarkAsset : LightAsset;

    // Decoded once per asset and shared; neither Image nor Window disposes a source it was given.
    internal static Bitmap BuiltInBitmapFor(ThemeVariant? variant) => Theming.ThemePreference.IsDark(variant)
        ? s_darkBitmap ??= Load(DarkAsset)
        : s_lightBitmap ??= Load(LightAsset);

    internal static WindowIcon BuiltInIconFor(ThemeVariant? variant) => Theming.ThemePreference.IsDark(variant)
        ? s_darkIcon ??= new WindowIcon(BuiltInBitmapFor(variant))
        : s_lightIcon ??= new WindowIcon(BuiltInBitmapFor(variant));

    internal static Bitmap BitmapFor(ThemeVariant? variant, bool tray = false) =>
        CustomBitmap(variant, tray) ?? BuiltInBitmapFor(variant);

    internal static Bitmap? PreviewBitmapFor(ThemeVariant? variant, string? mode) => mode switch
    {
        Config.MascotModeHidden => null,
        Config.MascotModeCustom => StoredBitmap(variant, tray: false) ?? BuiltInBitmapFor(variant),
        _ => BuiltInBitmapFor(variant)
    };

    internal static WindowIcon IconFor(ThemeVariant? variant, bool tray = false) =>
        CustomIcon(variant, tray) ?? BuiltInIconFor(variant);

    /// <summary>The slot a variant reads: the window slot, or the smaller tray slot of the same variant.</summary>
    internal static MascotSlot SlotFor(ThemeVariant? variant, bool tray = false)
    {
        bool dark = Theming.ThemePreference.IsDark(variant);
        return tray ? (dark ? MascotSlot.TrayDark : MascotSlot.TrayLight) : (dark ? MascotSlot.Dark : MascotSlot.Light);
    }

    private static bool IsSepia(ThemeVariant? variant) =>
        variant == Theming.ThemePreference.SepiaVariant;

    private static MascotSlot OtherSlot(ThemeVariant? variant) =>
        Theming.ThemePreference.IsDark(variant) ? MascotSlot.Light : MascotSlot.Dark;

    internal static string? CustomFileFor(ThemeVariant? variant) =>
        (IsSepia(variant) ? MascotStore.TryCustomFile(MascotSlot.Sepia) : null)
        ?? MascotStore.TryCustomFile(SlotFor(variant))
        ?? MascotStore.TryCustomFile(OtherSlot(variant));

    /// <summary>
    /// The own picture for a variant, or null when the built-in cat applies. A tray slot wins over the window slot, a
    /// filled sepia slot wins in the sepia theme, and a package that fills only one variant serves both.
    /// </summary>
    private static Bitmap? CustomBitmap(ThemeVariant? variant, bool tray) =>
        MascotStore.IsCustom ? StoredBitmap(variant, tray) : null;

    private static Bitmap? StoredBitmap(ThemeVariant? variant, bool tray)
    {
        if (tray && MascotStore.TryBitmap(SlotFor(variant, tray: true)) is { } trayExact) return trayExact;
        if (IsSepia(variant) && MascotStore.TryBitmap(MascotSlot.Sepia) is { } sepia) return sepia;
        if (MascotStore.TryBitmap(SlotFor(variant)) is { } exact) return exact;
        return MascotStore.TryBitmap(OtherSlot(variant));
    }

    private static WindowIcon? CustomIcon(ThemeVariant? variant, bool tray)
    {
        if (!MascotStore.IsCustom) return null;
        if (tray && MascotStore.TryIcon(SlotFor(variant, tray: true)) is { } trayExact) return trayExact;
        if (IsSepia(variant) && MascotStore.TryIcon(MascotSlot.Sepia) is { } sepia) return sepia;
        if (MascotStore.TryIcon(SlotFor(variant)) is { } exact) return exact;
        return MascotStore.TryIcon(OtherSlot(variant));
    }

    private static Bitmap Load(string asset)
    {
        using var stream = AssetLoader.Open(new Uri(asset));
        return new Bitmap(stream);
    }

    /// <summary>
    /// Shows the orange cat and the grey cat in two images, independent of the theme and of the own mascot: both cats
    /// belong to the identity and the credits of About, so no own mascot ever replaces them there.
    /// </summary>
    internal static void ShowPair(Image orange, Image grey)
    {
        orange.Source = BuiltInBitmapFor(ThemeVariant.Light);
        grey.Source = BuiltInBitmapFor(ThemeVariant.Dark);
    }

    internal static void Follow(Window window) => Follow(window, variant => window.Icon = IconFor(variant));

    /// <summary>Applies the element's current variant now and again on every change; once per element.</summary>
    internal static void Follow(StyledElement element, Action<ThemeVariant?> apply, Window? owner = null) =>
        Register(element, apply, owner ?? element as Window, refreshOnAttach: false);

    /// <summary>Keeps the header logo visible and in sync with the current theme and mascot mode.</summary>
    internal static void FollowHeader(Image image, Window? owner = null) => Register(image, variant =>
    {
        image.Source = BitmapFor(variant);
        image.IsVisible = true;
        // A reappearing header can still hold the same bitmap, so Source alone may not invalidate rendering.
        image.InvalidateVisual();
    }, owner, refreshOnAttach: true);

    internal static void RefreshHeader(Image image)
    {
        if (s_followed.TryGetValue(image, out Follower? follower)) follower.ReapplyOnOwner();
    }

    private static void Register(StyledElement element, Action<ThemeVariant?> apply, Window? owner, bool refreshOnAttach)
    {
        if (s_followed.TryGetValue(element, out _)) return;
        var follower = new Follower(element, apply, owner, refreshOnAttach);
        s_followed.Add(element, follower);
        follower.ReapplyOnOwner();
    }

    /// <summary>The tray is outside the visual tree, so it follows the application's variant until disposed.</summary>
    internal static IDisposable Follow(TrayIcon trayIcon)
    {
        Application? application = Application.Current;
        // The native tray owns its icon separately from the windows, so it receives its own instance.
        Dispatcher dispatcher = trayIcon.Dispatcher;
        bool active = true;
        void Refresh()
        {
            if (active) trayIcon.Icon = IconFor(application?.ActualThemeVariant, tray: true);
        }
        void Apply(object? sender, EventArgs e) => Refresh();
        void OnChanged() => ApplyOn(dispatcher, Refresh);
        Refresh();
        if (application != null) application.ActualThemeVariantChanged += Apply;
        Changed += OnChanged;
        return new Subscription(() =>
        {
            active = false;
            if (application != null) application.ActualThemeVariantChanged -= Apply;
            Changed -= OnChanged;
        });
    }

    /// <summary>
    /// Dialogs that never choose an icon would otherwise show the platform's executable or desktop-entry
    /// icon, which is always orange. Windows that already follow, including the ones that do so from their
    /// constructor to show the right cat from the first frame, are skipped.
    /// </summary>
    internal static void FollowAllWindows()
    {
        if (s_allWindows) return;
        s_allWindows = true;
        Window.WindowOpenedEvent.AddClassHandler<Window>((window, _) => Follow(window));
    }

    private static void OnMascotChanged()
    {
        WeakReference<Follower>[] snapshot;
        lock (s_followers)
        {
            s_followers.RemoveAll(reference => !reference.TryGetTarget(out _));
            snapshot = s_followers.ToArray();
        }
        foreach (WeakReference<Follower> reference in snapshot)
            if (reference.TryGetTarget(out Follower? follower)) follower.ReapplyOnOwner();
        Changed?.Invoke();
    }

    private static void ApplyOn(Dispatcher owner, Action apply)
    {
        if (owner.CheckAccess()) apply();
        else owner.Post(apply);
    }

    // The weak table keeps the callback while its element is alive, even when the callback captures the element.
    // Windows also stop following on Close, including any registrations for their child controls.
    private sealed class Follower
    {
        private readonly StyledElement _element;
        private readonly Visual? _attachment;
        private readonly WeakReference<Follower> _registration;
        private Action<ThemeVariant?>? _apply;

        internal Follower(StyledElement element, Action<ThemeVariant?> apply, Window? owner, bool refreshOnAttach)
        {
            _element = element;
            _apply = apply;
            _registration = new WeakReference<Follower>(this);
            lock (s_followers) s_followers.Add(_registration);
            element.ActualThemeVariantChanged += OnThemeChanged;
            if (refreshOnAttach && element is Visual visual)
            {
                _attachment = visual;
                visual.AttachedToVisualTree += OnAttached;
            }
            if (owner != null) owner.Closed += OnClosed;
        }

        private void Reapply() => _apply?.Invoke(_element.ActualThemeVariant);

        internal void ReapplyOnOwner() => ApplyOn(_element.Dispatcher, Reapply);

        private void OnThemeChanged(object? sender, EventArgs e) => ReapplyOnOwner();

        private void OnAttached(object? sender, VisualTreeAttachmentEventArgs e) => ReapplyOnOwner();

        private void OnClosed(object? sender, EventArgs e)
        {
            _apply = null;
            _element.ActualThemeVariantChanged -= OnThemeChanged;
            if (_attachment != null) _attachment.AttachedToVisualTree -= OnAttached;
            if (sender is Window owner) owner.Closed -= OnClosed;
            lock (s_followers) s_followers.Remove(_registration);
        }
    }

    private sealed class Subscription(Action? dispose) : IDisposable
    {
        private Action? _dispose = dispose;
        public void Dispose()
        {
            _dispose?.Invoke();
            _dispose = null;
        }
    }
}
