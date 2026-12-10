using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Booru;
using MeowChan.Desktop.Booru;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.DesktopTests;

[Collection("Localization")]
public sealed class LocalPreviewScopeTests
{
    [Fact]
    public void SameBytesSharePointerAndKeyboardButOtherAssetsVersionsAndSessionsStayMasked() => OnUi(() =>
    {
        using TestWindow host = new();
        LocalPreviewIdentity identity = Identity("one");
        Slot first = host.Add(identity);
        Slot second = host.Add(identity);
        Slot other = host.Add(Identity("two"));
        Slot version = host.Add(Identity("one", 'b'));
        using LocalPreviewScope separate = EnabledScope();
        Slot isolated = host.Add(identity, policy: separate.For(LocalPreviewArea.Media));
        Slot unresolved = host.Add(default);
        Slot otherUnresolved = host.Add(default);
        host.Show();

        Point firstCenter = host.Center(first);
        host.Window.MouseMove(firstCenter);
        Assert.False(first.Exposed);
        host.Window.MouseMove(firstCenter + new Point(2, 0));
        Assert.True(first.Exposed);
        Assert.True(second.Exposed);
        Assert.False(other.Exposed);
        Assert.False(version.Exposed);
        Assert.False(isolated.Exposed);

        Assert.True(first.Frame.Focus());
        host.Down();
        host.Window.MouseMove(new Point(1, 150));
        Assert.True(first.Exposed);
        Assert.True(second.Exposed);
        host.Up();
        Assert.False(first.Exposed);
        Assert.False(second.Exposed);

        Point unresolvedCenter = host.Center(unresolved);
        host.Window.MouseMove(unresolvedCenter);
        host.Window.MouseMove(unresolvedCenter + new Point(2, 0));
        Assert.True(unresolved.Exposed);
        Assert.False(otherUnresolved.Exposed);
    });

    [Fact]
    public void RebindingOrChangingFocusUnderHeldVOrStationaryPointerRequiresNewInput() => OnUi(() =>
    {
        using TestWindow host = new();
        Slot first = host.Add(Identity("one"));
        Slot second = host.Add(Identity("one"));
        host.Show();
        Assert.True(first.Frame.Focus());
        host.Down();
        Assert.True(first.Exposed);
        Assert.True(second.Exposed);
        Point center = host.Center(first);
        host.Window.MouseMove(center);
        host.Window.MouseMove(center + new Point(2, 0));

        object oldTicket = first.Preview!.Ticket;
        first.Bind(Identity("two"));
        Assert.False(first.Preview.IsCurrent(oldTicket));
        Assert.False(first.Exposed);
        Assert.False(second.Exposed);
        host.Window.MouseMove(center + new Point(2, 0));
        host.Down();
        Assert.False(first.Exposed);
        Assert.True(second.Frame.Focus());
        host.Down();
        Assert.False(second.Exposed);
        host.Up();
        host.Down();
        Assert.True(second.Exposed);
        host.Up();
    });

    [Fact]
    public void LosingActivationConcealsThePreviewAndRearmsTheNextPressWithoutKeyUp() => OnUi(() =>
    {
        using TestWindow host = new();
        Slot slot = host.Add(Identity("one"));
        host.Show();
        Assert.True(slot.Frame.Focus());
        host.Down();
        Assert.True(slot.Exposed);

        host.Scope.ResetInput();
        Assert.False(slot.Exposed);
        host.Down();
        Assert.False(slot.Exposed);
        host.Up();
        host.Down();
        Assert.True(slot.Exposed);

        host.Window.PlatformImpl!.Deactivated?.Invoke();
        Assert.False(slot.Exposed);
        // V is released outside this window, so the next event is a fresh press.
        host.Window.PlatformImpl!.Activated?.Invoke();
        Assert.True(slot.Frame.Focus());
        host.Down();
        Assert.True(slot.Exposed);
        host.Up();
        Assert.False(slot.Exposed);
    });

