using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Activation;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;
using Ursa.Controls;

namespace MeowChan.DesktopSmoke;
internal static partial class PluginManagementChecks
{
    internal static async Task CheckDiscardSnapshotAsync(MainWindow window)
    {
        var fixture = await PluginUxFixture.CreateAsync(Path.Combine(Config.GetConfigDirectory(), "plugin-discard-snapshot"));
        var original = fixture.Services;
        DelayedReadProfileStore profile = new(original.ProfileStore);
        PluginManagementServices services = new(profile, original.Compiler, original.Inventory, original.PluginDirectory,
            original.DescribeTestAsync, original.StartTestWorkerAsync, original.ProbeAsync);
        var sources = MergedSourcesSmoke.Create(services, out var page);
        var host = MergedSourcesSmoke.EnsureSourcesHost(window);
        var retained = host.Content;
        host.Content = sources;
        try
        {
            OpenPlugins(window);
            await page.ActivateAsync();
            page.Select(PluginUxFixture.SourceKey);
            var editor = await PluginSettingsFormChecks.OpenManagedScopeAsync(page, SettingScope.Plugin);
            var draft = page.CurrentDraft!;
            var before = await fixture.Store.ReadAsync();
            ((TextBox)editor.FindField("label")!).Text = "discard this edit";
            Button trigger = page.FindControl<Button>("PluginDiscard")!;
            trigger.BringIntoView();
            await Dispatcher.UIThread.InvokeAsync(() => window.UpdateLayout(), DispatcherPriority.Loaded);
            Require(trigger.Focus(NavigationMethod.Tab), "The discard trigger could not take focus.");
            page.RequestDiscardSelectedDraft();
            var cancelled = await WaitForOwnedDiscardPopupAsync(window, page, trigger);
            cancelled.CancelCommand!.Execute(null);
            Require(ReferenceEquals(page.CurrentDraft, draft) && draft.Plugin.Text("label") == "discard this edit"
                && (await fixture.Store.ReadAsync()).Revision == before.Revision, "Cancelling changed the draft or saved revision.");

            var pending = await ConfirmWhileReadIsHeldAsync(draft);
            page.Select(PluginUxFixture.FilterKey);
            page.Select(PluginUxFixture.SourceKey);
            pending.SetResult(null);
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Require(ReferenceEquals(page.CurrentDraft, draft) && draft.Plugin.Text("label") == "discard this edit",
                "A discard from an earlier detail visit replaced the current draft.");

            pending = await ConfirmWhileReadIsHeldAsync(draft);
            var staged = await fixture.StageSettingsAsync();
            var fresh = await fixture.Store.SetEnabledAsync(PluginUxFixture.SourcePluginId, false, staged.Revision);
            pending.SetResult(null);
            await Program.WaitUntilAsync(() => !page.IsBusy && page.CurrentDraft is { } current && !ReferenceEquals(current, draft));
            var rebuilt = page.CurrentDraft!;
            var freshEntry = page.CatalogEntries.Single(entry => entry.Key == PluginUxFixture.SourceKey);
            var list = page.FindControl<PluginSelectionList>("PluginCards")!;
            Require(ReferenceEquals(page.Selected, freshEntry) && rebuilt.CandidateId == draft.CandidateId
                && rebuilt.ExpectedRevision == fresh.Revision && rebuilt.Plugin.Text("label") == "next-start label"
                && !rebuilt.HasDiscardableChanges && freshEntry.Activation?.Enabled == false
                && list.Matches.Single(row => row.Id == "plugin:" + PluginUxFixture.SourcePluginId).Enabled == false,
                "Discard mixed a stale candidate, editor or group projection with the new profile revision.");
            editor = await PluginSettingsFormChecks.OpenManagedScopeAsync(page, SettingScope.Plugin);
            Require(((TextBox)editor.FindField("label")!).Text == "next-start label"
                && ReferenceEquals(editor.Draft, rebuilt.Plugin), "The rebuilt editor did not bind the newly saved value.");
            ((TextBox)editor.FindField("label")!).Text = "keep through stale read";
            pending = await ConfirmWhileReadIsHeldAsync(rebuilt);
            pending.SetResult(before);
            await Program.WaitUntilAsync(() => !page.IsBusy);
            Require(ReferenceEquals(page.CurrentDraft, rebuilt) && rebuilt.Plugin.Text("label") == "keep through stale read"
                && ReferenceEquals(page.Selected, freshEntry), "An older profile revision replaced the current snapshot or draft.");
            MergedSourcesSmoke.Filter(page, SourcesPluginsFilter.Sources);
            Require(MergedSourcesSmoke.SourceList(sources).Matches.Single(row => row.Id == PluginUxFixture.SourceId).Enabled == false
                && (await fixture.Store.ReadAsync()).Revision == fresh.Revision && fixture.ForbiddenCalls == 0,
                "Discard left the Sources projection stale or wrote to the profile.");

            async Task<TaskCompletionSource<PluginProfileSnapshot?>> ConfirmWhileReadIsHeldAsync(PluginConfigurationDraft expected)
            {
                page.RequestDiscardSelectedDraft();
                var popup = await WaitForOwnedDiscardPopupAsync(window, page, trigger);
                var gate = profile.HoldReads();
                popup.ConfirmCommand!.Execute(null);
                Require(page.IsBusy && ReferenceEquals(page.CurrentDraft, expected), "Discard replaced the draft before its snapshot was available.");
                return gate;
            }
        }
        finally { profile.ReleaseReads(); sources.EndLifetime(); host.Content = retained; }
    }

