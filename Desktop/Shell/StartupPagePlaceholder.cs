using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>
/// Lightweight page shell for startup and the first Settings visit.
/// Startup service placeholders expose a Status action and Booru offers a non-submitting search draft.
/// </summary>
internal sealed class StartupPagePlaceholder : UserControl, IStartupCapabilityObserver, IDisposable
{
    private readonly Action _openStatus;
    private readonly TextBlock _title;
    private readonly TextBlock _phase;
    private readonly TextBlock _body;
    private readonly Button _statusButton;
    private readonly TextBox? _booruDraftInput;
    private readonly Button? _booruSearchButton;
    private StartupCapabilities _capabilities;
    private bool _disposed;

    internal MainWindow.WorkspacePage Page { get; }
    internal string SearchDraftText => _booruDraftInput?.Text ?? string.Empty;

    internal StartupPagePlaceholder(MainWindow.WorkspacePage page, StartupCapabilities capabilities, Action openStatus)
    {
        ArgumentNullException.ThrowIfNull(openStatus);
        Page = page;
        _capabilities = capabilities;
        _openStatus = openStatus;

        Name = "StartupPagePlaceholder_" + page;
        AutomationProperties.SetAutomationId(this, Name);

        _title = new TextBlock
        {
            Name = "StartupPlaceholderTitle",
            Classes = { "page-title" }
        };
        _phase = new TextBlock
        {
            Name = "StartupPlaceholderPhase",
            Classes = { "hint" },
            TextWrapping = TextWrapping.Wrap
        };
        _body = new TextBlock
        {
            Name = "StartupPlaceholderBody",
            Classes = { WorkspaceEmptyState.TextClass },
            TextWrapping = TextWrapping.Wrap
        };
        _statusButton = new Button
        {
            Name = "StartupPlaceholderStatusButton",
            HorizontalAlignment = HorizontalAlignment.Center
        };
        AutomationProperties.SetAutomationId(_statusButton, "StartupPlaceholderStatusButton");
        _statusButton.Click += (_, _) => _openStatus();

        StackPanel header = new()
        {
            Classes = { "workspace-page-header" },
            Spacing = 4,
            Children = { _title, _phase }
        };

        StackPanel bodyStack = new()
        {
            Spacing = 12,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = 480,
            Children = { _body }
        };

        if (page == MainWindow.WorkspacePage.Booru)
        {
            _booruDraftInput = new TextBox
            {
                Name = "StartupPlaceholderSearchDraft",
                MinWidth = 240
            };
            AutomationProperties.SetAutomationId(_booruDraftInput, "StartupPlaceholderSearchDraft");
            _booruSearchButton = new Button
            {
                Name = "StartupPlaceholderSearchButton",
                IsEnabled = false
            };
            AutomationProperties.SetAutomationId(_booruSearchButton, "StartupPlaceholderSearchButton");
            ToolTip.SetShowOnDisabled(_booruSearchButton, true);

            StackPanel draftRow = new()
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { _booruDraftInput, _booruSearchButton }
            };
            bodyStack.Children.Add(draftRow);
        }

