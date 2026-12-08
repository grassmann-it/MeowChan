using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.PluginHost.Sources;
using MeowChan.Rules;

namespace MeowChan.Desktop;

internal sealed partial class DesktopSessionHost
{
    private readonly object _earlyReadsSync = new();
    private int _earlyLocalReadsStarted;
    private int _rulesReadable;
    private int _rulesLoadFailed;
    private int _chanSourcesEarlyReadable;
    private int _earlyChanSourcesUnreadable;
    private int _earlyPluginsRegistered;
    private string? _earlyRulesLoadError;
    private string? _earlyRulesLoadWarning;
    private string? _earlyRuleTemplatesError;
    private RuleTemplateLoadResult? _earlyRuleTemplatesResult;
    private IReadOnlyList<ProviderDescriptor> _earlyProviders = Array.Empty<ProviderDescriptor>();
    private IReadOnlyList<SourceMediaIntegrityPolicyView> _earlySourcePolicies = Array.Empty<SourceMediaIntegrityPolicyView>();
    private Task _earlyLocalReadsTask = Task.CompletedTask;

    /// <summary>
    /// True once local <c>media_rules.json</c> has been read cleanly (authoritative full rule set with revision)
    /// and the session has not failed or stopped. Never true on a corrupt file.
    /// </summary>
    internal bool RulesReadable => Volatile.Read(ref _rulesReadable) == 1
        && Volatile.Read(ref _rulesLoadFailed) == 0
        && State is DesktopSessionState.Starting or DesktopSessionState.Ready;

    /// <summary>True when reading local <c>media_rules.json</c> failed (corrupt/unreadable without valid backup).</summary>
    internal bool RulesLoadFailed => Volatile.Read(ref _rulesLoadFailed) == 1;

    /// <summary>Non-null load error message when <see cref="RulesLoadFailed"/> is true.</summary>
    internal string? EarlyRulesLoadError => Volatile.Read(ref _earlyRulesLoadError);

    /// <summary>Optional recovery warning when <c>media_rules.json</c> was recovered from backup.</summary>
    internal string? EarlyRulesLoadWarning => Volatile.Read(ref _earlyRulesLoadWarning);

    /// <summary>Non-null load error message when reading <c>rule_templates.json</c> failed.</summary>
    internal string? EarlyRuleTemplatesError => Volatile.Read(ref _earlyRuleTemplatesError);

    /// <summary>True once <c>chan-sources.json</c> was read cleanly during early startup.</summary>
    internal bool ChanSourcesEarlyReadable => Volatile.Read(ref _chanSourcesEarlyReadable) == 1
        && Volatile.Read(ref _earlyChanSourcesUnreadable) == 0
        && State is DesktopSessionState.Starting or DesktopSessionState.Ready;

    /// <summary>True when <c>chan-sources.json</c> exists but could not be parsed; source switches remain locked fail-closed.</summary>
    internal bool EarlyChanSourcesUnreadable => Volatile.Read(ref _earlyChanSourcesUnreadable) == 1
        || (Plugins?.SiteSwitches.IsUnreadable ?? false);

    /// <summary>True once <see cref="OnPluginsRegisteredCore"/> has captured live plugin providers and source policies.</summary>
    internal bool EarlyPluginsRegistered => Volatile.Read(ref _earlyPluginsRegistered) == 1
        && State is DesktopSessionState.Starting or DesktopSessionState.Ready;

    /// <summary>True when live plugin inventory and registration are ready (before or at full session Ready).</summary>
    internal bool IsPluginsLiveReady => EarlyPluginsRegistered
        || (Plugins?.IsLiveInventoryReady ?? false)
        || State == DesktopSessionState.Ready;

    /// <summary>Raised when early rules/templates/chan-sources read state transitions (readable or load failure).</summary>
    internal event Action? RulesReadableChanged;

    /// <summary>Raised when <see cref="OnPluginsRegisteredCore"/> publishes live plugin registration.</summary>
    internal event Action? EarlyPluginsRegisteredChanged;

