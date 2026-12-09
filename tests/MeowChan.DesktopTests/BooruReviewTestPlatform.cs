using System.Reflection;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Platform;
using Avalonia.Rendering;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using Semi.Avalonia;
using Semi.Avalonia.ColorPicker;
using Ursa.Themes.Semi;

namespace MeowChan.DesktopTests;

internal static class BooruReviewTestPlatform
{
    internal static IDisposable Enter(bool overlayPopups = true, bool? macOS = null)
    {
        BooruComponentDispatcher.RecordPhase("setting up headless rendering platform");
        PlatformScope scope = new();
        try
        {
            AvaloniaLocator.CurrentMutable.Bind<IAssetLoader>().ToConstant(new StandardAssetLoader());
            SkiaPlatform.Initialize();
            BindTextShaper();
            scope.Initialize(overlayPopups);
            TokenApplication app = TokenApplication.Bind();
            app.RegisterServices();
            Type tooltipService = typeof(ToolTip).Assembly.GetType("Avalonia.Controls.IToolTipService", throwOnError: true)!;
            scope.Tooltips = (IDisposable)AvaloniaLocator.Current.GetRequiredService(tooltipService);
            AvaloniaLocator.CurrentMutable.Bind<IThemeVariantHost>().ToConstant(app);
            AvaloniaLocator.CurrentMutable.Bind<IGlobalStyles>().ToConstant(app);
            app.Styles.Insert(0, new SemiTheme());
            app.Styles.Insert(1, new ColorPickerSemiTheme());
            app.Styles.Insert(2, new UrsaSemiTheme());
            if (macOS is { } model)
            {
                KeyModifiers primary = model ? KeyModifiers.Meta : KeyModifiers.Control;
                AvaloniaLocator.CurrentMutable.Bind<PlatformHotkeyConfiguration>().ToConstant(
                    new PlatformHotkeyConfiguration(primary) { SelectionModifiers = primary });
                ContextClick.MacOSForTests = model;
            }
            BooruComponentDispatcher.RecordPhase("headless rendering platform ready");
            return scope;
        }
        catch (Exception setupError)
        {
            try { scope.Dispose(); }
            catch (Exception cleanupError) { throw new AggregateException(setupError, cleanupError); }
            throw;
        }
    }

    // Bind the production shaper without initializing a second application.
    internal static void BindTextShaper()
    {
        Type shaper = typeof(HarfBuzzApplicationExtensions).Assembly.GetTypes().Single(type => type.Name == "HarfBuzzTextShaper");
        AvaloniaLocator.CurrentMutable.Bind<ITextShaperImpl>().ToConstant((ITextShaperImpl)Activator.CreateInstance(shaper, nonPublic: true)!);
    }

    internal static void Resize(Window window, double width)
    {
        BooruComponentDispatcher.RecordPhase($"resizing {window.GetType().Name} to {width} DIP ({Texts.Language})");
        window.PlatformImpl!.Resize(window.ClientSize.WithWidth(width), WindowResizeReason.User);
        BooruComponentDispatcher.RecordPhase($"running resize jobs at {width} DIP ({Texts.Language})");
        BooruComponentDispatcher.DrainJobs();
        BooruComponentDispatcher.RecordPhase($"laying out {window.GetType().Name} at {width} DIP ({Texts.Language})");
        window.UpdateLayout();
        BooruComponentDispatcher.RecordPhase($"window arranged at {width} DIP ({Texts.Language})");
    }

    internal static MenuItem OpenContentProfiles(Control workbench)
    {
        Button more = SidePanelDesignTests.ById<Button>(workbench, "BooruMore");
        ContextGestures.Click(more);
        return ContentProfiles(Assert.IsType<ContextMenu>(more.ContextMenu));
    }

    internal static MenuItem ContentProfiles(ContextMenu menu) =>
        Assert.Single(menu.Items.OfType<MenuItem>(), item => AutomationProperties.GetAutomationId(item) == "BooruContentProfileQuickSelect");

    internal static MenuItem ProfileChoice(MenuItem profiles, Guid id) =>
        Assert.Single(profiles.Items.OfType<MenuItem>(), item => AutomationProperties.GetAutomationId(item) == "BooruContentProfile:" + id);

    private sealed class PlatformScope : IDisposable
    {
        private const BindingFlags StaticPrivate = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly MethodInfo InitializeHeadless = typeof(AvaloniaHeadlessPlatform).GetMethod("Initialize", StaticPrivate)!;
        private static readonly FieldInfo RenderTimer = typeof(AvaloniaHeadlessPlatform).GetField("s_renderTimer", StaticPrivate)!;
        private static readonly PropertyInfo HeadlessCompositor = typeof(AvaloniaHeadlessPlatform).GetProperty("Compositor", StaticPrivate)!;
        private static readonly PropertyInfo Server = typeof(Compositor).GetProperty("Server", BindingFlags.Instance | BindingFlags.NonPublic)!;
        private static readonly MethodInfo RemoveRenderTask =
            typeof(IRenderLoop).GetMethod("Remove", BindingFlags.Instance | BindingFlags.NonPublic)!;

        private readonly object? _previousTimer = RenderTimer.GetValue(null);
        private readonly object? _previousCompositor = HeadlessCompositor.GetValue(null);
        private readonly bool? _previousMacOS = ContextClick.MacOSForTests;
        private readonly IDisposable _locator = AvaloniaLocator.EnterScope();
        private readonly TestWindows _windows = TestWindows.Enter();
        private IRenderLoop? _loop;
        private object? _server;

        internal IDisposable? Tooltips { get; set; }

        internal void Initialize(bool overlayPopups)
        {
            InitializeHeadless.Invoke(null, [new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false, OverlayPopups = overlayPopups }]);
            _loop = AvaloniaLocator.Current.GetRequiredService<IRenderLoop>();
            _server = Server.GetValue(HeadlessCompositor.GetValue(null));
        }

        public void Dispose()
        {
            BooruComponentDispatcher.RecordPhase("closing headless fixture windows");
            try { _windows.Dispose(); }
            finally
            {
                try
                {
                    if (_loop != null)
                    {
                        // Finish queued render work before removing the server compositor, the
                        // render-loop task that owns the headless dispatcher timer.
                        try
                        {
                            BooruComponentDispatcher.RecordPhase("ticking headless render timer before input drain");
                            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                            BooruComponentDispatcher.RecordPhase("draining headless input jobs");
                            BooruComponentDispatcher.DrainCleanupJobs(DispatcherPriority.Input);
                            BooruComponentDispatcher.RecordPhase("ticking headless render timer before render drain");
                            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                            BooruComponentDispatcher.RecordPhase("draining headless render jobs");
                            BooruComponentDispatcher.DrainCleanupJobs(DispatcherPriority.Render);
                        }
                        finally
                        {
                            BooruComponentDispatcher.RecordPhase("removing headless compositor render task");
                            RemoveRenderTask.Invoke(_loop, [_server]);
                        }
                    }
                }
                finally
                {
                    BooruComponentDispatcher.RecordPhase("restoring headless platform globals and services");
                    ContextClick.MacOSForTests = _previousMacOS;
                    HeadlessCompositor.SetValue(null, _previousCompositor);
                    RenderTimer.SetValue(null, _previousTimer);
                    // This service subscribes to static ToolTip properties.
                    try { Tooltips?.Dispose(); }
                    finally { _locator.Dispose(); }
                }
            }
        }
    }
}
