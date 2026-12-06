using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Motion;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests;

[Collection("Avalonia global state")]
public sealed class ButtonStateQuickWinTests
{
    private static readonly XNamespace A = "https://github.com/avaloniaui";

    [Theory, InlineData(false), InlineData(true)]
    public void LinkDangerPrimaryAndDisabledCursorStatesHoldInBothThemes(bool dark) =>
        BooruComponentDispatcher.Run(() =>
        {
            using IDisposable platform = BooruReviewTestPlatform.Enter();
            ThemeTokenTheme theme = dark ? ThemeTokenTheme.Dark : ThemeTokenTheme.Light;
            var link = new Button { Content = "Open link", Classes = { "link" } };
            var explicitTextLink = new Button { Content = new TextBlock { Text = "Explicit link" }, Classes = { "link" } };
            var danger = new Button { Content = "Stop watching", Classes = { "danger" } };
            var primary = new Button { Content = "Save", Classes = { "primary" } };
            var normal = new Button { Content = "Cancel" };
            var window = new Window
            {
                Width = 480,
                Height = 360,
                RequestedThemeVariant = ThemeRuntime.Variant(theme),
                Classes = { MotionPolicy.OffClass },
                Content = new StackPanel { Children = { link, explicitTextLink, danger, primary, normal } }
            };

            try
            {
                window.Show();
                Settle(window);

                Color Token(string key) => ColorOf(Assert.IsAssignableFrom<IBrush>(window.FindResource(window.ActualThemeVariant, key)));

                ContentPresenter linkPresenter = Presenter(link);
                ContentPresenter dangerPresenter = Presenter(danger);
                ContentPresenter primaryPresenter = Presenter(primary);

                // Button.link: rest, pointerover (underlined, transparent, AccentHoverText), pressed, disabled (+ hover/pressed).
                Assert.Equal(Colors.Transparent, ColorOf(linkPresenter.Background));
                Assert.Equal(Token("Workspace.Accent"), ColorOf(linkPresenter.Foreground));
                Assert.False(HasUnderline(link));
                Assert.False(HasUnderline(explicitTextLink));

                var linkState = (IPseudoClasses)link.Classes;
                var explicitLinkState = (IPseudoClasses)explicitTextLink.Classes;
                linkState.Set(":pointerover", true);
                explicitLinkState.Set(":pointerover", true);
                Settle(window);
                Assert.Equal(Colors.Transparent, ColorOf(linkPresenter.Background));
                Assert.Equal(Colors.Transparent, ColorOf(linkPresenter.BorderBrush));
                Assert.Equal(Token("Workspace.AccentHoverText"), ColorOf(linkPresenter.Foreground));
                Assert.True(HasUnderline(link));
                Assert.True(HasUnderline(explicitTextLink));

                linkState.Set(":pressed", true);
                Settle(window);
                Assert.Equal(Colors.Transparent, ColorOf(linkPresenter.Background));
                Assert.Equal(Colors.Transparent, ColorOf(linkPresenter.BorderBrush));
                Assert.Equal(Token("Workspace.AccentHoverText"), ColorOf(linkPresenter.Foreground));

                linkState.Set(":pressed", false);
                linkState.Set(":pointerover", false);
                explicitLinkState.Set(":pointerover", false);
                Settle(window);

                link.IsEnabled = false;
                explicitTextLink.IsEnabled = false;
                Settle(window);
                AssertLinkDisabled(link, linkPresenter, Token);
                Assert.False(HasUnderline(explicitTextLink));

                linkState.Set(":pointerover", true);
                explicitLinkState.Set(":pointerover", true);
                Settle(window);
                AssertLinkDisabled(link, linkPresenter, Token);
                Assert.False(HasUnderline(explicitTextLink));

                linkState.Set(":pressed", true);
                Settle(window);
                AssertLinkDisabled(link, linkPresenter, Token);

                linkState.Set(":pressed", false);
                linkState.Set(":pointerover", false);
                explicitLinkState.Set(":pointerover", false);
                link.IsEnabled = true;
                explicitTextLink.IsEnabled = true;
                Settle(window);

                // Button.danger: rest, pointerover (ErrorSurface + Error), pressed (Error + OnAccent), disabled (+ hover/pressed).
                Assert.Equal(Token("Workspace.Error"), ColorOf(dangerPresenter.Foreground));
                Assert.Equal(Token("Workspace.Error"), ColorOf(dangerPresenter.BorderBrush));

                var dangerState = (IPseudoClasses)danger.Classes;
                dangerState.Set(":pointerover", true);
                Settle(window);
                Assert.Equal(Token("Workspace.ErrorSurface"), ColorOf(dangerPresenter.Background));
                Assert.Equal(Token("Workspace.Error"), ColorOf(dangerPresenter.BorderBrush));
                Assert.Equal(Token("Workspace.Error"), ColorOf(dangerPresenter.Foreground));

                dangerState.Set(":pressed", true);
                Settle(window);
                Assert.Equal(Token("Workspace.Error"), ColorOf(dangerPresenter.Background));
                Assert.Equal(Token("Workspace.Error"), ColorOf(dangerPresenter.BorderBrush));
                Assert.Equal(Token("Workspace.OnAccent"), ColorOf(dangerPresenter.Foreground));

                dangerState.Set(":pressed", false);
                dangerState.Set(":pointerover", false);
                Settle(window);

                danger.IsEnabled = false;
                Settle(window);
                AssertDangerDisabled(danger, dangerPresenter, Token);

                dangerState.Set(":pointerover", true);
                Settle(window);
                AssertDangerDisabled(danger, dangerPresenter, Token);

                dangerState.Set(":pressed", true);
                Settle(window);
                AssertDangerDisabled(danger, dangerPresenter, Token);

                dangerState.Set(":pressed", false);
                dangerState.Set(":pointerover", false);
                danger.IsEnabled = true;
                Settle(window);

                // Button.primary:disabled keeps a visible 1px border (ButtonSolidDisabledBorderBrush).
                Assert.Equal(new Thickness(0), primaryPresenter.BorderThickness);
                primary.IsEnabled = false;
                Settle(window);
                Assert.Equal(Token("ButtonSolidDisabledBackground"), ColorOf(primaryPresenter.Background));
                Assert.Equal(Token("ButtonSolidDisabledForeground"), ColorOf(primaryPresenter.Foreground));
                Assert.Equal(Token("ButtonSolidDisabledBorderBrush"), ColorOf(primaryPresenter.BorderBrush));
                Assert.Equal(new Thickness(1), primaryPresenter.BorderThickness);
                Assert.NotEqual(Token("Workspace.Card"), ColorOf(primaryPresenter.BorderBrush));
                primary.IsEnabled = true;
                Settle(window);

                // Every disabled Button switches Cursor away from Hand (to Arrow).
                foreach (Button button in new[] { normal, link, danger, primary })
                {
                    Cursor? enabledCursor = button.Cursor;
                    Assert.NotNull(enabledCursor);
                    button.IsEnabled = false;
                    Settle(window);
                    Assert.NotNull(button.Cursor);
                    Assert.NotSame(enabledCursor, button.Cursor);
                    button.IsEnabled = true;
                    Settle(window);
                    Assert.Same(enabledCursor, button.Cursor);
                }
            }
            finally { window.Close(); }
        });