    // Implements the Paket 1 Commit 1a partial hooks on DesktopSessionHost.
    partial void StartEarlyLocalReads() => StartEarlyLocalReadsCore();
    partial void OnPluginsRegistered() => OnPluginsRegisteredCore();

    internal void StartEarlyLocalReadsForTests() => StartEarlyLocalReadsCore();
    internal void OnPluginsRegisteredForTests() => OnPluginsRegisteredCore();

    internal Task WaitForEarlyLocalReadsAsync() => Volatile.Read(ref _earlyLocalReadsTask);

    /// <summary>
    /// Returns the authoritative full <see cref="MediaRuleSet"/> (including its revision) once loaded,
    /// or <c>null</c> before rules are readable or after a load failure. Never fabricates an empty set on failure.
    /// </summary>
    internal MediaRuleSet? TryGetConfirmedMediaRules()
    {
        if (RulesLoadFailed) return null;
        try
        {
            return _content.Rules.Current;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    internal RuleTemplateLoadResult? TryGetEarlyRuleTemplates() => Volatile.Read(ref _earlyRuleTemplatesResult);

    internal IReadOnlyList<ProviderDescriptor> GetEarlyOrLiveProviderDescriptors()
    {
        IReadOnlyList<ProviderDescriptor> live = Projection.Providers;
        if (live.Count > 0 || State == DesktopSessionState.Ready) return live;
        return Volatile.Read(ref _earlyProviders);
    }

    private void StartEarlyLocalReadsCore()
    {
        if (Interlocked.Exchange(ref _earlyLocalReadsStarted, 1) != 0) return;
        CancellationToken token = _startupCancellation.Token;
        if (token.IsCancellationRequested || _disposed || State is not (DesktopSessionState.Starting or DesktopSessionState.Ready))
            return;

        StartupTimingRegistry.Current?.MarkNamed("early-local-reads-started");
        Task rulesTask = Task.Run(() => LoadEarlyMediaRulesAsync(token), token);
        Task templatesTask = Task.Run(() => LoadEarlyRuleTemplatesAsync(token), token);
        Task chanSourcesTask = Task.Run(() => LoadEarlyChanSourcesAsync(token), token);
        Task combined = Task.WhenAll(rulesTask, templatesTask, chanSourcesTask);
        Volatile.Write(ref _earlyLocalReadsTask, combined);
    }

    private async Task LoadEarlyMediaRulesAsync(CancellationToken token)
    {
        using var span = Startup?.Measure("early-rules-read");
        try
        {
            token.ThrowIfCancellationRequested();
            MediaRuleLoadResult loaded = await _content.Rules.LoadAsync(token).ConfigureAwait(false);
            lock (_lifecycle)
            {
                if (_state is not (DesktopSessionState.Starting or DesktopSessionState.Ready)) return;
                Volatile.Write(ref _earlyRulesLoadWarning, loaded.Warning);
                Volatile.Write(ref _earlyRulesLoadError, null);
                Volatile.Write(ref _rulesLoadFailed, 0);
                Volatile.Write(ref _rulesReadable, 1);
            }
            Startup?.Mark("rules-readable");
            StartupTimingRegistry.Current?.MarkNamed("rules-readable");
            NotifyObservers(RulesReadableChanged, "Rules readable observer failed.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Shutdown won before the early read finished; leave unreadable without error.
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or ArgumentException)
        {
            _logger.Warning(error, "Early read of media_rules.json failed.");
            lock (_lifecycle)
            {
                Volatile.Write(ref _earlyRulesLoadError, error.Message);
                Volatile.Write(ref _rulesReadable, 0);
                Volatile.Write(ref _rulesLoadFailed, 1);
            }
            NotifyObservers(RulesReadableChanged, "Rules readable observer failed.");
        }
    }

    private async Task LoadEarlyRuleTemplatesAsync(CancellationToken token)
    {
        using var span = Startup?.Measure("early-rule-templates-read");
        try
        {
            token.ThrowIfCancellationRequested();
            RuleTemplateStore store = GetOrCreateRuleTemplateStore();
            RuleTemplateLoadResult loaded = await store.LoadAsync(token).ConfigureAwait(false);
            lock (_lifecycle)
            {
                if (_state is not (DesktopSessionState.Starting or DesktopSessionState.Ready)) return;
                Volatile.Write(ref _earlyRuleTemplatesError, null);
                Volatile.Write(ref _earlyRuleTemplatesResult, loaded);
            }
            NotifyObservers(RulesReadableChanged, "Rule templates early observer failed.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is InvalidDataException or IOException or UnauthorizedAccessException
            or System.Text.Json.JsonException or ArgumentException)
        {
            _logger.Warning(error, "Early read of rule_templates.json failed.");
            lock (_lifecycle)
            {
                Volatile.Write(ref _earlyRuleTemplatesResult, null);
                Volatile.Write(ref _earlyRuleTemplatesError, error.Message);
            }
            NotifyObservers(RulesReadableChanged, "Rule templates early observer failed.");
        }
    }

    private Task LoadEarlyChanSourcesAsync(CancellationToken token)
    {
        using var span = Startup?.Measure("early-chan-sources-read");
        try
        {
            token.ThrowIfCancellationRequested();
            if (Plugins?.SiteSwitches is not { } switches) return Task.CompletedTask;
            // Read-only preload: parses chan-sources.json without ever writing defaults or mutating state.
            _ = switches.UsesBundledDefaults;
            bool unreadable = switches.IsUnreadable;
            lock (_lifecycle)
            {
                if (_state is not (DesktopSessionState.Starting or DesktopSessionState.Ready)) return Task.CompletedTask;
                Volatile.Write(ref _earlyChanSourcesUnreadable, unreadable ? 1 : 0);
                Volatile.Write(ref _chanSourcesEarlyReadable, unreadable ? 0 : 1);
            }
            Startup?.Mark("chan-sources-readable");
            if (!unreadable) StartupTimingRegistry.Current?.MarkNamed("chan-sources-readable");
            NotifyObservers(RulesReadableChanged, "Chan sources early observer failed.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            _logger.Warning(error, "Early read of chan-sources.json failed.");
            lock (_lifecycle)
            {
                Volatile.Write(ref _earlyChanSourcesUnreadable, 1);
                Volatile.Write(ref _chanSourcesEarlyReadable, 0);
            }
            NotifyObservers(RulesReadableChanged, "Chan sources early observer failed.");
        }
        return Task.CompletedTask;
    }

    private void OnPluginsRegisteredCore()
    {
        ProviderDescriptor[] providers = _registry.GetProviderDescriptors().Select(provider => provider with
        {
            SupportedHosts = Array.AsReadOnly(provider.SupportedHosts.ToArray())
        }).ToArray();
        IReadOnlyList<SourceMediaIntegrityPolicyView> policies = CaptureSourceMediaIntegrityPolicies();

        bool published = false;
        lock (_lifecycle)
        {
            if (_state is DesktopSessionState.Starting or DesktopSessionState.Ready)
            {
                Volatile.Write(ref _earlyProviders, Array.AsReadOnly(providers));
                Volatile.Write(ref _earlySourcePolicies, policies);
                Volatile.Write(ref _earlyPluginsRegistered, 1);
                published = true;
            }
        }
        if (!published) return;
        NotifyObservers(EarlyPluginsRegisteredChanged, "Early plugins registered observer failed.");
    }

    private void NotifyObservers(Action? handlers, string failureMessage)
    {
        foreach (Delegate observer in handlers?.GetInvocationList() ?? Array.Empty<Delegate>())
        {
            try { ((Action)observer)(); }
            catch (Exception error) { _logger.Debug(error, failureMessage); }
        }
    }
}
