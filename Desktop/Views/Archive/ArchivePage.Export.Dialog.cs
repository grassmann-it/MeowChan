using System;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;
using MeowChan.Desktop.WorkViews;

namespace MeowChan;

public partial class ArchivePage
{
    private readonly NameScope _exportNames = new();
    private Border? _exportCard;
    private Control? _exportOrigin;
    private TopLevel? _exportTopLevel;
    // Programmatically built controls live in their own scope. The XAML page
    // scope is already complete when this lazy dialog is first opened.
    internal T? FindControl<T>(string name) where T : Control =>
        _exportNames.Find<T>(name) ?? ControlExtensions.FindControl<T>(this, name);
    private bool _exportWasUpdating;
    private void ShowExportDialog()
    {
        bool opening = !ArchiveExportDialog.IsVisible;
        ArchiveExportDialog.IsVisible = true;
        // R13: the extras section starts in its view's state each time the dialog opens; a switch inside the open dialog keeps it.
        if (opening && _exportCard != null)
        {
            ApplyExportOptionsView();
            Control<Expander>("ArchiveExportLegacySection").IsExpanded = false;
        }
        ResizeExportDialog();
        if (_exportCard != null) MeowChan.Desktop.Commands.LegacyCommandAdapters.Register(_exportCard);
        if (_exportTopLevel != null) return;
        TopLevel? top = _exportTopLevel = TopLevel.GetTopLevel(ArchiveExportDialog) ?? TopLevel.GetTopLevel(this);
        top?.AddHandler(PointerPressedEvent, ExportModalPointer, RoutingStrategies.Tunnel);
        top?.AddHandler(KeyDownEvent, ExportModalKey, RoutingStrategies.Tunnel);
    }
    private WorkView? _exportOptionsView;

    // Format, scope, target and media stay direct in every view; updating a previous export folds (WorkViewPolicy.Dialogs).
    // R13: the section takes its view's state when the dialog opens and when the view changes; R6: an update opens it.
    private void ApplyExportOptionsView()
    {
        _exportOptionsView = ArchiveWorkView;
        _exportWasUpdating = UpdatingExport;
        WorkViewPresenter.ApplyExpander(Control<Expander>("ArchiveExportMoreOptions"), ArchiveWorkView, viewChanged: true,
            nonDefaultState: _exportWasUpdating);
    }

    private void RefreshExportOptionsForView()
    {
        if (_exportCard != null && ArchiveExportDialog.IsVisible && _exportOptionsView != ArchiveWorkView) ApplyExportOptionsView();
    }

    // R6: an update in progress (its backup choice and the replaced target) is shown, whatever the view folded.
    private void OpenExportOptionsForUpdate()
    {
        bool updating = UpdatingExport;
        if (updating && !_exportWasUpdating) Control<Expander>("ArchiveExportMoreOptions").IsExpanded = true;
        _exportWasUpdating = updating;
    }

