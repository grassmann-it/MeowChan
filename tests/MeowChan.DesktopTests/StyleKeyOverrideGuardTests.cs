using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan.DesktopTests;

/// <summary>
/// Bug-class audit 2026-11-16, class 1 (style key mismatch): a control that derives from a templated control of the framework or of Ursa takes its template from
/// the control theme of its style key, which is its own type unless it says otherwise. A subclass without <c>StyleKeyOverride</c> finds no theme and
/// can draw without a template or hit target. The assembly scan checks the style keys and the headless test checks the rendered controls.
/// </summary>
[Collection("Avalonia global state")]
public sealed class StyleKeyOverrideGuardTests
{
    private static readonly BindingFlags Declared = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;

    [Fact]
    public void EveryConcreteSubclassOfAThemedControlOverridesItsStyleKey()
    {
        Assembly product = typeof(MeowChan.Desktop.GalleryViewer).Assembly;
        List<string> missing = [];
        foreach (Type type in product.GetTypes())
        {
            if (type.IsAbstract || type.IsGenericTypeDefinition || !typeof(TemplatedControl).IsAssignableFrom(type)) continue;
            // UserControl and Window are the framework's own hosts: their style key is the framework type and they are not themed by subclass.
            if (typeof(UserControl).IsAssignableFrom(type) || typeof(Window).IsAssignableFrom(type) || typeof(Avalonia.Controls.Primitives.PopupRoot).IsAssignableFrom(type)) continue;
            // Only a subclass of a type of another assembly that the theme knows can lose its theme; a base of this assembly is judged where it is declared.
            Type? baseType = type.BaseType;
            if (baseType == null || baseType.Assembly == product || baseType == typeof(TemplatedControl)) continue;
            if (HasOverride(type, product)) continue;
            // This presenter supplies its own template. The rendering test below covers its items host and hit target.
            if (type == typeof(CascadingMenu)) continue;
            missing.Add(type.FullName + " : " + baseType.Name);
        }
        Assert.True(missing.Count == 0,
            "These subclasses of a themed control do not override StyleKeyOverride (they draw without a template). Return the base control's type from it:\n" + string.Join("\n", missing));
    }

    // The override is declared by the type itself or by a base class of this assembly that sits between it and the framework control.
    private static bool HasOverride(Type type, Assembly product)
    {
        for (Type? current = type; current != null && current.Assembly == product; current = current.BaseType)
            if (current.GetProperty("StyleKeyOverride", Declared) != null) return true;
        return false;
    }

    [Fact]
    public void TheGuardSeesAMissingOverride()
    {
        Assert.False(HasOverride(typeof(NoOverrideButton), typeof(NoOverrideButton).Assembly));
        Assert.True(HasOverride(typeof(OverridingButton), typeof(OverridingButton).Assembly));
        Assert.True(HasOverride(typeof(InheritingButton), typeof(InheritingButton).Assembly));
    }

    [Fact]
    public void StartupIndicatorUsesTheButtonTemplateAndCascadingMenuRendersItsOwnItemsHost() =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            var status = new StartupVerificationIndicator();
            var menu = new CascadingMenu();
            menu.Present("Background", "image");
            menu.SetChoices(["Black", "White"], 0);
            var window = new Window
            {
                Width = 480,
                Height = 240,
                Content = new StackPanel { Children = { status, menu } }
            };
            try
            {
                window.Show();
                Assert.False(status.IsEffectivelyVisible);
                status.Apply(StartupVerificationIndicator.Resolve(DesktopSessionState.Starting,
                    catalogReadable: false, pluginsReady: false, closing: false));
                ContextGestures.Settle(window);

                var buttonPart = Assert.Single(status.GetVisualDescendants().OfType<ContentPresenter>(),
                    part => part.Name == "PART_ContentPresenter");
                Assert.True(buttonPart.IsEffectivelyVisible);
                Assert.Same(status.Content, buttonPart.Child);
                AssertRenderedAndHit(status);

                var itemsPart = Assert.Single(menu.GetVisualChildren().OfType<ItemsPresenter>(),
                    part => part.Name == "PART_ItemsPresenter");
                Assert.True(itemsPart.IsEffectivelyVisible);
                Assert.True(itemsPart.IsVisualAncestorOf(menu.Row));
                AssertRenderedAndHit(menu.Row);

                status.Apply(StartupVerificationIndicator.Resolve(DesktopSessionState.Ready,
                    catalogReadable: true, pluginsReady: true, closing: false));
                ContextGestures.Settle(window);
                Assert.False(status.IsEffectivelyVisible);

                void AssertRenderedAndHit(Control control)
                {
                    Assert.True(control.IsEffectivelyVisible);
                    Assert.True(control.Bounds.Width > 0 && control.Bounds.Height > 0);
                    Point center = Assert.IsType<Point>(control.TranslatePoint(new Rect(control.Bounds.Size).Center, window));
                    Visual hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(center));
                    Assert.True(ReferenceEquals(hit, control) || control.IsVisualAncestorOf(hit));
                }
            }
            finally { window.Close(); }
        });

    private class NoOverrideButton : Button { }
    private class OverridingButton : Button { protected override Type StyleKeyOverride => typeof(Button); }
    private sealed class InheritingButton : OverridingButton { }
}