    [Fact]
    public void EachReceiverChecksPermissionAndRejectsLateAuthorizationAfterRebindOrRelease() => OnUi(() =>
    {
        using TestWindow host = new();
        TaskCompletionSource<bool> old = new();
        TaskCompletionSource<bool> pending = new();
        LocalPreviewIdentity identity = Identity("one");
        Slot sender = host.Add(identity);
        Slot denied = host.Add(identity, allowed: false);
        Slot delayed = host.Add(identity, authorize: _ => old.Task);
        host.Show();
        Assert.True(sender.Frame.Focus());
        host.Down();
        Assert.True(sender.Exposed);
        Assert.False(denied.Exposed);
        Assert.False(delayed.Exposed);
        delayed.Bind(Identity("two"), authorize: _ => pending.Task);
        old.SetResult(true);
        Dispatcher.UIThread.RunJobs();
        Assert.False(delayed.Exposed);
        Assert.False(denied.Exposed);
        host.Up();

        Assert.True(delayed.Frame.Focus());
        host.Down();
        Assert.False(delayed.Exposed);
        host.Up();
        pending.SetResult(true);
        Dispatcher.UIThread.RunJobs();
        Assert.False(delayed.Exposed);
    });

    [Fact]
    public void UnbindingUpdatesHelpAndNativeTextInputRetainsTheKey() => OnUi(() =>
    {
        using TestWindow host = new();
        Slot slot = host.Add(Identity("one"));
        TextBox input = new();
        host.Root.Children.Add(input);
        host.Show();
        ShortcutBindingsSection saved = ShortcutService.CurrentSection;
        try
        {
            ShortcutService.Publish(saved.Set(CommandCatalog.BooruRevealPreview, []));
            Assert.Equal(Texts.T("booru.previewPrivacy.revealPointer"), AutomationProperties.GetHelpText(slot.Frame));
            Assert.True(slot.Frame.Focus());
            host.Down();
            Assert.False(slot.Exposed);
            host.Up();

            ShortcutService.Publish(saved.Set(CommandCatalog.BooruRevealPreview, [ShortcutGesture.Parse("J")]));
            Assert.Equal(Texts.T("booru.previewPrivacy.reveal", "J"), AutomationProperties.GetHelpText(slot.Frame));
            Assert.True(input.Focus());
            host.Window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.None);
            Assert.False(slot.Exposed);
            host.Window.KeyReleaseQwerty(PhysicalKey.J, RawInputModifiers.None);
            Assert.True(slot.Frame.Focus());
            host.Window.KeyPressQwerty(PhysicalKey.J, RawInputModifiers.None);
            Assert.True(slot.Exposed);
            slot.Frame.IsVisible = false;
            Assert.False(slot.Exposed);
            slot.Frame.IsVisible = true;
            Assert.False(slot.Exposed);
            host.Window.KeyReleaseQwerty(PhysicalKey.J, RawInputModifiers.None);
        }
        finally { ShortcutService.Publish(saved); }
    });

    [Fact]
    public void ExistingArchiveAssignmentWinsThereAndBooruAndDownloadsKeepTheirDefault()
    {
        var bindings = EffectiveShortcutBindings.Build(new ShortcutBindingsSection()
            .Set("archive.select-page", [ShortcutGesture.Parse("V")]), ShortcutPlatform.Linux);
        KeyEventArgs v = new() { Key = Key.V };
        Assert.False(bindings.MatchesLocalPreview(v, "archive"));
        Assert.True(bindings.MatchesLocalPreview(v, "downloads"));
        Assert.True(bindings.Matches(v, CommandCatalog.BooruRevealPreview, "booru"));
        Assert.DoesNotContain(bindings.Issues, issue => issue.BlocksSave);
    }

    [Fact]
    public void InactiveAndProviderRestrictedSlotsDoNotInstallLocalPresentation() => OnUi(() =>
    {
        using TestWindow host = new();
        Slot slot = host.Add(Identity("one"));
        host.Show();
        slot.Bind(Identity("one"), treatment: BooruPreviewTreatment.Blur);
        Assert.Null(slot.Preview);
        Assert.Same(slot.Picture, Assert.Single(slot.Frame.Children));
        slot.Bind(Identity("one"), treatment: BooruPreviewTreatment.Hide);
        Assert.Null(slot.Preview);
        host.Scope.ToggleSession(LocalPreviewArea.Media);
        slot.Bind(Identity("one"));
        Assert.Null(slot.Preview);
        Assert.False(slot.Frame.Focusable);
        Assert.Null(AutomationProperties.GetHelpText(slot.Frame));
    });

    private static void OnUi(Action test) => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        ShortcutBindingsSection saved = ShortcutService.CurrentSection;
        ShortcutService.Publish(new ShortcutBindingsSection());
        try { test(); }
        finally { ShortcutService.Publish(saved); }
    });

    private static LocalPreviewScope EnabledScope()
    {
        LocalPreviewScope scope = new();
        scope.Apply(new Config { LocalMediaPreviewPrivacyEnabled = true });
        return scope;
    }

    private static LocalPreviewIdentity Identity(string asset, char hash = 'a') =>
        new(new(new ResourceId("board", "media", "123"), "/media/thread", asset), new(new string(hash, 64), 100));

    private sealed class Slot(Grid frame, Control picture, LocalPreviewPolicy policy)
    {
        internal Grid Frame => frame;
        internal Control Picture => picture;
        internal LocalPreviewPresentation? Preview { get; private set; }
        internal bool Exposed => Preview?.IsPictureExposed == true;

        internal void Bind(LocalPreviewIdentity identity, bool allowed = true, Func<CancellationToken, Task<bool>>? authorize = null,
            BooruPreviewTreatment treatment = BooruPreviewTreatment.Show) =>
            Preview = LocalPreviewPresentation.Bind(Preview, policy, new LocalPreviewBinding(identity, treatment, () => allowed, authorize),
                frame, picture, frame, frame, BooruPreviewHint.Badge);
    }

    private sealed class TestWindow : IDisposable
    {
        private readonly List<Slot> _slots = new();
        internal LocalPreviewScope Scope { get; } = EnabledScope();
        internal StackPanel Root { get; } = new() { Orientation = Orientation.Horizontal, Spacing = 6, Background = Brushes.Transparent };
        internal Window Window { get; } = new() { Width = 850, Height = 220 };

        internal Slot Add(LocalPreviewIdentity identity, bool allowed = true, LocalPreviewPolicy? policy = null,
            Func<CancellationToken, Task<bool>>? authorize = null)
        {
            Border picture = new() { Background = Brushes.White };
            Grid frame = new() { Width = 90, Height = 100, VerticalAlignment = VerticalAlignment.Top, Children = { picture } };
            Slot slot = new(frame, picture, policy ?? Scope.For(LocalPreviewArea.Media));
            Root.Children.Add(frame);
            _slots.Add(slot);
            slot.Bind(identity, allowed, authorize);
            return slot;
        }

        internal void Show()
        {
            Window.Content = Root;
            Scope.TrackInput(Window);
            Window.Show();
            Window.PlatformImpl!.Activated?.Invoke();
            ContextGestures.Settle(Window);
        }

        internal Point Center(Slot slot) =>
            Assert.IsType<Point>(slot.Picture.TranslatePoint(new Rect(slot.Picture.Bounds.Size).Center, Window));

        internal void Down() => Window.KeyPressQwerty(PhysicalKey.V, RawInputModifiers.None);
        internal void Up() => Window.KeyReleaseQwerty(PhysicalKey.V, RawInputModifiers.None);

        public void Dispose()
        {
            foreach (Slot slot in _slots) slot.Preview?.Dispose();
            Window.Close();
            Scope.Dispose();
        }
    }
}