    private void EndExportDialog()
    {
        if (_exportCard != null)
        {
            Control<Ursa.Controls.LoadingIcon>("ArchiveExportLoading").IsLoading = false;
            Control<Ursa.Controls.LoadingIcon>("ArchiveExportLoading").IsVisible = false;
        }
        _exportLookupCancellation?.Cancel();
        _exportTopLevel?.RemoveHandler(PointerPressedEvent, ExportModalPointer);
        _exportTopLevel?.RemoveHandler(KeyDownEvent, ExportModalKey);
        _exportTopLevel = null;
    }
    private T ExportName<T>(T control, string name) where T : Control
    {
        control.Name = name;
        _exportNames.Register(name, control);
        return control;
    }
    private void EnsureExportDialog()
    {
        if (_exportCard != null) return;
        StackPanel content = new() { Spacing = WorkspaceMetrics.Space12 };
        TextBlock title = ExportName(new TextBlock { TextWrapping = TextWrapping.Wrap }, "ArchiveExportTitle");
        title.Classes.Add("dialog-title");
        TextBlock compactScope = ExportName(new TextBlock { TextWrapping = TextWrapping.Wrap }, "ArchiveExportScopeCompact");
        compactScope.Classes.Add("workspace-meta");
        TextBlock fixedScope = ExportName(new TextBlock { TextWrapping = TextWrapping.Wrap, Classes = { "workspace-meta" } },
            "ArchiveExportFixedScope");
        TextBlock summary = ExportName(new TextBlock { TextWrapping = TextWrapping.Wrap }, "ArchiveExportSummary");
        summary.Classes.Add("workspace-meta");
        Expander scopeDetails = ExportName(new Expander { Content = summary, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch }, "ArchiveExportScopeDetails");
        TextBlock contentLabel = ExportName(new TextBlock(), "ArchiveExportContentLabel");
        Button hint = ExportName(new Button(), "ArchiveExportHint");
        content.Children.Add(ExportSection(contentLabel, new StackPanel { Spacing = WorkspaceMetrics.Space4,
            Children = { BuildExportChoices(compactScope), fixedScope, scopeDetails } }, hint));

        TextBlock targetLabel = ExportName(new TextBlock(), "ArchiveExportTargetLabel");
        TextBox destination = ExportName(new TextBox { MaxLength = 32768 }, "ArchiveExportDestination");
        AutomationProperties.SetLabeledBy(destination, targetLabel);
        destination.PropertyChanged += (_, change) => { if (change.Property == TextBox.TextProperty) OnExportDestinationEdited(destination); };
        Button browse = ExportName(new Button { MaxWidth = 160 }, "ArchiveExportBrowse");
        IconButtons.WithText(browse, "folder");
        browse.VerticalAlignment = VerticalAlignment.Stretch;
        browse.Click += OnExportBrowse;
        Grid targetRow = new()
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
            Children = { destination, browse }
        };
        Grid.SetColumn(browse, 1);
        content.Children.Add(ExportName(ExportSection(targetLabel, targetRow), "ArchiveExportTargetSection"));

