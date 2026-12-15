using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using MeowChan.Desktop.WorkViews;

namespace MeowChan.DesktopTests;

// Source wiring and pure policy contracts; native flyout focus/action behaviour is a later smoke gate.
public sealed class MediaBooruOverflowRegistrationTests
{
    [Fact]
    public void BooruUsesTheSameRegisteredOverflowListForMenuAndCount()
    {
        string view = Read("MediaPage.WorkView.cs"), toolbar = Read("MediaPage.Toolbar.cs");
        Assert.Contains("WorkViewElement.SetId(_booruOpen, \"media.toolbar.booru\")", view);
        Assert.Contains("WorkViewElement.SetId(_sizeOverviewTool, \"media.toolbar.size-overview\")", view);
        Assert.Contains("WorkViewElement.SetId(_panelToggle, \"media.toolbar.panel\")", view);
        Match controls = Regex.Match(view, @"private Button\[\] PageHeaderTools\(\) =>\s*_pageHeaderTools \?\?=\s*\[(?<controls>.*?)\];",
            RegexOptions.Singleline);
        Assert.True(controls.Success);
        Assert.Contains("_booruOpen", controls.Groups["controls"].Value);
        Assert.Contains("CustomizableHeaderTools() => [.. PageHeaderTools(), _layoutButton, _shuffle]", view);
        Assert.Contains("HeaderOverflow() => CustomizableHeaderTools().Append(_sort)", view);
        Assert.Contains("control == _sort ? _headerBody.IsVisible && _toolbarOrder is { IsVisible: false } : WorkViewGate.HiddenByView(control)", view);
        Assert.Contains("List<Control> headerItems = HeaderOverflow();", view);
        Assert.Contains("UpdateMore(_more, headerItems);", view);
        Assert.Contains("var headerMenu = (MenuFlyout)_more.Flyout!;", view);
        Assert.Contains("MenuFlyoutContent.PopulateOnOpening(headerMenu, () =>", view);
        Assert.Contains("FillMore(headerMenu, HeaderOverflow());", view);
        Assert.Contains("WorkViewGate.Apply(_booruOpen, view, stateVisible: !HasFooterNavigation && _canOpenBooru?.Invoke() == true)", view);
        Assert.Contains("_panelToggle.IsVisible = _headerBody.IsVisible && CanTogglePanel;", view);
        Assert.DoesNotContain("AddBooruOverflow", toolbar);
        Assert.DoesNotContain("flyout.Items.Insert", toolbar);
        Assert.All(WorkViewSetting.All, mode =>
            Assert.Equal(Presence.Overflow, WorkViewPolicy.Resolve("media.toolbar.booru", mode)));
    }

    [Fact]
    public void PresentationChangesCannotInvokeAnUnavailableBooruAction()
    {
        string source = Read("MediaPage.Toolbar.cs"), view = Read("MediaPage.WorkView.cs");
        Assert.Contains("if (!_lifetime.IsCancellationRequested && _canOpenBooru?.Invoke() == true)", source);
        Assert.Contains("_booruOpen.Click += (_, _) => InvokeBooruOverflow()", view);
        Assert.Contains("LocalizeBooruOverflow();", view);
        Assert.Contains("private void InvokeBooruOverflow()", source);
    }

    private static string Read(string file, [CallerFilePath] string caller = "") =>
        File.ReadAllText(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(caller)!, "../..", "Desktop/Views/Media", file)));
}