    private static async Task CheckDelayedDiscardFocusAsync(MainWindow window, PluginManagementServices original, string candidateId)
    {
        DelayedReadProfileStore profile = new(original.ProfileStore);
        PluginManagementServices delayed = new(profile, original.Compiler, original.Inventory, original.PluginDirectory,
            original.DescribeTestAsync, original.StartTestWorkerAsync, original.ProbeAsync);
        SourcesPage sources = MergedSourcesSmoke.Create(delayed, out PluginsPage page);
        ContentControl host = MergedSourcesSmoke.EnsureSourcesHost(window); object? retained = host.Content; host.Content = sources;
        try
        {
            OpenPlugins(window); await page.ActivateAsync(); page.Select(candidateId);
            await PluginSettingsFormChecks.OpenManagedScopeAsync(page, SettingScope.Plugin);
            var draft = page.CurrentDraft!;
            draft.Plugin.Set("label", "delayed discard raw");
            Button trigger = page.FindControl<Button>("PluginDiscard")!;
            // A freshly hosted page can have a current draft before its presenter
            // has a visual tree. A real user action requires the actual trigger.
            await Program.WaitUntilAsync(() =>
            {
                window.UpdateLayout();
                return trigger.IsAttachedToVisualTree() && trigger.IsEffectivelyVisible && trigger.IsEffectivelyEnabled
                    && trigger.Bounds.Width > 0 && trigger.Bounds.Height > 0;
            });
            Require(FullyVisibleWithin(trigger, page), "The fixed Discard action is outside the page.");
            Require(trigger.Focus(NavigationMethod.Tab) && trigger.IsFocused, "Delayed-discard trigger could not receive actual focus.");
            page.RequestDiscardSelectedDraft();
            PopConfirm popup = await WaitForOwnedDiscardPopupAsync(window, page, trigger);
            var gate = profile.HoldReads();
            popup.ConfirmCommand!.Execute(null);
            Require(page.IsBusy && !trigger.IsEnabled && ReferenceEquals(page.CurrentDraft, draft),
                "Discard completed before the deliberately delayed profile reload or did not lock its trigger.");
            gate.SetResult(null);
            await Program.WaitUntilAsync(() => !page.IsBusy && !ReferenceEquals(page.CurrentDraft, draft));
            await Program.WaitUntilAsync(() => !trigger.IsEffectivelyVisible
                && window.FocusManager?.GetFocusedElement() is Control focused
                && !ReferenceEquals(focused, trigger) && focused.IsAttachedToVisualTree() && focused.IsEffectivelyVisible
                && focused.Bounds.Width > 0 && focused.Bounds.Height > 0 && page.IsVisualAncestorOf(focused));
            page.CurrentDraft!.Plugin.Set("label", "cancel keeps raw");
            await Program.WaitUntilAsync(() => trigger.IsAttachedToVisualTree() && trigger.IsEffectivelyVisible && trigger.IsEnabled);
            page.RequestDiscardSelectedDraft();
            PopConfirm cancelPopup = await WaitForOwnedDiscardPopupAsync(window, page, trigger);
            cancelPopup.CancelCommand!.Execute(null);
            await Program.WaitUntilAsync(() => ReferenceEquals(window.FocusManager?.GetFocusedElement(), trigger));
            Require(page.CurrentDraft.Plugin.Text("label") == "cancel keeps raw" && !page.IsBusy,
                "Cancelling discard lost raw text or started a profile reload.");
        }
        finally { profile.ReleaseReads(); sources.EndLifetime(); host.Content = retained; }
    }
    private static async Task<PopConfirm> WaitForOwnedDiscardPopupAsync(MainWindow window, PluginsPage page, Button trigger)
    {
        PopConfirm? surface = null;
        Popup? popup = null;
        try
        {
            await Program.WaitUntilAsync(() =>
            {
                window.UpdateLayout();
                // Ownership follows the actual trigger wrapper, not a page-wide
                // logical flag or an unrelated confirmation in another popup root.
                surface = trigger.GetVisualAncestors().OfType<PopConfirm>().SingleOrDefault();
                popup = surface?.GetVisualDescendants().OfType<Popup>().SingleOrDefault(value => value.Name == PopConfirm.PART_Popup);
                if (!page.IsDiscardConfirmationOpen || surface?.IsDropdownOpen != true || !surface.IsAttachedToVisualTree()
                    || !surface.IsEffectivelyVisible || popup?.IsOpen != true || popup.Child is not Control child
                    || !child.IsAttachedToVisualTree() || !child.IsEffectivelyVisible || child.Bounds.Width <= 0 || child.Bounds.Height <= 0) return false;
                Button[] actions = child.GetVisualDescendants().OfType<Button>().Where(value =>
                    value.Name is PopConfirm.PART_ConfirmButton or PopConfirm.PART_CancelButton).ToArray();
                return actions.Length == 2 && actions.All(value => value.IsAttachedToVisualTree() && value.IsEffectivelyVisible
                    && value.IsEffectivelyEnabled && value.Bounds.Width > 0 && value.Bounds.Height > 0);
            });
        }
        catch (TimeoutException exception)
        {
            string diagnostic = "logicalOpen=" + page.IsDiscardConfirmationOpen + "; pageAttached=" + page.IsAttachedToVisualTree()
                + "; pageBounds=" + page.Bounds + "; triggerAttached=" + trigger.IsAttachedToVisualTree()
                + "; triggerVisible=" + trigger.IsEffectivelyVisible + "; triggerBounds=" + trigger.Bounds
                + "; triggerFocused=" + trigger.IsFocused + "; triggerParent=" + trigger.Parent?.GetType().Name
                + "; ownedSurface=" + surface?.GetType().Name + "; surfaceOpen=" + surface?.IsDropdownOpen
                + "; popupOpen=" + popup?.IsOpen + "; childBounds=" + popup?.Child?.Bounds;
            Console.WriteLine("SMOKE delayed discard popup: " + diagnostic);
            throw new TimeoutException("Actual owned discard popup did not materialize: " + diagnostic, exception);
        }
        return surface!;
    }
    private sealed class DelayedReadProfileStore(IPluginProfileStore inner) : IPluginProfileStore
    {
        private TaskCompletionSource<PluginProfileSnapshot?>? _gate;
        internal TaskCompletionSource<PluginProfileSnapshot?> HoldReads() => _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void ReleaseReads() { _gate?.TrySetResult(null); _gate = null; }
        public async Task<PluginProfileSnapshot> ReadAsync(CancellationToken cancellationToken = default)
        {
            if (_gate is { } gate && await gate.Task.WaitAsync(cancellationToken) is { } snapshot) return snapshot;
            return await inner.ReadAsync(cancellationToken);
        }
        public event Action<PluginLifecycleChange>? LifecycleChanged { add => inner.LifecycleChanged += value; remove => inner.LifecycleChanged -= value; }
        public event Action<PluginGrantChange>? GrantChanged { add => inner.GrantChanged += value; remove => inner.GrantChanged -= value; }
        public Task<PluginProfileSnapshot> ObserveCandidateAsync(PluginCandidateObservation candidate, long expectedRevision, CancellationToken cancellationToken = default) => inner.ObserveCandidateAsync(candidate, expectedRevision, cancellationToken);
        public Task<PluginProfileSnapshot> ApplyStartupAsync(IReadOnlyList<PluginCandidateObservation> candidates, long expectedRevision, CancellationToken cancellationToken = default) => inner.ApplyStartupAsync(candidates, expectedRevision, cancellationToken);
        public Task<PluginProfileSnapshot> SelectCandidateAsync(string pluginId, string candidateId, long expectedRevision, CancellationToken cancellationToken = default) => inner.SelectCandidateAsync(pluginId, candidateId, expectedRevision, cancellationToken);
        public Task<PluginProfileSnapshot> SaveConfigurationAsync(string pluginId, string candidateId, PluginConfiguration configuration, long expectedRevision, CancellationToken cancellationToken = default) => inner.SaveConfigurationAsync(pluginId, candidateId, configuration, expectedRevision, cancellationToken);
        public Task<PluginProfileSnapshot> SelectRollbackAsync(string pluginId, long expectedRevision, CancellationToken cancellationToken = default) => inner.SelectRollbackAsync(pluginId, expectedRevision, cancellationToken);
        public Task<PluginProfileSnapshot> SetEnabledAsync(string pluginId, bool enabled, long expectedRevision, CancellationToken cancellationToken = default) => inner.SetEnabledAsync(pluginId, enabled, expectedRevision, cancellationToken);
        public Task<PluginProfileSnapshot> SetGrantAsync(string pluginId, string filterKey, PluginGrantScope scope, FilterDataAccess access, long expectedRevision, CancellationToken cancellationToken = default) => inner.SetGrantAsync(pluginId, filterKey, scope, access, expectedRevision, cancellationToken);
        public Task<PluginProfileSnapshot> ReportActivationFailureAsync(string pluginId, string executionRevision, string problem, long expectedRevision, CancellationToken cancellationToken = default) => inner.ReportActivationFailureAsync(pluginId, executionRevision, problem, expectedRevision, cancellationToken);
    }
}
