using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Theming;

namespace MeowChan.DesktopTests.DesignLint;

/// <summary>
/// TS-70 chrome invariant: the outer window form (square frame, 40 dip title bar, caption buttons, macOS traffic lights, system
/// title fallback) is not a theme token. Every way a theme, shape.scale or density could reach it fails here: in the sources that
/// own the frame, in the styles that paint it, in the published tokens and on a real bar under every setting.
/// </summary>
[Collection("Avalonia global state")]
public sealed class ChromeInvariantTests
{
    private static readonly string[] ChromeSources =
    {
        "Desktop/WindowChrome.cs", "Desktop/WindowChromeBar.cs", "Desktop/WindowChromePolicy.cs", "Desktop/Shell/MainWindow.Chrome.cs"
    };

    private static readonly string[] ChromeStyleClasses = { "window-caption", "window-close", "window-caption-icon", "shell-bar" };

    private static string Source(string path, [CallerFilePath] string sourcePath = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(sourcePath)!, "../../..", path));

    // ---- checkers (the tests below also run them on deliberately broken input, so a loose checker cannot go green) -------

    /// <summary>Code that owns the frame must not mention a corner radius or a radius/shape token at all (the only rounding it
    /// touches is the Windows DWM preference, which asks for <c>DoNotRound</c>).</summary>
    internal static IReadOnlyList<string> CodeViolations(string code) =>
        Regex.Matches(DesignLintScanner.StripCodeComments(code),
                @"CornerRadius|Workspace\.(Radius|Shape)\b|DesignTokenKeys\.(Radius|Shape)|ShapeTokens|ThemeTokenResolver|PersonalDesignTokens|DensityScale|WindowCornerPreference\.(?!DoNotRound|Default)\w+")
            .Select(m => m.Value).ToList();

    /// <summary>Styles of the caption/title bar classes may set CornerRadius only to zero (the static zero role).</summary>
    internal static IReadOnlyList<string> StyleViolations(string axaml)
    {
        var found = new List<string>();
        foreach (XElement style in XDocument.Parse(axaml).Descendants().Where(e => e.Name.LocalName == "Style"))
        {
            string selector = (string?)style.Attribute("Selector") ?? "";
            if (!ChromeStyleClasses.Any(c => Regex.IsMatch(selector, @"\." + Regex.Escape(c) + @"(?![\w-])"))) continue;
            foreach (XElement setter in style.Elements().Where(e => e.Name.LocalName == "Setter"))
            {
                string property = (string?)setter.Attribute("Property") ?? "";
                string value = ((string?)setter.Attribute("Value") ?? "").Trim();
                if (property is "CornerRadius" && value is not ("0" or "{StaticResource Workspace.Shape.Radius.Outer}" or "{StaticResource Workspace.Shape.Radius.Band}"))
                    found.Add(selector + " CornerRadius=" + value);
                if (property.Contains("Radius", StringComparison.Ordinal) && property != "CornerRadius")
                    found.Add(selector + " " + property + "=" + value);
            }
        }
        return found;
    }

    /// <summary>The XAML title bar and its caption buttons carry no radius of their own.</summary>
    internal static IReadOnlyList<string> MarkupViolations(string axaml)
    {
        var frames = new HashSet<string>(StringComparer.Ordinal) { "WorkspaceTitleBarFrame", "WorkspaceTitleBar" };
        var found = new List<string>();
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        foreach (XElement element in XDocument.Parse(axaml).Descendants())
        {
            bool caption = element.AncestorsAndSelf().Any(e => (string?)e.Attribute(x + "Name") == "WindowCaptionButtons");
            if (!caption && !frames.Contains((string?)element.Attribute(x + "Name") ?? "")) continue;
            foreach (XAttribute attribute in element.Attributes().Where(a => a.Name.LocalName.Contains("Radius", StringComparison.Ordinal)))
                if (attribute.Value.Trim() is not ("0" or "{StaticResource Workspace.Shape.Radius.Outer}" or "{StaticResource Workspace.Shape.Radius.Band}"))
                    found.Add(element.Name.LocalName + " " + attribute.Name.LocalName + "=" + attribute.Value);
        }
        return found;
    }

    [Fact]
    public void FrameSourcesNeverReferenceRadiusShapeOrDensity()
    {
        foreach (string path in ChromeSources)
            Assert.True(CodeViolations(File.ReadAllText(Source(path))).Count == 0,
                path + " must not depend on radius/shape/density (outer form is not a theme token): " + string.Join(", ", CodeViolations(File.ReadAllText(Source(path)))));
    }

    [Theory]
    [InlineData("var b = new Border { CornerRadius = new CornerRadius(8) };", "CornerRadius")]
    [InlineData("x.CornerRadius = (CornerRadius)FindResource(\"Workspace.Radius.Card\");", "Workspace.Radius")]
    [InlineData("var r = DesignTokenKeys.RadiusCard;", "DesignTokenKeys.Radius")]
    [InlineData("var r = DesignTokenKeys.ShapeRadiusOuter;", "DesignTokenKeys.Shape")]
    [InlineData("Win32Properties.SetWindowCornerPreference(w, Win32Properties.WindowCornerPreference.Round);", "WindowCornerPreference.Round")]
    [InlineData("var h = tokens.Layout.DensityScale * 40;", "DensityScale")]
    public void TheFrameCheckerCatchesEveryFormViolation(string code, string expected) =>
        Assert.Contains(CodeViolations(code), v => v.StartsWith(expected, StringComparison.Ordinal));

    [Fact]
    public void TheFrameCheckerAcceptsTheSquareWindowsPreferenceAndComments() =>
        Assert.Empty(CodeViolations("// CornerRadius is not used here\nWin32Properties.SetWindowCornerPreference(w, Win32Properties.WindowCornerPreference.DoNotRound);"));

    [Fact]
    public void CaptionAndTitleBarStylesStaySquare()
    {
        Assert.Empty(StyleViolations(File.ReadAllText(Source(DesignLintScanner.StylesFile))));
        Assert.Empty(MarkupViolations(File.ReadAllText(Source("Desktop/Shell/MainWindow.axaml"))));
        // Not vacuous: the selectors exist.
        string styles = File.ReadAllText(Source(DesignLintScanner.StylesFile));
        foreach (string cls in new[] { "window-caption", "window-close", "shell-bar" })
            Assert.Contains("." + cls, styles, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<Styles xmlns=\"https://github.com/avaloniaui\"><Style Selector=\"Button.window-caption\"><Setter Property=\"CornerRadius\" Value=\"{DynamicResource Workspace.Shape.Radius.Control}\" /></Style></Styles>")]
    [InlineData("<Styles xmlns=\"https://github.com/avaloniaui\"><Style Selector=\"Border.shell-bar\"><Setter Property=\"CornerRadius\" Value=\"6\" /></Style></Styles>")]
    [InlineData("<Styles xmlns=\"https://github.com/avaloniaui\"><Style Selector=\"Button.window-caption:pointerover /template/ ContentPresenter\"><Setter Property=\"CornerRadius\" Value=\"{DynamicResource Workspace.Shape.Radius.Control}\" /></Style></Styles>")]
    public void TheStyleCheckerCatchesARoundedCaption(string axaml) => Assert.NotEmpty(StyleViolations(axaml));

    [Fact]
    public void TheStyleCheckerIgnoresOtherClassesAndAcceptsZero()
    {
        Assert.Empty(StyleViolations("<Styles xmlns=\"https://github.com/avaloniaui\"><Style Selector=\"Button.card\"><Setter Property=\"CornerRadius\" Value=\"{DynamicResource Workspace.Shape.Radius.Card}\" /></Style>"
            + "<Style Selector=\"Button.window-caption\"><Setter Property=\"CornerRadius\" Value=\"{StaticResource Workspace.Shape.Radius.Outer}\" /></Style></Styles>"));
        Assert.NotEmpty(MarkupViolations("<Window xmlns=\"https://github.com/avaloniaui\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Border x:Name=\"WorkspaceTitleBarFrame\" CornerRadius=\"4\" /></Window>"));
        Assert.Empty(MarkupViolations("<Window xmlns=\"https://github.com/avaloniaui\" xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\"><Border x:Name=\"WorkspaceTitleBarFrame\" CornerRadius=\"0\" /><Border CornerRadius=\"6\" /></Window>"));
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("{DynamicResource Workspace.Shape.Radius.Control}", true)]
    public void HeaderToolsCanRoundWhileCaptionButtonsMustStaySquare(string captionRadius, bool violates)
    {
        string axaml = $$"""
            <Window xmlns="https://github.com/avaloniaui" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
              <Border x:Name="WorkspaceTitleBarFrame">
                <Grid x:Name="WorkspaceTitleBar">
                  <Button x:Name="HeaderTool" CornerRadius="{DynamicResource Workspace.Shape.Radius.ControlStart}" />
                  <StackPanel x:Name="WindowCaptionButtons">
                    <Button Classes="window-caption" CornerRadius="{{captionRadius}}" />
                  </StackPanel>
                </Grid>
              </Border>
            </Window>
            """;
        Assert.Equal(violates ? 1 : 0, MarkupViolations(axaml).Count);
    }

    // ---- tokens -----------------------------------------------------------------------------------------------------

    private static ThemeTokenDocument ShapeTheme(double scale)
    {
        string json = "{\"format\":\"meowchan-theme\",\"version\":2,\"tokens\":1,\"base\":\"Dark\","
            + "\"meta\":{\"id\":\"example.shape\",\"name\":\"Shape\",\"version\":\"1.0.0\"},"
            + "\"shape\":{\"scale\":" + scale.ToString(System.Globalization.CultureInfo.InvariantCulture) + "},\"density\":{\"scale\":1.25}}";
        ThemeTokenParseResult parsed = ThemeTokenDocumentFile.Parse(Encoding.UTF8.GetBytes(json));
        Assert.True(parsed.Success, string.Join(", ", parsed.Diagnostics));
        return parsed.Document!;
    }

    public static IEnumerable<object[]> Settings()
    {
        foreach (ThemeTokenTheme variant in new[] { ThemeTokenTheme.Light, ThemeTokenTheme.Dark })
            foreach ((int shape, int density, int text) in new[] { (0, 80, 90), (0, 100, 100), (100, 100, 100), (150, 125, 150), (50, 80, 150), (150, 80, 90) })
                yield return new object[] { variant.ToString(), shape, density, text };
    }

    private static ResolvedDesignTokens Resolve(ThemeTokenTheme variant, int shape, int density, int text, ThemeTokenDocument? theme = null)
    {
        var config = new Config { UiTextPercent = text, PersonalAppearance = new() { ShapePercent = shape, DensityPercent = density } };
        return ThemeTokenResolver.Resolve(theme, variant, config.PersonalDesignTokens).Tokens!;
    }

    [Theory, MemberData(nameof(Settings))]
    public void OuterFormAndBandsAreIdenticalUnderEverySetting(string variant, int shape, int density, int text) => BooruComponentDispatcher.Run(() =>
    {
        foreach (ThemeTokenDocument? theme in new[] { null, ShapeTheme(1.5), ShapeTheme(0) })
        {
            ResolvedDesignTokens tokens = Resolve(Enum.Parse<ThemeTokenTheme>(variant), shape, density, text, theme);
            Assert.Equal(default, tokens.Shape.Outer);
            Assert.Equal(default, tokens.Shape.Band);
            Assert.Equal((40d, 40d, 24d), (tokens.Layout.BandTitleBar, tokens.Layout.BandFooter, tokens.Layout.BandStatusBar));
            Assert.Equal(WorkspaceMetrics.TitleBarHeight, tokens.Layout.BandTitleBar);

            var resources = new ResourceDictionary();
            DesignTokenRuntime.WriteResources(resources, tokens);
            Assert.Equal(default, (CornerRadius)resources[DesignTokenKeys.ShapeRadiusOuter]!);
            Assert.Equal(default, (CornerRadius)resources[DesignTokenKeys.ShapeRadiusBand]!);
            Assert.Equal(40d, resources[DesignTokenKeys.LayoutBandTitleBar]);
            // No published key addresses the window frame, the caption or the title bar with a rounded value or a theme-dependent size.
            foreach (string key in resources.Keys.OfType<string>().Where(k => Regex.IsMatch(k, @"(Window|Caption|TitleBar|Traffic)", RegexOptions.IgnoreCase)
                         && !k.StartsWith("Workspace.Layout.Band.", StringComparison.Ordinal)))
                Assert.True(resources[key] is not CornerRadius cr || cr == default, key);
        }
    });

    // ---- a real bar -------------------------------------------------------------------------------------------------

    [Fact]
    public void ACaptionBarKeepsItsSquareGeometryAndTheFrameDecorationsUnderEverySetting() => BooruComponentDispatcher.Run(() =>
    {
        using IDisposable platform = BooruReviewTestPlatform.Enter();
        var bar = new WindowChromeBar { IsVisible = true };
        var window = new Window { Width = 900, Height = 400, Content = new DockPanel { Children = { bar } } };
        window.SetRenderScaling(1.5);
        Size? expectedBar = null;
        Size? expectedButton = null;
        try
        {
            window.Show();
            ResourceDictionary? previous = null;
            foreach (object[] setting in Settings())
            {
                ResolvedDesignTokens tokens = Resolve(Enum.Parse<ThemeTokenTheme>((string)setting[0]), (int)setting[1], (int)setting[2], (int)setting[3]);
                var resources = new ResourceDictionary();
                DesignTokenRuntime.WriteResources(resources, tokens);
                if (previous == null) window.Resources.MergedDictionaries.Add(resources);
                else window.Resources.MergedDictionaries[0] = resources;
                previous = resources;
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();

                Assert.Equal(WorkspaceMetrics.TitleBarHeight, bar.Bounds.Height);
                Assert.Equal(default, bar.MaterialFrame.CornerRadius);
                Button[] buttons = bar.GetVisualDescendants().OfType<Button>().ToArray();
                Assert.Equal(3, buttons.Length);
                Assert.All(buttons, button => Assert.Equal(default, button.CornerRadius));
                Size barSize = bar.Bounds.Size;
                Size buttonSize = buttons[0].Bounds.Size;
                Assert.Equal(expectedBar ??= barSize, barSize);
                Assert.Equal(expectedButton ??= buttonSize, buttonSize);
                Assert.Equal(WorkspaceMetrics.TitleBarHeight, bar.Height);

                // The three frame modes decide the decorations and nothing else does.
                foreach ((WindowChromeMode mode, WindowDecorations decorations, bool extend) in new[]
                         {
                             (WindowChromeMode.Custom, WindowDecorations.BorderOnly, true),
                             (WindowChromeMode.NativeCaptionButtons, WindowDecorations.Full, true),
                             (WindowChromeMode.System, WindowDecorations.Full, false)
                         })
                {
                    WindowChrome.Apply(window, mode);
                    Assert.Equal(decorations, window.WindowDecorations);
                    Assert.Equal(extend, window.ExtendClientAreaToDecorationsHint);
                    Assert.Equal(extend ? WindowChrome.TitleBarHeight : -1, window.ExtendClientAreaTitleBarHeightHint);
                }
            }
        }
        finally { window.Close(); }
    });
}
