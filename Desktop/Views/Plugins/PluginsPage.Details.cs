using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using MeowChan.Desktop;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Compilation;
using MeowChan.PluginHost.Secrets;
using MeowChan.PluginSdk;
using Ursa.Controls;

namespace MeowChan;

public partial class PluginsPage
{
    private sealed class PluginToolViewState
    {
        internal string Url = string.Empty;
        internal PluginProbePresentation? Result;
        internal IReadOnlyList<PluginBuildDiagnostic> Diagnostics = Array.Empty<PluginBuildDiagnostic>();
    }

    // Detached, display-only data: never retain a worker result, snapshot, source
    // collection or test authorization. Raw preview text keeps the existing first
    // 100-entry bound and the validated SDK metadata/text limits; it is not translated.
    internal sealed class PluginProbePresentation
    {
        internal const int MaximumPreviewEntries = 100;
        internal enum ResultKind { Thread, Catalog, Failure, Deferred, NotFound, Unchanged }

        internal ResultKind Kind { get; }
        internal int EntryCount { get; }
        internal long AttachmentCount { get; }
        internal DateTimeOffset? RetryAt { get; }
        internal int? HttpStatusCode { get; }
        internal string RawContent { get; }
        internal bool PreviewLimited { get; }

        private PluginProbePresentation(ResultKind kind, string rawContent = "", int entryCount = 0,
            long attachmentCount = 0, DateTimeOffset? retryAt = null, int? httpStatusCode = null,
            bool previewLimited = false)
        {
            Kind = kind; RawContent = rawContent; EntryCount = entryCount;
            AttachmentCount = attachmentCount; RetryAt = retryAt; HttpStatusCode = httpStatusCode;
            PreviewLimited = previewLimited;
        }

        // Called only for the already validated result of the captured probe.
        // Materialize the bounded raw projection now, not a closure over result.
        internal static PluginProbePresentation Capture(object result) => result switch
        {
            MeowChan.PluginSdk.ThreadSnapshot thread => new(ResultKind.Thread,
                string.Join("\n", thread.Snapshot.Posts.Take(MaximumPreviewEntries).Select(post =>
                    post.PostId + ": " + post.Subject + " " + post.Text + "\n"
                    + string.Join("\n", post.Attachments?.Select(asset =>
                        "  " + asset.MediaId + " · " + asset.OriginalFileName + " · " + asset.Url) ?? Array.Empty<string>()))),
                entryCount: thread.Snapshot.Posts.Count,
                attachmentCount: thread.Snapshot.Posts.Sum(post => (long)(post.Attachments?.Count ?? 0)),
                previewLimited: thread.Snapshot.Posts.Count > MaximumPreviewEntries),
            CatalogSnapshot catalog => new(ResultKind.Catalog,
                string.Join("\n", catalog.Snapshot.Threads.Take(MaximumPreviewEntries).Select(thread =>
                    thread.Id.ThreadId + " · " + thread.Title + " · " + thread.Url)),
                entryCount: catalog.Snapshot.Threads.Count,
                previewLimited: catalog.Snapshot.Threads.Count > MaximumPreviewEntries),
            ThreadFailure failure => new(ResultKind.Failure, failure.Failure.Code + ": " + failure.Failure.Message),
            CatalogFailure failure => new(ResultKind.Failure, failure.Failure.Code + ": " + failure.Failure.Message),
            ThreadDeferred deferred => new(ResultKind.Deferred, deferred.ReasonCode, retryAt: deferred.RetryAt),
            CatalogDeferred deferred => new(ResultKind.Deferred, deferred.ReasonCode, retryAt: deferred.RetryAt),
            ThreadNotFound missing => new(ResultKind.NotFound, httpStatusCode: missing.HttpStatusCode),
            ThreadUnchanged or CatalogUnchanged => new(ResultKind.Unchanged),
            _ => throw new InvalidOperationException("Unexpected plugin probe result.")
        };

        internal string Render() => Kind switch
        {
            ResultKind.Thread => Texts.T("plugins.threadResult", EntryCount, AttachmentCount) + "\n" + RawContent
                + (PreviewLimited ? "\n" + Texts.T("plugins.previewLimited") : string.Empty),
            ResultKind.Catalog => Texts.Count("plugins.catalogResult", EntryCount) + "\n" + RawContent
                + (PreviewLimited ? "\n" + Texts.T("plugins.previewLimited") : string.Empty),
            ResultKind.Failure => RawContent,
            ResultKind.Deferred => Texts.T("plugins.deferred", RetryAt is { } retryAt ? TimestampText.Detail(retryAt) : string.Empty, RawContent),
            ResultKind.NotFound => Texts.T("plugins.notFound", HttpStatusCode),
            ResultKind.Unchanged => Texts.T("plugins.unchanged"),
            _ => throw new InvalidOperationException("Unexpected plugin probe presentation.")
        };
    }

