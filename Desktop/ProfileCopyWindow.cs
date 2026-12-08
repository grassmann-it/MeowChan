using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.Styling;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;
using Serilog;

namespace MeowChan.Desktop;

internal sealed class ProfileCopyWindow : Window
{
    internal const double SplashWidth = 520;
    internal const double SplashHeight = 376;
    private const double PrimaryLogoSize = 72;
    private const double CompanionLogoSize = 44;
    private const double ProgressBarHeight = 6;

    private readonly bool _isSplash;
    private readonly Func<string, Task> _openLink;
    private readonly Random _random;
    private readonly DateOnly _today;
    private readonly string _version;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false, Classes = { "workspace-meta" } };
    private readonly Button _cancel = new() { Content = Texts.T("action.cancel") };
    private readonly ProgressBar _progress = new()
    {
        Name = "SplashProgressBar",
        IsIndeterminate = true,
        Minimum = 0,
        Maximum = 1,
        Height = ProgressBarHeight,
        MinHeight = ProgressBarHeight,
        CornerRadius = new CornerRadius(ProgressBarHeight / 2)
    };
    private readonly Image? _logo;
    private readonly Image? _companionCat;
    private readonly TextBlock? _versionText;
    private readonly TrimTipTextBlock? _taglineText;
    private readonly TrimTipTextBlock? _hintText;
    private readonly Button? _supportLink;
    private CancellationTokenSource? _running;
    private string? _startupMascotMode;
    private string? _phaseKey;
    private string? _taglineId;
    private string? _hintKey;
    private long _phaseGeneration;
    private bool _handingOff;
    private bool _openingSupportLink;
    private bool _closed;

    internal ProfileCopyWindow(string title, bool modal = false)
        : this(title, modal, openLink: null, random: null, today: null, version: null, mascotMode: null) { }

    internal ProfileCopyWindow(string title, bool modal, Func<string, Task>? openLink,
        Random? random = null, DateOnly? today = null, string? version = null, string? mascotMode = null)
    {
        _isSplash = !modal;
        _openLink = openLink ?? ExternalLauncher.OpenAsync;
        _random = random ?? Random.Shared;
        _today = today ?? DateOnly.FromDateTime(DateTime.Today);
        _version = string.IsNullOrWhiteSpace(version) ? StartupSplashPresentation.AppVersion() : version.Trim();
        _startupMascotMode = mascotMode is null ? null : Config.NormalizeMascotMode(mascotMode);

        Title = title;
        ThemeLogo.Follow(this);
        this[!BackgroundProperty] = new DynamicResourceExtension("Workspace.Background");
        this[!ForegroundProperty] = new DynamicResourceExtension("Workspace.Text");
        this[!TransparencyBackgroundFallbackProperty] = new DynamicResourceExtension("Workspace.Background");

        if (_isSplash)
        {
            DialogWindow.Configure(this, DialogSize.S, modal: false, heightToContent: false, maximize: false);
            Width = SplashWidth;
            Height = SplashHeight;
            MinWidth = SplashWidth;
            MinHeight = SplashHeight;
            MaxWidth = SplashWidth;
            MaxHeight = SplashHeight;
            CanResize = false;
            CanMaximize = false;
            ShowInTaskbar = true;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        else
        {
            DialogWindow.Configure(this, DialogSize.S, modal: true, heightToContent: true);
            ShowInTaskbar = false;
        }

        AutomationProperties.SetAutomationId(_cancel, "ProfileCopyCancel");
        AutomationProperties.SetAutomationId(_status, "ProfileCopyStatus");
        AutomationProperties.SetAutomationId(_details, "ProfileCopyDetails");
        AutomationProperties.SetAutomationId(_progress, "SplashProgressBar");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLiveSetting(_details, AutomationLiveSetting.Off);
        AutomationProperties.SetLabeledBy(_progress, _status);
        _phaseKey = "profile.state.checking";
        _status.Text = Texts.T(_phaseKey);

        Control framedContent;
        if (_isSplash)
        {
            _logo = new Image
            {
                Name = "SplashLogo",
                Width = PrimaryLogoSize,
                Height = PrimaryLogoSize,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false
            };
            AutomationProperties.SetAutomationId(_logo, "SplashLogo");
            AutomationProperties.SetAccessibilityView(_logo, AccessibilityView.Raw);

            _companionCat = new Image
            {
                Name = "SplashCompanionCat",
                Width = CompanionLogoSize,
                Height = CompanionLogoSize,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Bottom,
                Opacity = 0.92,
                IsHitTestVisible = false
            };
            AutomationProperties.SetAutomationId(_companionCat, "SplashCompanionCat");
            AutomationProperties.SetAccessibilityView(_companionCat, AccessibilityView.Raw);

            StackPanel logoCluster = new()
            {
                Name = "SplashLogoCluster",
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center,
                Children = { _logo, _companionCat }
            };
            AutomationProperties.SetAccessibilityView(logoCluster, AccessibilityView.Raw);

            TextBlock appName = new()
            {
                Name = "SplashAppName",
                FontWeight = FontWeight.SemiBold,
                TextWrapping = TextWrapping.NoWrap,
                Inlines = new InlineCollection
                {
                    new Run("Meow") { [!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.Text") },
                    new Run("Chan") { [!TextElement.ForegroundProperty] = new DynamicResourceExtension("Workspace.Accent") }
                }
            };
            appName[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Display");
            AutomationProperties.SetAutomationId(appName, "SplashAppName");
            AutomationProperties.SetName(appName, "MeowChan");
            AutomationProperties.SetHeadingLevel(appName, 1);

            _versionText = new TextBlock
            {
                Name = "SplashVersion",
                Classes = { "workspace-meta", "tnum" },
                TextWrapping = TextWrapping.NoWrap
            };
            AutomationProperties.SetAutomationId(_versionText, "SplashVersion");

            StackPanel identity = new()
            {
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = WorkspaceMetrics.Space4,
                Children = { appName, _versionText }
            };

            Grid hero = new()
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                ColumnSpacing = WorkspaceMetrics.Space16,
                Children = { logoCluster, identity }
            };
            Grid.SetColumn(identity, 1);

            _taglineText = new TrimTipTextBlock
            {
                Name = "SplashTagline",
                Classes = { "workspace-meta" },
                FontStyle = FontStyle.Italic
            };
            AutomationProperties.SetAutomationId(_taglineText, "SplashTagline");

            Border progressCard = new()
            {
                Name = "SplashProgressCard",
                Classes = { "dialog-section-card" },
                Child = new StackPanel
                {
                    Spacing = WorkspaceMetrics.Space8,
                    Children = { _status, _details, _progress }
                }
            };

            _hintText = new TrimTipTextBlock
            {
                Name = "SplashHint",
                Classes = { "workspace-meta" }
            };
            AutomationProperties.SetAutomationId(_hintText, "SplashHint");

            _supportLink = new Button
            {
                Name = "SplashSupportLink",
                Classes = { "link" },
                Tag = AboutWindow.DonationUrl,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Center,
                Padding = new Thickness(0, 2),
                MinHeight = 0
            };
            _supportLink[!Button.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Meta");
            AutomationProperties.SetAutomationId(_supportLink, "SplashSupportLink");
            ToolTip.SetTip(_supportLink, AboutWindow.DonationUrl);
            AutomationProperties.SetHelpText(_supportLink, AboutWindow.DonationUrl);
            _supportLink.Click += OnSupportLinkClick;

            StackPanel splashBody = new()
            {
                Spacing = WorkspaceMetrics.Space12,
                Children = { hero, _taglineText, progressCard, _hintText }
            };

            Grid dialogFrame = DialogFrame.Build(null, DialogFrame.Body(splashBody), DialogFooter.Build(_cancel, status: _supportLink));
            framedContent = new Border
            {
                Name = "SplashAccentFrame",
                BorderThickness = new Thickness(0, 2, 0, 0),
                [!Border.BorderBrushProperty] = new DynamicResourceExtension("Workspace.Accent"),
                Child = dialogFrame
            };
        }
        else
        {
            StackPanel body = new()
            {
                Spacing = WorkspaceMetrics.Space8,
                Children = { _status, _details, _progress }
            };
            // Without a header the frame already leaves one inset below the title bar: a body margin of its own doubled it to 32.
            framedContent = DialogFrame.Build(null, DialogFrame.Body(body), DialogFooter.Build(_cancel));
        }

        DialogWindow.Frame(this, framedContent, modal);
        if (_logo != null) ThemeLogo.Follow(_logo, ApplyLogos, owner: this);
        DialogEscape.Attach(this);
        RefreshLocalizedTexts();
        Texts.Changed += OnTextsChanged;
        Opened += (_, _) =>
        {
            if (_closed) return;
            if (_isSplash) ApplyLogos(ActualThemeVariant);
            if (_cancel.IsEnabled) _cancel.Focus();
        };
        _cancel.Click += (_, _) => Close();
        Closed += (_, _) =>
        {
            _closed = true;
            Texts.Changed -= OnTextsChanged;
        };
        Closing += (_, args) =>
        {
            if (_handingOff)
            {
                args.Cancel = true;
                return;
            }
            if (_running is null) return;
            args.Cancel = true;
            if (_running.IsCancellationRequested) return;
            _phaseKey = "archive.cleanup.status.canceling";
            _status.Text = Texts.T(_phaseKey);
            _details.IsVisible = false;
            _cancel.IsEnabled = false;
            _running.Cancel();
        };
    }

    internal void SetMascotMode(string? mascotMode)
    {
        if (!_isSplash) return;
        _startupMascotMode = mascotMode is null ? null : Config.NormalizeMascotMode(mascotMode);
        ApplyLogos(ActualThemeVariant);
    }

    internal void SetCheckingTitle(string title)
    {
        _phaseKey = "profile.state.checking";
        SetTitleAndStatus(title, Texts.T(_phaseKey), showDetails: false);
        SetProgress(null);
    }

    internal void SetCopyTitle(string title, string status)
    {
        _phaseKey = null;
        SetTitleAndStatus(title, status, showDetails: true);
        SetProgress(null);
    }

    internal void SetStartupPhase(string key, double? progress = null)
    {
        _phaseKey = key;
        SetTitleAndStatus(Title ?? string.Empty, Texts.T(key), showDetails: false);
        SetProgress(progress);
    }

    internal void SetProgress(double? fraction)
    {
        if (_handingOff) return;
        double? normalized = StartupSplashPresentation.NormalizeProgress(fraction);
        if (normalized is { } value)
        {
            _progress.IsIndeterminate = false;
            _progress.Minimum = 0;
            _progress.Maximum = 1;
            _progress.Value = value;
        }
        else
        {
            _progress.IsIndeterminate = true;
        }
    }

    internal IDisposable ObserveStartup(DesktopStartup startup)
    {
        ArgumentNullException.ThrowIfNull(startup);
        long generation = Interlocked.Increment(ref _phaseGeneration);
        PhaseObserverGate gate = new();
        void OnPhaseChanged(StartupProgressPhase phase)
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (gate.Disposed || _closed || _handingOff || Volatile.Read(ref _phaseGeneration) != generation) return;
                SetStartupPhase(phase.Key, phase.Progress);
            });
        }
        startup.PhaseChanged += OnPhaseChanged;
        return new StartupPhaseSubscription(startup, OnPhaseChanged, gate);
    }

    internal void BeginShellHandoff()
    {
        Interlocked.Increment(ref _phaseGeneration);
        _handingOff = true;
        _cancel.IsEnabled = false;
        _phaseKey = "profile.startup.building";
        SetTitleAndStatus(Title ?? string.Empty, Texts.T(_phaseKey), showDetails: false);
        _progress.IsIndeterminate = true;
        _progress.Height = ProgressBarHeight;
        _progress.MinHeight = 0;
        _progress.Template = ShellProgressTemplate;
    }

    internal void FinishStartup()
    {
        _handingOff = false;
        Close();
    }

    private void ApplyLogos(ThemeVariant? variant)
    {
        if (!_isSplash || _logo == null || _companionCat == null) return;
        bool hiddenByStartup = string.Equals(_startupMascotMode, Config.MascotModeHidden, StringComparison.Ordinal);
        _logo.Source = hiddenByStartup ? ThemeLogo.BuiltInBitmapFor(variant) : ThemeLogo.BitmapFor(variant);
        _logo.IsVisible = true;

        string effectiveMode = _startupMascotMode ?? MascotStore.Mode;
        bool showCompanion = StartupSplashPresentation.ShowsCompanionCat(effectiveMode, MascotStore.HasOwnMascot);
        _companionCat.IsVisible = showCompanion;
        _companionCat.Source = showCompanion
            ? ThemeLogo.BuiltInBitmapFor(StartupSplashPresentation.ComplementaryBuiltInVariant(variant))
            : null;
    }

    private void OnTextsChanged(object? sender, EventArgs e)
    {
        if (_closed) return;
        if (Dispatcher.UIThread.CheckAccess()) RefreshLocalizedTexts();
        else Dispatcher.UIThread.Post(() => { if (!_closed) RefreshLocalizedTexts(); });
    }

    private void RefreshLocalizedTexts()
    {
        string cancelLabel = Texts.T("action.cancel");
        _cancel.Content = cancelLabel;
        AutomationProperties.SetName(_cancel, cancelLabel);
        if (_phaseKey != null) _status.Text = Texts.T(_phaseKey);
        if (!_isSplash) return;

        if (_versionText != null) _versionText.Text = Texts.T("shell.version", _version);
        if (_taglineText != null)
        {
            TaglineEntry? picked = StartupSplashPresentation.PickTagline(TaglineCatalog.Available(), _today, _random, _taglineId);
            _taglineId = picked?.Id;
            string tagline = picked?.Text ?? Texts.T(BuiltInTaglineProvider.KeyFor(TaglineCatalog.DefaultId));
            _taglineText.Text = tagline;
            _taglineText.IsVisible = !string.IsNullOrWhiteSpace(tagline);
        }
        if (_hintText != null)
        {
            _hintKey ??= StartupSplashPresentation.PickHintKey(_random);
            string hint = Texts.T(_hintKey);
            _hintText.Text = hint;
            _hintText.IsVisible = !string.IsNullOrWhiteSpace(hint);
        }
        if (_supportLink != null)
        {
            string supportLabel = Texts.T("startup.splash.support");
            _supportLink.Content = supportLabel;
            AutomationProperties.SetName(_supportLink, supportLabel);
        }
    }

    private async void OnSupportLinkClick(object? sender, RoutedEventArgs e)
    {
        if (_closed || _openingSupportLink) return;
        _openingSupportLink = true;
        try { await _openLink(AboutWindow.DonationUrl); }
        catch (Exception error)
        {
            Log.Warning(error, "Could not open startup support link.");
        }
        finally { _openingSupportLink = false; }
    }

    // The usual progress template ticks on the UI thread, which is also needed to build the shell's XAML.
    private static readonly FuncControlTemplate<ProgressBar> ShellProgressTemplate = new((_, scope) =>
    {
        Border indicator = new()
        {
            Name = "PART_Indicator",
            HorizontalAlignment = HorizontalAlignment.Left,
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension(WorkspaceTokens.RadiusBadge),
            [!Border.BackgroundProperty] = new TemplateBinding(ProgressBar.ForegroundProperty)
        };
        scope.Register(indicator.Name, indicator);
        Border track = new()
        {
            ClipToBounds = true,
            [!Border.CornerRadiusProperty] = new DynamicResourceExtension(WorkspaceTokens.RadiusBadge),
            [!Border.BackgroundProperty] = new TemplateBinding(ProgressBar.BackgroundProperty),
            Child = indicator
        };

        void Animate()
        {
            double width = track.Bounds.Width;
            if (width <= 0) return;
            indicator.Width = width / 3;
            if (ElementComposition.GetElementVisual(indicator) is not { } visual) return;
            if (MotionPolicy.DecorationsOff || TopLevel.GetTopLevel(track)?.Classes.Contains(MotionPolicy.OffClass) == true)
            {
                visual.StopAnimation("Translation");
                visual.Translation = new Vector3D(width / 3, 0, 0);
                return;
            }
            var sweep = visual.Compositor.CreateVector3DKeyFrameAnimation();
            sweep.Target = "Translation";
            sweep.Duration = TimeSpan.FromMilliseconds(850);
            sweep.IterationBehavior = AnimationIterationBehavior.Forever;
            sweep.InsertKeyFrame(0f, new Vector3D(-indicator.Width, 0, 0));
            sweep.InsertKeyFrame(1f, new Vector3D(width, 0, 0));
            visual.StartAnimation("Translation", sweep);
        }

        track.SizeChanged += (_, _) => Animate();
        indicator.Loaded += (_, _) => Animate();
        return track;
    });

    private void SetTitleAndStatus(string title, string status, bool showDetails)
    {
        Title = title;
        _status.Text = status;
        _details.IsVisible = showDetails;
        string cancelLabel = Texts.T("action.cancel");
        _cancel.Content = cancelLabel;
        AutomationProperties.SetName(_cancel, cancelLabel);
    }

    internal async Task<T> RunAsync<T>(Func<Action<string, long>, CancellationToken, T> work, Func<T, ValueTask>? discardOnCancellation = null)
    {
        using CancellationTokenSource cancel = new();
        _running = cancel;
        try
        {
            T result = await Task.Run(() =>
            {
                Stopwatch refresh = Stopwatch.StartNew();
                void Report(string path, long bytes)
                {
                    if (refresh.ElapsedMilliseconds < 100) return;
                    refresh.Restart();
                    string status = FormatProgressStatus(path, bytes);
                    Dispatcher.UIThread.Post(() =>
                    {
                        if (_running != cancel || cancel.IsCancellationRequested || _handingOff) return;
                        if (_details.IsVisible) _details.Text = status;
                        else if (_phaseKey is null or "profile.state.checking") _status.Text = status;
                    });
                }
                return work(Report, cancel.Token);
            });
            if (discardOnCancellation is not null && cancel.IsCancellationRequested)
            {
                await discardOnCancellation(result);
                cancel.Token.ThrowIfCancellationRequested();
            }
            return result;
        }
        finally { _running = null; }
    }

    internal static string FormatProgressStatus(string path, long bytes)
    {
        string name = Path.GetFileName(path);
        return bytes <= 0 ? name : name + " · " + SizeText.Format(bytes);
    }

    private sealed class PhaseObserverGate
    {
        internal volatile bool Disposed;
    }

    private sealed class StartupPhaseSubscription(DesktopStartup startup, Action<StartupProgressPhase> handler, PhaseObserverGate gate) : IDisposable
    {
        private DesktopStartup? _startup = startup;

        public void Dispose()
        {
            gate.Disposed = true;
            if (Interlocked.Exchange(ref _startup, null) is { } owner)
                owner.PhaseChanged -= handler;
        }
    }
}
