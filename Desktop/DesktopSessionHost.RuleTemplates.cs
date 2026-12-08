using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MeowChan.Persistence;
using MeowChan.Rules;

namespace MeowChan.Desktop;
internal sealed partial class DesktopSessionHost
{
    private RuleTemplateStore? _ruleTemplates;
    internal Action<ProfileAdmissionToken>? BeforeRuleTemplateAdmittedSaveMutationForTests { get; set; }
    internal Action<ProfileAdmissionToken>? AfterRuleTemplateAdmittedSaveMutationForTests { get; set; }

    private RuleTemplateStore GetOrCreateRuleTemplateStore()
    {
        lock (_earlyReadsSync)
            return _ruleTemplates ??= new(ProfileDirectory, _profileLease);
    }

    /// <summary>
    /// Read-only access to <c>rule_templates.json</c> usable during startup (<c>RulesReadable</c>)
    /// without waiting for <c>Ready</c> or acquiring the mutating command gate.
    /// </summary>
    internal async Task<RuleTemplateLoadResult> LoadRuleTemplatesReadOnlyAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed || State is DesktopSessionState.Stopping or DesktopSessionState.Stopped)
            throw new InvalidOperationException("The desktop session is stopping or stopped.");
        if (State == DesktopSessionState.Starting && Volatile.Read(ref _earlyRuleTemplatesResult) is { } cached)
            return cached;
        RuleTemplateStore store = GetOrCreateRuleTemplateStore();
        RuleTemplateLoadResult loaded = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
        if (State == DesktopSessionState.Starting)
        {
            Volatile.Write(ref _earlyRuleTemplatesError, null);
            Volatile.Write(ref _earlyRuleTemplatesResult, loaded);
        }
        return loaded;
    }

    internal Task<RuleTemplateLoadResult> LoadRuleTemplatesAsync()
        => RunInteractiveAsync(nameof(LoadRuleTemplatesAsync), "profile", () => LoadRuleTemplatesAdmittedCoreAsync(), captureAfter: false);

    private async Task<RuleTemplateLoadResult> LoadRuleTemplatesAdmittedCoreAsync()
    {
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            RuleTemplateStore store = GetOrCreateRuleTemplateStore();
            return await store.LoadAsync().ConfigureAwait(false);
        }
        finally { _commands.Release(); }
    }
    internal Task<RuleTemplateSet> SaveRuleTemplatesAsync(IEnumerable<RuleTemplate> templates, string expectedRevision)
    {
        RuleTemplateSet frozen = new(expectedRevision, templates);
        return RunInteractiveWithAdmissionAsync(nameof(SaveRuleTemplatesAsync), "profile",
            admission => SaveRuleTemplatesAdmittedCoreAsync(frozen.Templates, expectedRevision, admission));
    }

    private async Task<RuleTemplateSet> SaveRuleTemplatesAdmittedCoreAsync(IEnumerable<RuleTemplate> templates, string expectedRevision,
        ProfileAdmissionToken admission)
    {
        RuleTemplateSet captured = new(expectedRevision, templates);
        await _commands.WaitAsync().ConfigureAwait(false);
        try
        {
            EnsureReady();
            RuleTemplateStore? store;
            lock (_earlyReadsSync) store = _ruleTemplates;
            if (store == null) throw new System.InvalidOperationException("Load rule templates first.");
            store.BeforeAdmittedSaveMutationForTests = BeforeRuleTemplateAdmittedSaveMutationForTests;
            store.AfterAdmittedSaveMutationForTests = AfterRuleTemplateAdmittedSaveMutationForTests;
            RuleTemplateSet saved = await store.SaveAdmittedAsync(captured.Templates, expectedRevision, admission).ConfigureAwait(false);
            Volatile.Write(ref _earlyRuleTemplatesResult, null);
            return saved;
        }
        finally { _commands.Release(); }
    }
}
