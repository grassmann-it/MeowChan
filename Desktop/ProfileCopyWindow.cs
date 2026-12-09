using System;
using System.Collections.Generic;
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
    private const double MascotSize = 72;
    private const double ProgressBarHeight = 6;

    private readonly bool _isSplash;
    private readonly Func<string, Task> _openLink;
    private readonly Random _random;
    private readonly DateOnly _today;
    private readonly string _version;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false, Classes = { "workspace-meta" } };
    private readonly TextBlock _linkError = new();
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
    private readonly Image? _mascot;
    private readonly TextBlock? _versionText;
    private readonly TextBlock? _taglineText;
    private readonly StackPanel? _releaseHighlights;
    private readonly Button? _supportLink;
    private readonly Button? _reportBugLink;
    private IReadOnlyList<string> _releaseHighlightKeys = [];
    private CancellationTokenSource? _running;
    private string? _startupMascotMode;
    private string? _phaseKey;
    private string? _taglineId;
    private long _phaseGeneration;
    private bool _handingOff;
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
            _mascot = new Image
            {
                Name = "SplashMascot",
                Width = MascotSize,
                Height = MascotSize,
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, WorkspaceMetrics.Space16, 0),
                IsHitTestVisible = false
            };
            AutomationProperties.SetAutomationId(_mascot, "SplashMascot");
            AutomationProperties.SetAccessibilityView(_mascot, AccessibilityView.Raw);

            TextBlock wordmark = new()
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
            wordmark[!TextBlock.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Display");
            AutomationProperties.SetAutomationId(wordmark, "SplashAppName");
            AutomationProperties.SetName(wordmark, "MeowChan");
            AutomationProperties.SetHeadingLevel(wordmark, 1);

            _versionText = new TextBlock
            {
                Name = "SplashVersion",
                Classes = { "workspace-meta", "tnum" },
                TextWrapping = TextWrapping.NoWrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetAutomationId(_versionText, "SplashVersion");

            WrapPanel nameAndVersion = new()
            {
                ItemSpacing = WorkspaceMetrics.Space12,
                Children = { wordmark, _versionText }
            };

            _taglineText = new TextBlock
            {
                Name = "SplashTagline",
                Classes = { "workspace-meta" },
                FontStyle = FontStyle.Italic,
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.None
            };
            AutomationProperties.SetAutomationId(_taglineText, "SplashTagline");

            StackPanel identity = new()
            {
                VerticalAlignment = VerticalAlignment.Center,
                Spacing = WorkspaceMetrics.Space4,
                Children = { nameAndVersion, _taglineText }
            };

            Grid hero = new()
            {
                ColumnDefinitions = new ColumnDefinitions("Auto,*"),
                MinHeight = MascotSize,
                Children = { _mascot, identity }
            };
            Grid.SetColumn(identity, 1);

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

            _releaseHighlights = new StackPanel
            {
                Name = "SplashReleaseHighlights",
                Spacing = WorkspaceMetrics.Space4,
                IsVisible = false
            };
            AutomationProperties.SetAutomationId(_releaseHighlights, "SplashReleaseHighlights");

            _supportLink = BuildSplashLink("SplashSupportLink", AboutWindow.DonationUrl);
            _reportBugLink = BuildSplashLink("SplashReportBugLink", AboutWindow.ReportIssueUrl);
            WrapPanel links = new()
            {
                ItemSpacing = WorkspaceMetrics.Space16,
                Children = { _supportLink, _reportBugLink }
            };

            StackPanel splashBody = new()
            {
                Spacing = WorkspaceMetrics.Space12,
                Children = { hero, progressCard, _releaseHighlights }
            };

            AutomationProperties.SetAutomationId(_linkError, "SplashLinkError");
            Grid dialogFrame = DialogFrame.Build(null, DialogFrame.Body(splashBody), DialogFooter.Build(_cancel, status: links),
                errorStrip: DialogFrame.ErrorStrip(_linkError, maxHeight: null));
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
        if (_mascot != null) ThemeLogo.Follow(_mascot, ApplyMascot, owner: this);
        DialogEscape.Attach(this);
        RefreshLocalizedTexts();
        Texts.Changed += OnTextsChanged;
        Opened += async (_, _) =>
        {
            if (_closed) return;
            if (_isSplash) ApplyMascot(ActualThemeVariant);
            if (_cancel.IsEnabled) _cancel.Focus();
            if (_releaseHighlights != null) await LoadReleaseHighlightsAsync();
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
        ApplyMascot(ActualThemeVariant);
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

    private void ApplyMascot(ThemeVariant? variant)
    {
        if (_mascot == null) return;
        string effectiveMode = _startupMascotMode ?? MascotStore.Mode;
        _mascot.Source = effectiveMode switch
        {
            Config.MascotModeHidden => null,
            Config.MascotModeCustom => ThemeLogo.BitmapFor(variant),
            _ => ThemeLogo.BuiltInBitmapFor(variant)
        };
        _mascot.IsVisible = _mascot.Source != null;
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
        RefreshReleaseHighlights();
        if (!string.IsNullOrEmpty(_linkError.Text)) _linkError.Text = Texts.T("reader.link.failed");
        if (_supportLink != null) LocalizeSplashLink(_supportLink, "startup.splash.support");
        if (_reportBugLink != null) LocalizeSplashLink(_reportBugLink, "startup.splash.reportBug");
    }

    private async Task LoadReleaseHighlightsAsync()
    {
        // The splash and profile startup can proceed while the bundled notes are read.
        try
        {
            IReadOnlyList<string> keys = await Task.Run(StartupSplashPresentation.ReadReleaseHighlightKeys);
            if (_closed) return;
            _releaseHighlightKeys = keys;
            RefreshReleaseHighlights();
        }
        catch (IOException error) { Log.Warning(error, "Could not read the bundled startup release highlights."); }
    }

    private void RefreshReleaseHighlights()
    {
        if (_releaseHighlights == null || _releaseHighlightKeys.Count == 0) return;
        TextBlock heading = new()
        {
            Text = Texts.T("startup.splash.whatsNew", StartupSplashPresentation.HighlightVersion),
            Classes = { "workspace-meta" },
            FontWeight = FontWeight.SemiBold
        };
        AutomationProperties.SetHeadingLevel(heading, 2);
        _releaseHighlights.Children.Clear();
        _releaseHighlights.Children.Add(heading);
        foreach (string key in _releaseHighlightKeys)
            _releaseHighlights.Children.Add(new TextBlock
            {
                Text = "• " + Texts.T(key), Classes = { "workspace-meta" }, TextWrapping = TextWrapping.Wrap
            });
        _releaseHighlights.IsVisible = true;
    }

    private Button BuildSplashLink(string name, string url)
    {
        Button link = new()
        {
            Name = name,
            Classes = { "link" },
            Tag = url,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0, 2),
            MinHeight = 0
        };
        link[!Button.FontSizeProperty] = new DynamicResourceExtension("Workspace.Text.Meta");
        AutomationProperties.SetAutomationId(link, name);
        ToolTip.SetTip(link, url);
        AutomationProperties.SetHelpText(link, url);
        bool opening = false;
        link.Click += async (_, _) =>
        {
            if (_closed || opening) return;
            opening = true;
            _linkError.Text = null;
            try { await _openLink(url); }
            catch (Exception error)
            {
                Log.Warning(error, "Could not open startup link {Url}.", url);
                if (!_closed) _linkError.Text = Texts.T("reader.link.failed");
            }
            finally { opening = false; }
        };
        return link;
    }

    private static void LocalizeSplashLink(Button link, string key)
    {
        string label = Texts.T(key);
        link.Content = label;
        AutomationProperties.SetName(link, label);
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
