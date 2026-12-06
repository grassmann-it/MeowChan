using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Plugins;
namespace MeowChan;
public partial class PluginsPage
{
    private DraftDiscardConfirmation? _discardConfirmation;
    private DraftDiscardConfirmation? _sdkTransitionConfirmation;
    internal bool IsDiscardConfirmationOpen => _discardConfirmation?.IsOpen == true || _sdkTransitionConfirmation?.IsOpen == true;
    internal void CancelDiscardConfirmation()
    { _discardConfirmation?.Close(); _sdkTransitionConfirmation?.Close(); }

    private DraftDiscardConfirmation CreatePluginConfirmation(Button button)
    {
        var confirmation = new DraftDiscardConfirmation(button);
        confirmation.Closed += ScheduleCatalogRefresh;
        return confirmation;
    }

    internal void RequestDiscardSelectedDraft()
    {
        if (_ended || _busy || _selectedKey is not string key || !_drafts.TryGetValue(key, out PluginConfigurationDraft? draft)) return;
        ClosePluginActionMenu();
        if (!draft.HasDiscardableChanges) { _ = DiscardUnchangedDraftAsync(key, draft); return; }
        _discardConfirmation ??= CreatePluginConfirmation(C<Button>("PluginDiscard"));
        long generation = draft.EditGeneration;
        long? completedOperation = null; bool confirmationStarted = false; long navigationGeneration = _operationGeneration;
        _discardConfirmation.OpenAsync(Selected?.Name ?? key, async () =>
        {
            confirmationStarted = true;
            if (!_ended && !_busy && _selectedKey == key && _drafts.TryGetValue(key, out var current) && ReferenceEquals(draft, current) && draft.EditGeneration == generation && draft.HasDiscardableChanges)
                completedOperation = await DiscardSelectedDraftAsync(key, draft);
        }, context: () => !_ended && !_busy && IsEffectivelyVisible && _selectedKey == key && (confirmationStarted ? completedOperation == _operationGeneration : navigationGeneration == _operationGeneration),
            completedFocus: PluginDiscardFocusTarget);
    }
    private Control? PluginDiscardFocusTarget()
    {
        Button discard = C<Button>("PluginDiscard");
        if (CanReturnPluginFocus(discard)) return discard;
        return _editors.Values.SelectMany(editor => editor.GetVisualDescendants().OfType<Control>())
            .Concat(new Control[] { C<Button>("PluginMoreActions"), C<Button>("PluginsMoreButton"), PluginList, C<ComboBox>("PluginCategory") })
            .FirstOrDefault(CanReturnPluginFocus);
    }
    private async Task DiscardUnchangedDraftAsync(string key, PluginConfigurationDraft draft)
    {
        var method = WorkspaceFocusInput.Current;
        long? completed = await DiscardSelectedDraftAsync(key, draft);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (!_ended && !_busy && IsEffectivelyVisible && completed == _operationGeneration && _selectedKey == key
                && PluginDiscardFocusTarget() is { IsEnabled: true, IsEffectivelyVisible: true } target)
            { target.BringIntoView(); target.Focus(method); }
        }, Avalonia.Threading.DispatcherPriority.Loaded);
    }
    private async Task<long?> DiscardSelectedDraftAsync(string key, PluginConfigurationDraft draft)
    {
        if (_ended || _busy || _services is not { } services || _selectedKey != key || !ReferenceEquals(CurrentDraft, draft)) return null;
        long editGeneration = draft.EditGeneration;
        (long generation, CancellationToken token) = BeginOperation();
        long catalogGeneration = ++_refreshGeneration;
        long invalidation = Volatile.Read(ref _catalogInvalidation);
        Task reload = _catalogRead = ReloadAsync();
        try
        {
            await reload;
        }
        finally { FinishOperation(generation); }
        return !_ended && generation == _operationGeneration && _selectedKey == key ? generation : null;

        async Task ReloadAsync()
        {
            try
            {
                var catalog = await services.ReadCatalogAsync(token);
                if (!Current(generation) || !ReferenceEquals(CurrentDraft, draft) || draft.EditGeneration != editGeneration
                    || !CanApplyCatalogSnapshot(services, catalogGeneration, catalog)) return;
                ApplyCatalogSnapshot(catalog, invalidation, discardedDraftKey: key);
            }
            catch (OperationCanceledException) { }
            catch (Exception exception) { if (Current(generation)) ErrorFailure("plugins.error.discard", exception); }
        }
    }
}