    private readonly Dictionary<string, Dictionary<string, bool>> _pluginExpansionStates = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PluginToolViewState> _pluginToolStates = new(StringComparer.Ordinal);
    private string? _pluginToolKey;
    private bool _restoringPluginTools;
    private bool _editorOptionsLoaded;

    internal Func<string, string, BooruAccountScope?>? ResolveBooruAccountScope { get; set; }
    internal Action<BooruAccountScope>? OpenBooruAccount { get; set; }
    private string? _accountSignature;

    private void RenderPluginAccounts(PluginCatalogEntry entry, PluginEntryPresentation presentation)
    {
        WrapPanel panel = C<WrapPanel>("PluginAccounts");
        panel.IsEnabled = !_busy;
        var sources = presentation.Sources.Where(source => source.Account?.Access is BooruAccountAccess.Optional or BooruAccountAccess.Required)
            .Select(source => (source, scope: entry.PluginId is { } owner ? ResolveBooruAccountScope?.Invoke(owner, source.SourceId) : null)).ToArray();
        string signature = entry.Key + "|" + string.Join("|", sources.Select(item => item.source.SourceId + ":" + item.scope?.ExecutionRevision
            + ":" + Texts.T("plugins.list.accountFor", item.source.Name) + ":" + Texts.T("plugins.list.accountActivate")));
        if (_accountSignature == signature) return;
        _accountSignature = signature;
        panel.Children.Clear();
        foreach (var (source, scope) in sources)
        {
            if (scope is null)
            {
                panel.Children.Add(Label(source.Name + " · " + Texts.T("plugins.list.accountActivate")));
                continue;
            }
            var button = new Button { Content = Texts.T("plugins.list.accountFor", source.Name) };
            button.Click += (_, _) =>
            {
                if (!_busy && Selected?.Key == entry.Key && ResolveBooruAccountScope?.Invoke(scope.PluginId, scope.SourceId) == scope)
                    OpenBooruAccount?.Invoke(scope);
            };
            panel.Children.Add(button);
        }
        panel.IsVisible = panel.Children.Count > 0;
    }

    private PluginCatalogEntry? _informationEntry;
    private PluginCatalogEntry? _technicalEntry;

    private void LocalizeOpenSections()
    {
        _informationEntry = _technicalEntry = null;
        _renderedGrantsKey = null;
        if (C<Border>("PluginDetailCard").IsVisible && Selected is { } entry && _settingsEntryKey == entry.Key && C<Expander>("PluginSettingsExpander").IsExpanded)
            RebuildLocalizedSettings(entry);
        else _settingsEntryKey = null;
    }

    private void PrepareDetailSections(PluginCatalogEntry entry)
    {
        if (_renderedKey != entry.Key)
        {
            _renderedKey = entry.Key;
            _informationEntry = _technicalEntry = null;
            _renderedGrantsKey = _settingsEntryKey = null;
            C<StackPanel>("PluginSettings").Children.Clear(); _editors.Clear(); _settingsGroups.Clear();
            C<StackPanel>("PluginInformation").Children.Clear();
            C<StackPanel>("PluginGrants").Children.Clear();
            RestorePluginToolState(entry);
        }
        C<Expander>("PluginSettingsExpander").IsVisible = entry.Description != null && entry.CandidateId != null;
        C<Expander>("PluginInfoExpander").IsVisible = entry.Description is { } description
            && (description.Sources.Count > 0 || description.Filters.Count > 0 || description.Information.Count > 0);
        C<Expander>("PluginGrantExpander").IsVisible = entry.Description?.Filters.Count > 0;
        PopulateOpenSections(entry);
    }

