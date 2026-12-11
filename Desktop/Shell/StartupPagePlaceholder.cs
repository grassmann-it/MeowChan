using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Rendering.Composition;
using Avalonia.Threading;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

/// <summary>
/// Lightweight page shell for startup and the first Settings visit.
/// Startup service placeholders expose a Status action and Booru offers a non-submitting search draft.
/// </summary>
internal sealed class StartupPagePlaceholder : UserControl, IStartupCapabilityObserver, IDisposable
{
    private readonly WorkspaceEmptyState _state;
    private TextBlock Phase => _state.Sentence!;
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

        Name = "StartupPagePlaceholder_" + page;
        AutomationProperties.SetAutomationId(this, Name);

        _statusButton = new Button
        {
            Name = "StartupPlaceholderStatusButton",
            Classes = { "primary" }
        };
        AutomationProperties.SetAutomationId(_statusButton, _statusButton.Name);
        _statusButton.Click += (_, _) => openStatus();
        _state = WorkspaceEmptyState.Create("StartupPlaceholderState", string.Empty, _statusButton,
            sentenceName: "StartupPlaceholderPhase", iconRole: "clock");
        _state.Classes.Add("workspace-empty-icon-state");
        _state.DeferMascot = true;
        AutomationProperties.SetLiveSetting(Phase, AutomationLiveSetting.Polite);

        if (page == MainWindow.WorkspacePage.Booru)
        {
            _booruDraftInput = new TextBox
            {
                Name = "StartupPlaceholderSearchDraft",
                MinWidth = 0
            };
            AutomationProperties.SetAutomationId(_booruDraftInput, "StartupPlaceholderSearchDraft");
            _booruSearchButton = new Button
            {
                Name = "StartupPlaceholderSearchButton",
                IsEnabled = false
            };
            AutomationProperties.SetAutomationId(_booruSearchButton, "StartupPlaceholderSearchButton");
            ToolTip.SetShowOnDisabled(_booruSearchButton, true);

            Grid draftRow = new()
            {
                ColumnDefinitions = new ColumnDefinitions("*,Auto"),
                ColumnSpacing = WorkspaceMetrics.Space8,
                Children = { _booruDraftInput, _booruSearchButton }
            };
            Grid.SetColumn(_booruSearchButton, 1);
            _state.Children.Insert(_state.Children.IndexOf(_statusButton), draftRow);
        }

        Border root = new()
        {
            Name = "StartupPlaceholderRoot",
            Child = _state
        };
        root.Bind(Decorator.PaddingProperty, new DynamicResourceExtension("Workspace.Inset.Page"));
        NameScope names = new();
        NameScope.SetNameScope(this, names);
        names.Register(Phase.Name!, Phase);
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
            if (!Phase.IsEffectivelyVisible || !Phase.IsArrangeValid || Phase.Bounds is not { Width: > 0, Height: > 0 }) return;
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
            : PhaseText(_capabilities);
        Phase.Text = phaseText;
        _state.IsError = _capabilities.RecoveryFailed && Page != MainWindow.WorkspacePage.Settings;
        ApplyStatusButtonText(_statusButton);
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

    internal static void ApplyStatusButtonText(Button button)
    {
        string label = Texts.T("startup.shell.openStatus");
        button.Content = label;
        CommandBindings.EnsureIconBeforeText(button, "activity");
        AutomationProperties.SetName(button, label);
    }

    internal static string PhaseText(StartupCapabilities capabilities) =>
        Texts.T("startup.shell.preparing", Texts.T(PhaseKey(capabilities)));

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