        TextBlock optionsLabel = ExportName(new TextBlock(), "ArchiveExportOptionsLabel");
        Button webCopy = ExportName(new Button(), "ArchiveExportWebCopy");
        CheckBox media = ExportName(new CheckBox
        {
            IsChecked = true,
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = Brushes.Transparent,
            Content = new TextBlock { TextWrapping = TextWrapping.Wrap }
        }, "ArchiveExportMedia");
        StackPanel extras = new() { Spacing = WorkspaceMetrics.Space8 };
        TextBlock historyLabel = ExportName(new TextBlock { TextWrapping = TextWrapping.Wrap }, "ArchiveExportHistoryLabel");
        historyLabel.Classes.Add("workspace-field-label");
        extras.Children.Add(historyLabel);
        ComboBox previous = ExportName(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch }, "ArchiveExportHistory");
        AutomationProperties.SetLabeledBy(previous, historyLabel);
        previous.SelectionChanged += (_, _) => UpdateExportMode();
        extras.Children.Add(previous);
        WrapPanel modes = new() { Orientation = Orientation.Horizontal, ItemSpacing = WorkspaceMetrics.Space12, LineSpacing = WorkspaceMetrics.Space8 };
        // Unnamed radios are grouped by their shared parent, including while the dialog is detached.
        RadioButton fresh = ExportName(new RadioButton { IsChecked = true }, "ArchiveExportNew");
        RadioButton update = ExportName(new RadioButton(), "ArchiveExportUpdate");
        fresh.IsCheckedChanged += (_, _) => UpdateExportMode();
        update.IsCheckedChanged += (_, _) => UpdateExportMode();
        modes.Children.Add(fresh); modes.Children.Add(update); extras.Children.Add(modes);
        // Actions keep their natural width, left-aligned, and wrap into a further line in a narrow window (ApplyExportActionLabel
        // wraps a long label inside the constrained button).
        Button prior = ExportName(new Button(), "ArchiveExportPrevious"); prior.Click += OnExportPrevious;
        Button associate = ExportName(new Button(), "ArchiveExportAssociate"); associate.Click += OnExportAssociate;
        extras.Children.Add(ExportActionGroup(prior, associate));
        CheckBox backup = ExportName(new CheckBox { Content = new TextBlock { TextWrapping = TextWrapping.Wrap } }, "ArchiveExportBackup");
        extras.Children.Add(backup);
        Expander moreOptions = ExportName(new Expander { Content = extras, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch }, "ArchiveExportMoreOptions");
        WorkViewElement.SetId(moreOptions, "dialogs.export.options");

        StackPanel legacyContent = new() { Spacing = WorkspaceMetrics.Space8 };
        Button legacyFind = ExportName(new Button(), "ArchiveExportLegacyFind"); legacyFind.Click += OnExportLegacyFind;
        legacyContent.Children.Add(ExportActionGroup(legacyFind));
        ComboBox legacy = ExportName(new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch }, "ArchiveExportLegacy");
        legacy.SelectionChanged += (_, _) => UpdateExportActions(); legacyContent.Children.Add(legacy);
        Button legacyAssociate = ExportName(new Button(), "ArchiveExportLegacyAssociate"); legacyAssociate.Click += OnExportLegacyAssociate;
        legacyContent.Children.Add(ExportActionGroup(legacyAssociate));
        Expander legacyOptions = ExportName(new Expander { Content = legacyContent, HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch }, "ArchiveExportLegacySection");
        StackPanel optionsBody = new() { Spacing = WorkspaceMetrics.Space8, Children = { media, moreOptions, legacyOptions } };
        content.Children.Add(ExportName(ExportSection(optionsLabel, optionsBody, webCopy), "ArchiveExportOptionsSection"));
        Grid statusLine = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8 };
        statusLine.Children.Add(ExportName(new Ursa.Controls.LoadingIcon { Width = 16, Height = 16, IsVisible = false, Focusable = false }, "ArchiveExportLoading"));
        TextBlock status = ExportName(new TextBlock { TextWrapping = TextWrapping.Wrap }, "ArchiveExportStatus");
        AutomationProperties.SetLiveSetting(status, AutomationLiveSetting.Polite);
        statusLine.Children.Add(status); Grid.SetColumn(status, 1);
        TextBlock error = ExportName(new TextBlock { TextWrapping = TextWrapping.Wrap }, "ArchiveExportError");
        error.Classes.Add("workspace-error");
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Assertive);
        MeowChan.Desktop.Controls.WorkspaceBanner errorBanner = ExportName(new MeowChan.Desktop.Controls.WorkspaceBanner { Type = Avalonia.Controls.Notifications.NotificationType.Error,
            IsVisible = false,
            Child = new ScrollViewer { Content = error, MaxHeight = 120, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled } }, "ArchiveExportErrorBanner");
        // MD4 overlay header: the title, then the cross alone at the right edge (end slot) like a dialog's. The cross is the footer Close's twin: it
        // runs the same OnExportClose, so while an export runs it cancels it, exactly as the footer button and Escape do.
        Button headerClose = ExportName(new Button { Classes = { "bar-flat" } }, "ArchiveExportHeaderClose"); headerClose.Click += OnExportClose;
        Control header = OverlayFrame.Header(title, headerClose, Texts.T("action.close"));
        Button close = ExportName(new Button(), "ArchiveExportClose"); close.Click += OnExportClose;
        Button open = ExportName(new Button(), "ArchiveExportOpen"); MeowChan.Desktop.Controls.IconButtons.WithText(open, "folder"); open.Click += OnExportOpen;
        Button start = ExportName(new Button(), "ArchiveExportStart"); start.Click += OnExportStart;
        close.Classes.Add("subtle"); start.Classes.Add("primary");
        ScrollViewer footerStatus = ExportName(new ScrollViewer { Content = statusLine, MaxHeight = 140,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, IsVisible = false }, "ArchiveExportFooterStatus");
        Border footer = DialogFooter.Build(start, [close], footerStatus, statusAbove: true, leading: [open]);
        // The title and actions stay in place while sections scroll in the dialog body.
        Grid body = MeowChan.Desktop.Controls.DialogFrame.Build(header, DialogFrame.Body(content), footer, errorBanner);
        // E5: the in-window modal card (overlay fill, outline, radius 0, overlay shadow, no inset of its own) on the page's Workspace.Scrim.
        _exportCard = new Border { Child = body, MaxWidth = 680, Padding = default, ClipToBounds = true, Margin = new Thickness(WorkspaceMetrics.SectionInset),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
        NameScope.SetNameScope(_exportCard, _exportNames);
        _exportNames.Complete();
        _exportCard.Classes.Add("workspace-overlay"); _exportCard.Classes.Add("workspace-modal-card"); // the DialogFrame inside carries its own insets
        KeyboardNavigation.SetTabNavigation(_exportCard, KeyboardNavigationMode.Cycle);
        _exportCard.AddHandler(KeyDownEvent, OnExportKeyDown, RoutingStrategies.Tunnel);
        Border overlay = ArchiveExportDialog;
        overlay.Child = _exportCard;
        // The reader and its overlay may be hosted outside this (hidden) page.
        overlay.SizeChanged += (_, _) => ResizeExportDialog();
        ResizeExportDialog();
    }

    private static Control ExportSection(TextBlock heading, Control body, Button? info = null)
    {
        heading.Classes.Add("section-title");
        heading.TextWrapping = TextWrapping.Wrap;
        heading.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetHeadingLevel(heading, 2);
        Control sectionHeading = heading;
        if (info != null)
        {
            Grid row = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = WorkspaceMetrics.Space8,
                Children = { heading, info } };
            Grid.SetColumn(info, 1);
            sectionHeading = row;
            ViewportToolTip.SetLazyText(info, string.Empty);
            info.Click += (_, _) => ToolTip.SetIsOpen(info, true);
        }
        return DialogSections.Section(null, new StackPanel { Spacing = WorkspaceMetrics.Space8, Children = { sectionHeading, body } });
    }

    private static void LocalizeExportInfo(Button info, string topic, string text)
    {
        IconButtons.Apply(info, "info", Texts.T("help.button.name", topic));
        ToolTip.SetTip(info, text);
        AutomationProperties.SetHelpText(info, text);
    }
    private void ResizeExportDialog()
    {
        if (_exportCard == null) return;
        Border overlay = ArchiveExportDialog;
        double available = overlay.Bounds.Height;
        if (available <= 0) available = (overlay.Parent as Control)?.Bounds.Height ?? 0;
        if (available <= 0) available = TopLevel.GetTopLevel(overlay)?.ClientSize.Height ?? 0;
        _exportCard.MaxHeight = Math.Max(100, available - 48);
    }
    private void ExportModalPointer(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Control control && _exportCard != null && !IsExportChild(control)) e.Handled = true;
    }
    private bool IsExportChild(Control control)
    {
        for (StyledElement? current = control; current != null; current = current.Parent)
            if (ReferenceEquals(current, _exportCard)) return true;
        return false;
    }
    private void ExportModalKey(object? sender, KeyEventArgs e)
    {
        if (MeowChan.Desktop.Controls.OverlayFrame.TryHandleEscape(e, () => OnExportClose(sender, e))) return;
        if (e.Source is Control control && !IsExportChild(control))
        { e.Handled = true; Control<Button>("ArchiveExportClose").Focus(); }
    }
    // Left-aligned actions at their natural width; they wrap into further lines in a narrow window (R15, no full-width stretched buttons).
    private static WrapPanel ExportActionGroup(params Button[] buttons)
    {
        WrapPanel group = new() { HorizontalAlignment = HorizontalAlignment.Left };
        group.Classes.Add("workspace-tool-group");
        foreach (Button button in buttons) group.Children.Add(button);
        return group;
    }
    // Keep the same text presenter on language refresh. The label wraps inside the button, whose width the wrap panel constrains,
    // leaving height free for every line.
    internal static void ApplyExportActionLabel(Button button, string label)
    {
        button.HorizontalAlignment = HorizontalAlignment.Stretch;
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        if (button.Content is not TextBlock text)
        {
            text = new TextBlock();
            button.Content = text;
        }
        text.Text = label;
        text.TextAlignment = TextAlignment.Center;
        text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.None;
        AutomationProperties.SetName(button, label);
    }
    private void LocalizeExport()
    {
        if (_exportCard == null) return;
        RenderExportStatusText();
        RenderExportErrorText();
        UpdateExportSummary();
        string content = Texts.T("export.content");
        string options = Texts.T("export.options");
        Control<TextBlock>("ArchiveExportContentLabel").Text = content;
        Control<TextBlock>("ArchiveExportTargetLabel").Text = Texts.T("export.target");
        Control<TextBlock>("ArchiveExportOptionsLabel").Text = options;
        Control<Expander>("ArchiveExportScopeDetails").Header = Texts.T("export.scopeDetails");
        Control<TextBlock>("ArchiveExportTitle").Text = Texts.T("export.dialog.title");
        LocalizeExportInfo(Control<Button>("ArchiveExportHint"), content, Texts.T(_exportFormat == ExportFormat.LinkList ? "export.link.hint"
            : _exportAllResults ? "export.resultsHint" : IsCollectionExport ? "export.collectionHint" : "export.hint"));
        LocalizeExportInfo(Control<Button>("ArchiveExportWebCopy"), options, Texts.T("export.webCopy"));
        Control<TextBlock>("ArchiveExportHistoryLabel").Text = Texts.T("export.history");
        ComboBox history = Control<ComboBox>("ArchiveExportHistory");
        string historyHint = Texts.T(IsCollectionExport ? "export.collectionKnown" : "export.known");
        ToolTip.SetTip(history, historyHint);
        AutomationProperties.SetHelpText(history, historyHint);
        Control<RadioButton>("ArchiveExportNew").Content = Texts.T("export.new");
        Control<RadioButton>("ArchiveExportUpdate").Content = Texts.T("export.update");
        Control<Expander>("ArchiveExportMoreOptions").Header = Texts.T("workview.moreOptions");
        Control<Expander>("ArchiveExportLegacySection").Header = Texts.T("export.older");
        ApplyExportActionLabel(Control<Button>("ArchiveExportLegacyFind"), Texts.T("export.legacyFind"));
        ApplyExportActionLabel(Control<Button>("ArchiveExportLegacyAssociate"), Texts.T("export.legacyAssociate"));
        ApplyExportActionLabel(Control<Button>("ArchiveExportPrevious"), Texts.T("export.previous"));
        ApplyExportActionLabel(Control<Button>("ArchiveExportAssociate"), Texts.T("export.associate"));
        CheckBox backup = Control<CheckBox>("ArchiveExportBackup");
        string preserve = Texts.T("export.preserve");
        string backupHint = Texts.T("export.backupHint");
        ((TextBlock)backup.Content!).Text = preserve;
        AutomationProperties.SetName(backup, preserve);
        AutomationProperties.SetHelpText(backup, backupHint);
        ToolTip.SetTip(backup, backupHint);
        CheckBox media = Control<CheckBox>("ArchiveExportMedia");
        string mediaLabel = Texts.T("archive.exportMedia");
        ((TextBlock)media.Content!).Text = mediaLabel;
        AutomationProperties.SetName(media, mediaLabel);
        Button browse = Control<Button>("ArchiveExportBrowse");
        browse.Content = Texts.T("settings.browse");
        ToolTip.SetTip(browse, Texts.T("archive.exportBrowse"));
        AutomationProperties.SetName(browse, Texts.T("archive.exportBrowse"));
        string close = Texts.T(_exportRunning && !_exportFinalizing ? "archive.exportCancel" : "action.close");
        Control<Button>("ArchiveExportClose").Content = close;
        MeowChan.Desktop.Controls.OverlayFrame.MakeClose(Control<Button>("ArchiveExportHeaderClose"), close);
        Control<Button>("ArchiveExportOpen").Content = Texts.T("action.openFolder");
        ToolTip.SetTip(Control<Button>("ArchiveExportOpen"), Texts.T("export.openHint")); ToolTip.SetShowOnDisabled(Control<Button>("ArchiveExportOpen"), true);
        Control<Button>("ArchiveExportStart").Content = Texts.T(_exportFormat == ExportFormat.LinkList ? "export.link.review" : "archive.exportStart");
    }
}