        Grid layout = new()
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            RowSpacing = 12
        };
        Grid.SetRow(header, 0);
        layout.Children.Add(header);
        if (page != MainWindow.WorkspacePage.Settings)
        {
            bodyStack.Children.Add(_statusButton);
            Grid.SetRow(bodyStack, 1);
            layout.Children.Add(bodyStack);
        }

        Border root = new()
        {
            Name = "StartupPlaceholderRoot",
            Child = layout
        };
        root.Bind(Decorator.PaddingProperty, new DynamicResourceExtension("Workspace.Inset.Page"));
        NameScope names = new();
        NameScope.SetNameScope(this, names);
        names.Register(_title.Name!, _title);
        names.Register(_phase.Name!, _phase);
        names.Register(_body.Name!, _body);
        names.Register(_statusButton.Name!, _statusButton);
        if (_booruDraftInput is { } draft) names.Register(draft.Name!, draft);
        if (_booruSearchButton is { } search) names.Register(search.Name!, search);
        names.Complete();
        Content = root;

        ApplyTexts();
        Texts.Changed += OnLanguageChanged;
    }

    public void UpdateStartupCapabilities(StartupCapabilities capabilities)
    {
        if (_disposed || capabilities == _capabilities) return;
        _capabilities = capabilities;
        ApplyTexts();
    }

    internal async Task WaitForLoadingFrameAsync(Compositor compositor, CancellationToken cancellationToken)
    {
        TaskCompletionSource<Task> queued = new(TaskCreationOptions.RunContinuationsAsynchronously);
        LayoutUpdated += ObserveLayout;
        try
        {
            ObserveLayout(this, EventArgs.Empty);
            Task rendered = await queued.Task.WaitAsync(cancellationToken);
            await rendered.WaitAsync(cancellationToken);
        }
        finally { LayoutUpdated -= ObserveLayout; }

        void ObserveLayout(object? sender, EventArgs args)
        {
            if (!_phase.IsEffectivelyVisible || !_phase.IsArrangeValid || _phase.Bounds is not { Width: > 0, Height: > 0 }) return;
            LayoutUpdated -= ObserveLayout;
            // This pending batch carries the already arranged loading line.
            queued.TrySetResult(compositor.RequestCompositionBatchCommitAsync().Rendered);
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_disposed) return;
        if (Dispatcher.UIThread.CheckAccess()) ApplyTexts();
        else Dispatcher.UIThread.Post(() => { if (!_disposed) ApplyTexts(); });
    }

    private void ApplyTexts()
    {
        string title = Texts.T(TitleKey(Page));
        string phaseText = Page == MainWindow.WorkspacePage.Settings ? Texts.T("startup.shell.settings.loading")
            : Texts.T("startup.shell.preparing", Texts.T(PhaseKey(_capabilities)));
        _title.Text = title;
        _phase.Text = phaseText;
        if (Page != MainWindow.WorkspacePage.Settings)
        {
            _body.Text = Texts.T(BodyKey(Page));
            _statusButton.Content = Texts.T("startup.shell.openStatus");
            AutomationProperties.SetName(_statusButton, Texts.T("startup.shell.openStatus"));
        }
        if (_booruDraftInput != null)
        {
            string watermark = Texts.T("startup.shell.booruDraft.watermark");
            _booruDraftInput.Watermark = watermark;
            AutomationProperties.SetName(_booruDraftInput, watermark);
        }
        if (_booruSearchButton != null)
        {
            string search = Texts.T("startup.shell.booruDraft.searchAction");
            string reason = Texts.T("startup.shell.reason.booruPending");
            _booruSearchButton.Content = search;
            AutomationProperties.SetName(_booruSearchButton, search);
            ToolTip.SetTip(_booruSearchButton, reason);
            AutomationProperties.SetHelpText(_booruSearchButton, reason);
        }
        AutomationProperties.SetName(this, title);
        AutomationProperties.SetHelpText(this, phaseText);
    }

    internal static string TitleKey(MainWindow.WorkspacePage page) => page switch
    {
        MainWindow.WorkspacePage.Media => "nav.media",
        MainWindow.WorkspacePage.Tagging => "nav.tagging",
        MainWindow.WorkspacePage.Booru => "nav.booru",
        MainWindow.WorkspacePage.Rules => "nav.rules",
        MainWindow.WorkspacePage.Sources => "nav.sources",
        MainWindow.WorkspacePage.Status => "nav.status",
        MainWindow.WorkspacePage.Settings => "nav.settings",
        MainWindow.WorkspacePage.Archive => "nav.archive",
        _ => "nav.downloads"
    };

    internal static string BodyKey(MainWindow.WorkspacePage page) => page switch
    {
        MainWindow.WorkspacePage.Media => "startup.shell.placeholder.media",
        MainWindow.WorkspacePage.Tagging => "startup.shell.placeholder.tagging",
        MainWindow.WorkspacePage.Booru => "startup.shell.placeholder.booru",
        MainWindow.WorkspacePage.Rules => "startup.shell.placeholder.rules",
        _ => "startup.shell.placeholder.sources"
    };

    internal static string PhaseKey(StartupCapabilities capabilities)
    {
        if (capabilities.RecoveryFailed) return "startup.shell.phase.recoveryFailed";
        if (!capabilities.CatalogReadable) return "startup.shell.phase.catalog";
        if (!capabilities.PluginsReady) return "startup.shell.phase.plugins";
        return "startup.shell.phase.downloads";
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Texts.Changed -= OnLanguageChanged;
    }
}