    [Fact]
    public void ButtonThemeDefinesArrowCursorOnDisabledAndPreservesDynamicHeightAndRadius()
    {
        XElement theme = XDocument.Load(Root("Desktop/Theming/Controls/Button.axaml")).Root!
            .Elements(A + "ControlTheme").Single();

        Assert.Equal("{DynamicResource Workspace.Layout.ControlHeight.Active}",
            (string?)theme.Elements(A + "Setter").Single(setter => (string?)setter.Attribute("Property") == "MinHeight").Attribute("Value"));
        Assert.Equal("{DynamicResource Workspace.Shape.Radius.Control}",
            (string?)theme.Elements(A + "Setter").Single(setter => (string?)setter.Attribute("Property") == "CornerRadius").Attribute("Value"));

        XElement disabledStyle = Assert.Single(theme.Elements(A + "Style"),
            style => (string?)style.Attribute("Selector") == "^:disabled");
        XElement cursorSetter = Assert.Single(disabledStyle.Elements(A + "Setter"),
            setter => (string?)setter.Attribute("Property") == "Cursor");
        Assert.Equal("Arrow", (string?)cursorSetter.Attribute("Value"));
    }

    private static void AssertLinkDisabled(Button link, ContentPresenter presenter, Func<string, Color> token)
    {
        Assert.Equal(0.75, link.Opacity);
        Assert.Equal(Colors.Transparent, ColorOf(presenter.Background));
        Assert.Equal(Colors.Transparent, ColorOf(presenter.BorderBrush));
        Assert.Equal(token("Workspace.Muted"), ColorOf(presenter.Foreground));
        Assert.False(HasUnderline(link));
    }

    private static void AssertDangerDisabled(Button danger, ContentPresenter presenter, Func<string, Color> token)
    {
        Assert.Equal(0.75, danger.Opacity);
        Assert.Equal(token("Workspace.Raised"), ColorOf(presenter.Background));
        Assert.Equal(token("ButtonDefaultDisabledBorderBrush"), ColorOf(presenter.BorderBrush));
        Assert.Equal(token("ButtonDefaultDisabledForeground"), ColorOf(presenter.Foreground));
        Assert.NotEqual(token("Workspace.ErrorSurface"), ColorOf(presenter.Background));
        Assert.NotEqual(token("Workspace.Error"), ColorOf(presenter.Background));
    }

    private static bool HasUnderline(Button button) =>
        Presenter(button).GetVisualDescendants().OfType<TextBlock>()
            .Any(label => label.TextDecorations?.Any(decoration => decoration.Location == TextDecorationLocation.Underline) == true);

    private static ContentPresenter Presenter(Button button) =>
        Assert.Single(button.GetVisualDescendants().OfType<ContentPresenter>(), part => part.Name == "PART_ContentPresenter");

    private static Color ColorOf(IBrush? brush) => Assert.IsAssignableFrom<ISolidColorBrush>(brush).Color;

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static string Root(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../..", path));
}