    private void PopulateOpenSections(PluginCatalogEntry entry)
    {
        if (_ended || _restoringPluginTools || !C<Border>("PluginDetailCard").IsVisible || _renderedKey != entry.Key) return;
        if (C<Expander>("PluginSettingsExpander").IsExpanded && _settingsEntryKey != entry.Key) BuildSettings(entry);
        if (C<Expander>("PluginInfoExpander").IsExpanded && !ReferenceEquals(_informationEntry, entry))
        {
            _informationEntry = entry;
            RenderInformation(entry);
        }
        if (C<Expander>("PluginDeveloperExpander").IsExpanded && !ReferenceEquals(_technicalEntry, entry))
        {
            _technicalEntry = entry;
            RenderTechnicalIdentity(entry);
            C<TextBlock>("PluginCandidateDiagnostics").Text = string.Join("\n", entry.Diagnostics.Select(diagnostic =>
                diagnostic.Code + ": " + diagnostic.Message + "\n" + diagnostic.FilePath));
            C<TextBlock>("PluginCandidateDiagnostics").IsVisible = entry.Diagnostics.Count > 0;
        }
        if (C<Expander>("PluginGrantExpander").IsExpanded && (_renderedGrantsKey != entry.Key || !_displayedGrants.SequenceEqual(
            _catalog!.Profile.Grants.Where(grant => grant.PluginId == entry.PluginId)))) RenderGrants(entry);
    }

    private void InitializePluginDetails()
    {
        TrackExpansion(C<Expander>("PluginSettingsExpander"), "settings");
        TrackExpansion(C<Expander>("PluginDeveloperExpander"), "developer-details");
        TrackExpansion(C<Expander>("PluginInfoExpander"), "information");
        TrackExpansion(C<Expander>("PluginGrantExpander"), "grants");
        TrackExpansion(C<Expander>("PluginEditorExpander"), "editor-options");
        C<TextBox>("PluginProbeUrl").TextChanging += (_, _) => CapturePluginProbeState();

        void TrackExpansion(Expander expander, string id)
        {
            expander.PropertyChanged += (_, args) =>
            {
                if (args.Property != Expander.IsExpandedProperty || _restoringPluginTools || _pluginToolKey is not { } key) return;
                ExpansionState(key)[id] = expander.IsExpanded;
                if (expander.IsExpanded && Selected is { } entry && entry.Key == key)
                {
                    PopulateOpenSections(entry);
                    if (id == "settings") UpdateDraftState();
                }
            };
        }
    }

    private Dictionary<string, bool> ExpansionState(string key)
    {
        if (!_pluginExpansionStates.TryGetValue(key, out var state))
            _pluginExpansionStates.Add(key, state = new(StringComparer.Ordinal));
        return state;
    }

    private PluginToolViewState ToolState(string key)
    {
        if (!_pluginToolStates.TryGetValue(key, out var state))
            _pluginToolStates.Add(key, state = new());
        return state;
    }

    private void CapturePluginProbeState()
    {
        if (_restoringPluginTools || _pluginToolKey is not { } key) return;
        PluginToolViewState state = ToolState(key);
        state.Url = C<TextBox>("PluginProbeUrl").Text ?? string.Empty;
    }

    // Selection and rebuild restore UI state, never an old test authorization or a configuration draft.
    private void RestorePluginToolState(PluginCatalogEntry entry)
    {
        CapturePluginProbeState();
        _pluginToolKey = entry.Key;
        _restoringPluginTools = true;
        try
        {
            if (!_editorOptionsLoaded)
            {
                PluginEditorOptions options = GetEditorOptions?.Invoke() ?? new(null, new[] { "{file}" });
                C<TextBox>("PluginEditorExecutable").Text = options.Executable;
                C<TextBox>("PluginEditorArguments").Text = string.Join(Environment.NewLine, options.Arguments);
                _editorOptionsLoaded = true;
            }
            var expansion = ExpansionState(entry.Key);
            // A disclosure the user has not touched for this plugin opens as the view says (Rights: open in Advanced).
            foreach (var item in new[] { ("PluginSettingsExpander", "settings", (string?)null), ("PluginDeveloperExpander", "developer-details", "plugins.detail.developer"),
                ("PluginInfoExpander", "information", "plugins.detail.info"), ("PluginGrantExpander", "grants", "plugins.detail.grants"),
                ("PluginEditorExpander", "editor-options", (string?)null) })
                C<Expander>(item.Item1).IsExpanded = expansion.TryGetValue(item.Item2, out bool remembered) ? remembered
                    : item.Item3 != null && DefaultOpen(item.Item3);
            PluginToolViewState state = ToolState(entry.Key);
            C<TextBox>("PluginProbeUrl").Text = state.Url;
            RenderPluginProbeResult();
            RenderDiagnostics(state.Diagnostics, entry);
            C<TextBlock>("PluginTechnicalCopyStatus").Text = string.Empty;
            ShowPluginIdCopyStatus(null);
        }
        finally { _restoringPluginTools = false; }
    }

