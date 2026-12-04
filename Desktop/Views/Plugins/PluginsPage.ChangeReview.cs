using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.Plugins;
using MeowChan.PluginHost.Configuration;
using MeowChan.PluginSdk;

namespace MeowChan;

public partial class PluginsPage
{
    internal static bool TryReadBundledChangeReview(BundledCandidateRepair row,
        out BundledPluginChangeReview review)
    {
        review = null!;
        if (!row.CanReviewChanges || string.IsNullOrWhiteSpace(row.ChangeReviewJson) ||
            string.IsNullOrWhiteSpace(row.ChangeFingerprint)) return false;
        try
        {
            string fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(row.ChangeReviewJson)));
            if (!string.Equals(fingerprint, row.ChangeFingerprint, StringComparison.Ordinal)) return false;
            BundledPluginChangeReview candidate = SdkJson.Deserialize<BundledPluginChangeReview>(
                Encoding.UTF8.GetBytes(row.ChangeReviewJson));
            if (candidate is null || candidate.PreviousDescription is null || candidate.NewDescription is null ||
                candidate.PreviousConfiguration is null || candidate.Permissions is null ||
                candidate.PreviousDescription.PluginId != row.PluginId || candidate.NewDescription.PluginId != row.PluginId ||
                candidate.PreviousDescription.Sources is null || candidate.NewDescription.Sources is null ||
                candidate.NewDescription.Filters is null || candidate.NewDescription.Settings is null ||
                SdkValidation.ValidateDescription(candidate.PreviousDescription).Count != 0 ||
                SdkValidation.ValidateDescription(candidate.NewDescription).Count != 0 ||
                candidate.PreviousConfiguration.PluginSettings?.Values is null ||
                candidate.PreviousConfiguration.PluginSettings.Values.Any(value => value is null) ||
                candidate.PreviousConfiguration.SourceSettings is null ||
                candidate.PreviousConfiguration.SourceSettings.Any(pair => string.IsNullOrWhiteSpace(pair.Key) ||
                    pair.Value?.Values is null || pair.Value.Values.Any(value => value is null)) ||
                (candidate.AddedSourceId is { } added
                    ? added != BundledFamilyExpansion.AddedSource(row.SlotId, candidate.PreviousDescription, candidate.NewDescription)
                    : !candidate.PreviousDescription.Sources.Select(source => source.SourceId).Order(StringComparer.Ordinal)
                        .SequenceEqual(candidate.NewDescription.Sources.Select(source => source.SourceId).Order(StringComparer.Ordinal))) ||
                candidate.Permissions.FilterGrants is null || candidate.Permissions.SourceIds is null ||
                candidate.Permissions.SourceIds.Any(string.IsNullOrWhiteSpace) ||
                candidate.Permissions.SourceIds.Distinct(StringComparer.Ordinal).Count() != candidate.Permissions.SourceIds.Count ||
                candidate.AddedSourceId is { } newSource && candidate.Permissions.SourceIds.Contains(newSource, StringComparer.Ordinal) ||
                candidate.Permissions.FilterGrants.Any(grant => grant is null || grant.Scope is null ||
                    grant.PluginId != row.PluginId || string.IsNullOrWhiteSpace(grant.FilterKey) ||
                    string.IsNullOrWhiteSpace(grant.Scope.SourceId) || grant.Scope.SourceId == candidate.AddedSourceId)) return false;
            review = candidate;
            return true;
        }
        catch (JsonException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (ArgumentException) { return false; }
        catch (NullReferenceException) { return false; }
    }

    private static string ChangeSettingsSummary(PluginConfiguration configuration) =>
        PluginChangeReviewCatalog.T("plugins.changeReview.oldConfig",
            configuration.PluginSettings.Values.Count + configuration.SourceSettings.Values.Sum(settings => settings.Values.Count));

    private static string NewSettingsSummary(PluginDescription description) =>
        PluginChangeReviewCatalog.T("plugins.changeReview.newConfig",
            description.Settings.Fields.Count + description.Sources.Sum(source => source.Settings.Fields.Count));

    // Keep network and data-access changes in the readable comparison, not only raw JSON.
    internal static string CapabilitySummary(PluginDescription description)
    {
        List<string> lines = new() { description.Name + " · " + description.PluginVersion + " · SDK " + description.SdkVersion,
            description.Description, PluginChangeReviewCatalog.T("plugins.changeReview.sources") };
        if (description.Sources.Count == 0) lines.Add(PluginChangeReviewCatalog.T("plugins.changeReview.noCapabilities"));
        foreach (SourceDescription source in description.Sources)
        {
            lines.Add(PluginChangeReviewCatalog.T("plugins.changeReview.sourceCapabilities", source.Name + " (" + source.SourceId + ")",
                PluginContentPresentation.DescribeCapabilities(source.Capabilities)));
            lines.Add(source.BaseUri.ToString());
            lines.Add(PluginChangeReviewCatalog.T("plugins.changeReview.domains", string.Join(", ",
                source.HttpHosts.Select(host => host.Host + " [" + host.Purpose + "]"))));
            if (source.Account is { } account)
            {
                lines.Add(PluginChangeReviewCatalog.T("plugins.changeReview.account",
                    PluginChangeReviewCatalog.T(account.Access == BooruAccountAccess.Required
                        ? "plugins.changeReview.accountRequired" : "plugins.changeReview.accountOptional"), account.Operations));
                lines.Add(account.Scheme + ": " + string.Join(", ", account.Fields.Select(field =>
                    field.Label + " (" + field.Id + (field.QueryParameter is { } key ? " → " + key : "") + ")")));
            }
            if (source.BooruProfile is { } profile)
                foreach (BooruEndpoint endpoint in profile.Endpoints)
                    lines.Add(endpoint.Kind + ": " + endpoint.PathTemplate + (endpoint.Parameters.Count == 0 ? "" : "?" +
                        string.Join("&", endpoint.Parameters.Select(parameter => parameter.Name + "=" +
                            (parameter.FixedValue ?? "{" + parameter.Kind + "}") + (parameter.Required ? "*" : "")))));
            lines.AddRange(source.Routes.Select(route => route.Kind + ": " + route.Host + route.PathTemplate));
        }
        lines.Add(PluginChangeReviewCatalog.T("plugins.changeReview.filters"));
        if (description.Filters.Count == 0) lines.Add(PluginChangeReviewCatalog.T("plugins.changeReview.noFilters"));
        foreach (FilterDescription filter in description.Filters)
        {
            lines.Add(PluginChangeReviewCatalog.T("plugins.changeReview.filterCapabilities", filter.Name + " (" + filter.Key + ")", filter.RequiredAccess));
            lines.Add(filter.Description);
            lines.Add(string.Join(", ", filter.SupportedMimeTypes));
        }
        return string.Join(Environment.NewLine, lines);
    }

    private static string PreviousSettingsSummary(BundledPluginChangeReview review)
    {
        List<string> lines = new();
        Add(review.PreviousDescription.Name, review.PreviousDescription.Settings, review.PreviousConfiguration.PluginSettings);
        foreach ((string id, SettingsSnapshot values) in review.PreviousConfiguration.SourceSettings)
            Add(id, review.PreviousDescription.Sources.FirstOrDefault(source => source.SourceId == id)?.Settings, values);
        return lines.Count == 0 ? PluginChangeReviewCatalog.T("plugins.changeReview.noSettings") : string.Join(Environment.NewLine, lines);
        void Add(string name, SettingsSchema? schema, SettingsSnapshot values)
        {
            foreach (SettingValue value in values.Values)
            {
                string label = schema?.Fields.FirstOrDefault(field => field.Key == value.Key)?.Label ?? value.Key;
                string text = value.Kind switch
                {
                    SettingKind.Boolean => value.Boolean?.ToString() ?? "",
                    SettingKind.Integer => value.Integer?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "",
                    _ => value.Text ?? ""
                };
                lines.Add(name + " · " + label + ": " + text);
            }
        }
    }

    private static string RightsSummary(BundledRepairPermissions permissions)
    {
        List<string> lines = new();
        lines.AddRange(permissions.SourceIds.Select(source =>
            PluginChangeReviewCatalog.T("plugins.changeReview.sourceRight", source)));
        lines.AddRange(permissions.FilterGrants.Select(grant => PluginChangeReviewCatalog.T(
            "plugins.changeReview.filterRight", grant.FilterKey, grant.Scope.SourceId,
            grant.Scope.BoardId ?? Texts.T("plugins.allBoards"), grant.Scope.RuleId ?? Texts.T("plugins.allRules"), grant.Access)));
        return lines.Count == 0 ? PluginChangeReviewCatalog.T("plugins.changeReview.rightsNone") : string.Join(Environment.NewLine, lines);
    }

    private bool AddBundledChangeReviewRow(StackPanel parent, BundledCandidateRepair row, long revision,
        PluginMultiApproval approval, Func<IReadOnlyList<PluginApprovalChoice>, Task> saveAsync,
        Func<bool> coherent, Func<bool> saving, Action<CheckBox, Func<PluginApprovalChoice?>> registerChoice)
    {
        StackPanel content = new() { Spacing = 8 };
        string name = BundledRepairPresentation.DisplayName(row.PluginId, _catalog?.Profile, row.NewCandidateId, row.OldCandidateId);
        content.Children.Add(new TextBlock { Text = name, FontWeight = Avalonia.Media.FontWeight.SemiBold,
            TextWrapping = TextWrapping.Wrap });
        bool readable = TryReadBundledChangeReview(row, out BundledPluginChangeReview review);
        content.Children.Add(RepairStatusBadge(readable ? BundledRepairStatus.NeedsChangeReview : BundledRepairStatus.Blocked,
            "BundledRepairStatus:" + row.PluginId));
        if (!readable)
        {
            content.Children.Add(RepairText(PluginChangeReviewCatalog.T("plugins.changeReview.invalidReview")));
            parent.Children.Add(RepairCard(content));
            return false;
        }

        content.Children.Add(new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.explanation"), TextWrapping = TextWrapping.Wrap });
        if (review.AddedSourceId is { } addedSource)
        {
            SourceDescription source = review.NewDescription.Sources.Single(item => item.SourceId == addedSource);
            string guidance = BundledFamilyExpansion.RequiredSiteOptIn(row.PluginId, addedSource) is null
                ? PluginChangeReviewCatalog.T("plugins.changeReview.sharedSwitch", source.Name, review.NewDescription.Name)
                : source.Capabilities.HasFlag(SourceCapabilities.PostSearch)
                ? PluginChangeReviewCatalog.T("plugins.changeReview.addedSourceBooru", source.Name, addedSource,
                    Texts.T("nav.booru"), Texts.T("plugins.state.disabled"), Texts.T("booru.disabledSource.enable"))
                : PluginChangeReviewCatalog.T("plugins.changeReview.addedSource", source.Name, addedSource);
            content.Children.Add(RepairText(guidance));
        }
        content.Children.Add(new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.capabilities"), FontWeight = Avalonia.Media.FontWeight.SemiBold });
        content.Children.Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1*,1*"),
            Children =
            {
                new Border { Child = new StackPanel { Spacing = 4, Children = {
                    new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.old"), FontWeight = Avalonia.Media.FontWeight.SemiBold },
                    new TextBlock { Text = CapabilitySummary(review.PreviousDescription), TextWrapping = TextWrapping.Wrap }
                }}, Padding = new Avalonia.Thickness(0, 0, 8, 0) },
                new Border { Child = new StackPanel { Spacing = 4, Children = {
                    new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.new"), FontWeight = Avalonia.Media.FontWeight.SemiBold },
                    new TextBlock { Text = CapabilitySummary(review.NewDescription), TextWrapping = TextWrapping.Wrap }
                }}, Padding = new Avalonia.Thickness(8, 0, 0, 0) }
            }
        });
        Grid.SetColumn(((Grid)content.Children[^1]).Children[1], 1);

        BundledPluginChangeDraft draft = new(review);
        BundledPluginChangeConsent consent = new(draft);
        StackPanel settingsPanel = new() { Spacing = 8 };
        StackPanel editorPanel = new() { Spacing = 8 };
        Dictionary<PluginSettingsEditor, string> editors = new();
        Button? removedAcknowledgement = null;
        void RenderEditors()
        {
            editorPanel.Children.Clear();
            editors.Clear();
            if (draft.NeedsRemovedValueAcknowledgement)
            {
                removedAcknowledgement ??= new Button { Content = Texts.T("plugins.acceptSchema"), HorizontalAlignment = HorizontalAlignment.Left };
                CommandBindings.EnsureIconBeforeText(removedAcknowledgement, "check");
                AutomationProperties.SetAutomationId(removedAcknowledgement, "BundledChangeReviewSchemaAcknowledgement:" + row.PluginId);
                removedAcknowledgement.Click -= AcknowledgeRemoved;
                removedAcknowledgement.Click += AcknowledgeRemoved;
                editorPanel.Children.Add(new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.removedValues"), TextWrapping = TextWrapping.Wrap });
                editorPanel.Children.Add(removedAcknowledgement);
            }
            AddReviewEditor(editorPanel, PluginChangeReviewCatalog.T("plugins.changeReview.newSettings"), string.Empty, draft.Plugin);
            foreach ((string sourceId, PluginSettingsDraft source) in draft.Sources)
                AddReviewEditor(editorPanel, sourceId, sourceId, source);
            foreach ((string sourceId, SettingsSnapshot _) in draft.RemovedSources)
                editorPanel.Children.Add(new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.removedSource", sourceId), TextWrapping = TextWrapping.Wrap });
        }
        void AcknowledgeRemoved(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
        {
            consent.AcknowledgeRemovedValues();
            RenderEditors();
        }
        void AddReviewEditor(StackPanel host, string title, string scope, PluginSettingsDraft settings)
        {
            if (settings.Schema.Fields.Count == 0 && settings.UnmappedValues.Count == 0) return;
            PluginSettingsEditor editor = new(settings, "bundled-change:" + row.PluginId + ":" + scope);
            editors[editor] = scope;
            // One acknowledgement for removed values, not an additional button in every scope.
            if (editor.SchemaAcknowledgement is { } acknowledgement) acknowledgement.IsVisible = false;
            Expander expander = new() { Header = title, Content = editor, IsExpanded = true,
                HorizontalAlignment = HorizontalAlignment.Stretch };
            host.Children.Add(expander);
        }
        RenderEditors();
        settingsPanel.Children.Add(new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.settings"), FontWeight = Avalonia.Media.FontWeight.SemiBold });
        settingsPanel.Children.Add(new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.settingsHelp"), TextWrapping = TextWrapping.Wrap });
        settingsPanel.Children.Add(new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("1*,1*"),
            Children =
            {
                new TextBlock { Text = ChangeSettingsSummary(review.PreviousConfiguration), TextWrapping = TextWrapping.Wrap },
                new TextBlock { Text = NewSettingsSummary(review.NewDescription), TextWrapping = TextWrapping.Wrap }
            }
        });
        Grid.SetColumn(((Grid)settingsPanel.Children[^1]).Children[1], 1);
        settingsPanel.Children.Add(new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.oldSettings"), FontWeight = FontWeight.SemiBold });
        settingsPanel.Children.Add(new TextBlock { Text = PreviousSettingsSummary(review), TextWrapping = TextWrapping.Wrap });
        settingsPanel.Children.Add(new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.schema",
            review.PreviousDescription.Settings.Version, review.NewDescription.Settings.Version), TextWrapping = TextWrapping.Wrap });
        if (editorPanel.Children.Count == 0)
            settingsPanel.Children.Add(new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.noEditableSettings"), TextWrapping = TextWrapping.Wrap });
        settingsPanel.Children.Add(editorPanel);
        Expander settingsExpander = new() { Header = PluginChangeReviewCatalog.T("plugins.changeReview.settings"), Content = settingsPanel,
            IsExpanded = true, HorizontalAlignment = HorizontalAlignment.Stretch };
        content.Children.Add(settingsExpander);

        bool hasRights = review.Permissions.SourceIds.Count > 0 || review.Permissions.FilterGrants.Count > 0;
        CheckBox changes = new() { Content = new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.ackChanges"), TextWrapping = TextWrapping.Wrap }, IsThreeState = false };
        AutomationProperties.SetAutomationId(changes, "BundledChangeReviewChanges:" + row.PluginId);
        CheckBox? rights = null;
        if (hasRights)
        {
            content.Children.Add(new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.rights"), FontWeight = Avalonia.Media.FontWeight.SemiBold });
            content.Children.Add(new TextBlock { Text = RightsSummary(review.Permissions), TextWrapping = TextWrapping.Wrap });
            rights = new CheckBox { Content = new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.ackRights"), TextWrapping = TextWrapping.Wrap }, IsThreeState = false };
            AutomationProperties.SetAutomationId(rights, "BundledChangeReviewRights:" + row.PluginId);
            content.Children.Add(rights);
        }
        content.Children.Add(changes);
        TextBlock validation = new() { IsVisible = false, TextWrapping = TextWrapping.Wrap, Classes = { "workspace-error" } };
        content.Children.Add(validation);
        Button save = new() { Content = new TextBlock { Text = PluginChangeReviewCatalog.T("plugins.changeReview.save"), TextWrapping = TextWrapping.Wrap },
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
        AutomationProperties.SetAutomationId(save, "BundledChangeReviewSave:" + row.PluginId);
        AutomationProperties.SetName(save, PluginChangeReviewCatalog.T("plugins.changeReview.save"));
        bool offered = coherent() && approval.MayOffer(row.PluginId);
        CheckBox selection = ApprovalSelection(row.PluginId, "BundledChangeReviewSelect:");
        void UpdateSave()
        {
            selection.IsEnabled = offered && consent.IsAcknowledged && changes.IsChecked == true &&
                (!hasRights || rights?.IsChecked == true);
            if (!selection.IsEnabled) selection.IsChecked = false;
            save.IsEnabled = selection.IsEnabled;
        }
        consent.Invalidated += () =>
        {
            changes.IsChecked = false;
            UpdateSave();
        };
        changes.IsCheckedChanged += (_, _) =>
        {
            consent.SetAcknowledged(changes.IsChecked == true);
            UpdateSave();
        };
        if (rights is not null) rights.IsCheckedChanged += (_, _) => UpdateSave();
        PluginApprovalChoice? Prepare()
        {
            UpdateSave();
            if (!save.IsEnabled || saving()) return null;
            PluginConfiguration configuration = draft.Configuration(out IReadOnlyList<PluginConfigurationFieldError> errors);
            foreach ((PluginSettingsEditor editor, string scope) in editors)
                editor.ShowErrors(PluginConfigurationFieldError.ForScope(errors, scope));
            if (errors.Count != 0)
            {
                validation.Text = PluginChangeReviewCatalog.T("plugins.changeReview.invalidFields");
                validation.IsVisible = true;
                bool focused = false;
                foreach ((PluginSettingsEditor editor, string scope) in editors)
                {
                    if (!errors.Any(error => error.Scope == scope) ||
                        !editor.TryFocusFirstError(() => coherent() && !saving())) continue;
                    focused = true;
                    break;
                }
                if (!focused && removedAcknowledgement is not null && draft.NeedsRemovedValueAcknowledgement)
                { removedAcknowledgement.BringIntoView(); removedAcknowledgement.Focus(); }
                return null;
            }
            validation.IsVisible = false;
            return new PluginApprovalChoice(PluginApprovalKind.ChangeReview, revision, Repair: row,
                ChangeConfiguration: configuration, AcknowledgeChanges: true, AuthorizePermissions: hasRights && rights?.IsChecked == true);
        }
        save.Click += async (_, _) =>
        {
            if (Prepare() is { } choice) await saveAsync(new[] { choice });
        };
        registerChoice(selection, Prepare);
        content.Children.Add(selection);
        content.Children.Add(save);
        Expander technical = new() { Header = PluginChangeReviewCatalog.T("plugins.changeReview.technical"), IsExpanded = false,
            Content = new TextBox { Text = Texts.T("plugins.repair.pluginId", row.PluginId) + "\n" +
                PluginChangeReviewCatalog.T("plugins.changeReview.identities", row.OldCandidateId, row.NewCandidateId ?? "?",
                row.SlotId ?? "?", row.OldExecutionRevision ?? "?", row.NewExecutionRevision ?? "?") + "\n" +
                Texts.T("plugins.repair.paths", row.OldPath ?? "?", row.NewPath ?? "?") + "\n\n" +
                PluginChangeReviewCatalog.T("plugins.changeReview.json") + "\n" + row.ChangeReviewJson,
                IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 260 } };
        content.Children.Add(technical);
        parent.Children.Add(RepairCard(content));
        UpdateSave();
        return offered;
    }
}
