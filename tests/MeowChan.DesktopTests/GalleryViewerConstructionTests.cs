using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.LogicalTree;
using Avalonia.Platform;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

/// <summary>
/// FP1 (smoke run wave 5): <c>new GalleryViewer()</c> threw "GalleryPlaybackTools already has a visual parent GalleryOverflowMenu" because the
/// first PlaceSlideshowToggle (slideshow not on the bar: the Barebones start) gave back the never-lent settings panel into "⋯" and the
/// constructor then added it a second time. The viewer is built without a window here and applies chrome at startup and in every work
/// view. The settings panel and the slideshow toggle each have one owner.
/// </summary>
[CollectionDefinition("Gallery viewer construction", DisableParallelization = true)]
public sealed class GalleryViewerConstructionCollection;

[Collection("Gallery viewer construction")]
public sealed class GalleryViewerConstructionTests
{

    [Theory]
    [InlineData(WorkView.Barebones)]
    [InlineData(WorkView.Simple)]
    [InlineData(WorkView.Advanced)]
    public void TheViewerIsBuiltInEveryWorkViewAndTheSlideshowSettingsHaveOneOwner(WorkView view) => BooruComponentDispatcher.Run(() =>
    {
        // No window: the filmstrip asks for a cursor, so a cursor factory that hands out inert cursors stands in for the platform.
        using IDisposable scope = AvaloniaLocator.EnterScope();
        AvaloniaLocator.CurrentMutable.Bind<ICursorFactory>().ToConstant(Inert<ICursorFactory>());
        GalleryViewer viewer = new();
        AssertSlideshowPlacement(viewer);
        viewer.ApplyWorkView(view);
        AssertSlideshowPlacement(viewer);
        // Back and forth between the views (the toggle moves between the bar and the menu): the panel never doubles or gets lost.
        foreach (WorkView next in new[] { WorkView.Advanced, WorkView.Barebones, WorkView.Simple, view })
        {
            viewer.ApplyWorkView(next);
            AssertSlideshowPlacement(viewer);
        }
        viewer.SetSlideshowMenuOpen(false); // closing a menu that never opened gives nothing back twice
        AssertSlideshowPlacement(viewer);
    });

    [Fact]
    public void TheMediaLibraryOpensItsSelectedTileInTheGallery() => RateAndTagWindowFixture.RunMediaPage(async (window, page) =>
    {
        var selected = Assert.Single(page.Tiles).Entry;
        Control tile = Assert.IsAssignableFrom<Control>(page.Grid.ContainerFromIndex(0));
        Assert.True(tile.Focus());
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyReleaseQwerty(PhysicalKey.Enter, RawInputModifiers.None);

        ContentControl host = window.FindControl<ContentControl>("GalleryHost")!;
        await BooruTestSupport.WaitAsync(() => host.IsEffectivelyVisible && host.Content is GalleryViewer viewer
            && viewer.CurrentEntry is { } entry && entry.Key.Thread == selected.Thread && entry.Asset.AssetId == selected.AssetId,
            "the media library tile in the gallery");
        RateAndTagWindowFixture.Escape(window);
        await BooruTestSupport.WaitAsync(() => !host.IsEffectivelyVisible && page.Grid.IsKeyboardFocusWithin,
            "focus back in the media library");
    });

    private static T Inert<T>() where T : class => DispatchProxy.Create<T, InertProxy>();

    // Answers every call with null, an inert cursor (ICursorImpl) or the default value.
    public class InertProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Type? result = targetMethod?.ReturnType;
            if (result == null || result == typeof(void)) return null;
            if (result.IsInterface)
                return typeof(DispatchProxy).GetMethod(nameof(DispatchProxy.Create), 2, Type.EmptyTypes)!
                    .MakeGenericMethod(result, typeof(InertProxy)).Invoke(null, null);
            return result.IsValueType ? Activator.CreateInstance(result) : null;
        }
    }

    private static void AssertSlideshowPlacement(GalleryViewer viewer)
    {
        Panel menu = Assert.IsAssignableFrom<Panel>(viewer.OverflowMenuContent);
        Assert.Same(viewer.LayoutFlyout, viewer.SlideshowFlyout);
        Assert.Same(viewer.GalleryView.Surface, viewer.SlideshowSettingsPanel);
        Assert.DoesNotContain(menu.GetLogicalDescendants(), child => ReferenceEquals(child, viewer.GalleryView.Surface));
        Control toggle = Assert.IsAssignableFrom<Control>(viewer.WorkViewControl("gallery.toolbar.slideshow"));
        Panel toggleHost = Assert.IsAssignableFrom<Panel>(toggle.Parent);
        Assert.Single(toggleHost.Children, child => ReferenceEquals(child, toggle));
        if (viewer.ChromePlan.Slideshow) Assert.Equal("GallerySlideshowSplit", toggleHost.Name);
        else Assert.Contains(toggleHost, menu.GetLogicalDescendants());
    }

    // ---- the loan itself: a panel that was never lent is not the loan's to give back ----

    [Fact]
    public void ReturningAPanelThatWasNeverLentDoesNotPlaceIt()
    {
        StackPanel home = new(), panel = new();
        PanelLoan loan = new(home, panel, new ScrollViewer());
        loan.Return(); // the owner has not placed the panel yet (the viewer's constructor)
        Assert.Null(panel.Parent);
        Assert.Empty(home.Children);
        loan.PlaceAtHome(); // the owner places it: once
        loan.PlaceAtHome();
        Assert.Single(home.Children, child => ReferenceEquals(child, panel));
        loan.Return();
        Assert.Single(home.Children, child => ReferenceEquals(child, panel));
    }

    [Fact]
    public void PlacingAtHomeDetachesThePanelFromAnotherParentFirst()
    {
        StackPanel home = new(), elsewhere = new(), panel = new();
        elsewhere.Children.Add(panel);
        ScrollViewer host = new();
        PanelLoan loan = new(home, panel, host);
        loan.PlaceAtHome();
        Assert.Same(home, panel.Parent);
        Assert.Empty(elsewhere.Children);
        loan.Lend();
        loan.PlaceAtHome(); // the owner takes it back while lent: the host lets go first
        Assert.Null(host.Content);
        Assert.False(loan.IsLent);
        Assert.Single(home.Children, child => ReferenceEquals(child, panel));
        loan.Return(); // nothing is lent any more
        Assert.Single(home.Children, child => ReferenceEquals(child, panel));
    }
}
