using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Rendering.Composition.Animations;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Motion;

namespace MeowChan.Desktop;

internal sealed class ProfileCopyWindow : Window
{
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, IsVisible = false };
    private readonly Button _cancel = new() { Content = Texts.T("action.cancel") };
    private readonly ProgressBar _progress = new() { IsIndeterminate = true };
    private CancellationTokenSource? _running;
    private bool _handingOff;

    internal ProfileCopyWindow(string title, bool modal = false)
    {
        Title = title;
        ThemeLogo.Follow(this);
        DialogWindow.Configure(this, DialogSize.S, modal, heightToContent: true);
        ShowInTaskbar = !modal;
        if (!modal) WindowStartupLocation = WindowStartupLocation.CenterScreen;
        AutomationProperties.SetAutomationId(_cancel, "ProfileCopyCancel");
        AutomationProperties.SetAutomationId(_status, "ProfileCopyStatus");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetLabeledBy(_progress, _status);
        _status.Text = Texts.T("profile.state.checking");
        StackPanel body = new()
        {
            Spacing = 8,
            Children = { _status, _details, _progress }
        };
        // Without a header the frame already leaves one inset below the title bar: a body margin of its own doubled it to 32.
        DialogWindow.Frame(this, DialogFrame.Build(null, DialogFrame.Body(body), DialogFooter.Build(_cancel)), modal);
        DialogEscape.Attach(this);
        Opened += (_, _) => _cancel.Focus();
        _cancel.Click += (_, _) => Close();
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
            _status.Text = Texts.T("archive.cleanup.status.canceling");
            _details.IsVisible = false;
            _cancel.IsEnabled = false;
            _running.Cancel();
        };
    }

    internal void SetCheckingTitle(string title) => SetTitleAndStatus(title, Texts.T("profile.state.checking"), showDetails: false);

    internal void SetCopyTitle(string title, string status) => SetTitleAndStatus(title, status, showDetails: true);

    internal void SetStartupPhase(string key) => SetTitleAndStatus(Title ?? string.Empty, Texts.T(key), showDetails: false);

    internal void BeginShellHandoff()
    {
        _handingOff = true;
        _cancel.IsEnabled = false;
        SetStartupPhase("profile.startup.building");
        _progress.Height = 4;
        _progress.MinHeight = 0;
        _progress.Template = ShellProgressTemplate;
    }

    internal void FinishStartup()
    {
        _handingOff = false;
        Close();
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
        _cancel.Content = Texts.T("action.cancel");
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
                        if (_running != cancel || cancel.IsCancellationRequested) return;
                        if (_details.IsVisible) _details.Text = status;
                        else _status.Text = status;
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
}