    private void RenderPluginProbeResult()
    {
        if (_ended || _pluginToolKey is not { } key || key != _selectedKey) return;
        TextBox output = C<TextBox>("PluginProbeResult");
        string text = ToolState(key).Result?.Render() ?? string.Empty;
        if (output.Text == text) { RefreshWorkViewPresentation(); return; }
        int start = output.SelectionStart, end = output.SelectionEnd, caret = output.CaretIndex;
        output.Text = text;
        output.CaretIndex = Math.Clamp(caret, 0, text.Length);
        output.SelectionStart = Math.Clamp(start, 0, text.Length);
        output.SelectionEnd = Math.Clamp(end, 0, text.Length);
        RefreshWorkViewPresentation();
    }

    private void RenderTechnicalIdentity(PluginCatalogEntry entry)
    {
        Descriptions descriptions = C<Descriptions>("PluginIdentity");
        foreach (PluginTechnicalDetail detail in TechnicalDetails(entry))
        {
            if (!_identityRows.TryGetValue(detail.Key, out var row))
            {
                SelectableTextBlock value = new() { TextWrapping = TextWrapping.Wrap, Focusable = true };
                DescriptionsItem item = new() { Content = value };
                row = (item, value); _identityRows.Add(detail.Key, row); descriptions.Items.Add(item);
            }
            row.Item.Label = detail.Label;
            if (row.Value.Text != detail.Value) row.Value.Text = detail.Value;
            AutomationProperties.SetName(row.Value, detail.Label + ": " + detail.Value);
        }
    }

    private IReadOnlyList<PluginTechnicalDetail> TechnicalDetails(PluginCatalogEntry entry) => PluginTechnicalDetails.Create(entry,
        ListPresentation(entry).Worker, WorkerHostSummaryFor(entry));

    private async void OnCopyTechnicalDetailsClick(object? sender, RoutedEventArgs args)
    {
        if (_ended || Selected is not { } entry) return;
        string key = entry.Key;
        string details = PluginTechnicalDetails.Format(TechnicalDetails(entry));
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                ?? throw new InvalidOperationException(Texts.T("plugins.clipboardUnavailable"));
            await clipboard.SetTextAsync(details);
            if (!_ended && Selected?.Key == key)
                C<TextBlock>("PluginTechnicalCopyStatus").Text = Texts.T("plugins.technicalDetailsCopied");
        }
        catch (Exception exception)
        {
            if (!_ended && Selected?.Key == key)
                C<TextBlock>("PluginTechnicalCopyStatus").Text = Texts.T("plugins.technicalDetailsCopyFailed", exception.Message);
        }
    }

    private string? _copyablePluginId;

    private void ShowPluginIdCopyStatus(string? text)
    {
        C<TextBlock>("PluginIdCopyStatus").Text = text ?? string.Empty;
        C<TextBlock>("PluginIdCopyStatus").IsVisible = !string.IsNullOrEmpty(text);
    }

    // Dead-affordance audit: the ID chip copies the full plugin ID, like the technical details button copies its block; the status says what happened.
    private async void OnCopyPluginIdClick(object? sender, RoutedEventArgs args)
    {
        if (_ended || Selected is not { } entry || _copyablePluginId is not { } pluginId) return;
        string key = entry.Key;
        try
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard
                ?? throw new InvalidOperationException(Texts.T("plugins.clipboardUnavailable"));
            await clipboard.SetTextAsync(pluginId);
            if (!_ended && Selected?.Key == key) ShowPluginIdCopyStatus(Texts.T("plugins.pluginIdCopied"));
        }
        catch (Exception exception)
        {
            if (!_ended && Selected?.Key == key) ShowPluginIdCopyStatus(Texts.T("plugins.technicalDetailsCopyFailed", exception.Message));
        }
    }

    internal void OpenPluginDeveloperDetails()
    {
        if (!_ended && Selected is { } entry && Included(entry))
            RevealDeveloperArea();
    }

    private void FocusPluginBuildDiagnostics()
    {
        string? key = _selectedKey;
        long generation = _operationGeneration;
        if (_ended || _busy || key == null) return;
        OpenPluginDeveloperDetails();
        Dispatcher.UIThread.Post(() =>
        {
            if (_ended || _busy || _selectedKey != key || generation != _operationGeneration || TopLevel.GetTopLevel(this) == null) return;
            StackPanel diagnostics = C<StackPanel>("PluginBuildDiagnostics");
            if (diagnostics.Children.Count == 0) return;
            TopLevel.GetTopLevel(this)!.UpdateLayout();
            diagnostics.Focusable = true;
            AutomationProperties.SetName(diagnostics, Texts.T("plugins.buildDiagnostics"));
            diagnostics.BringIntoView(); diagnostics.Focus();
        }, DispatcherPriority.Loaded);
    }
}
