using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

public partial class MainWindow
{
    private StackPanel? _admissionProblemTools;
    private CheckBox? _admissionProblemsOnlyBox;
    private Button? _admissionPutBackButton;
    private bool _admissionProblemsOnly;
    private string? _admissionSubmittedInput;
    private bool _admissionProblemToolsSyncing;

    internal StackPanel? AdmissionProblemToolsForTests => _admissionProblemTools;

    private static bool IsRejectedAdmission(AdmissionFeedback item) => !item.Opened && item.Status is not (AdmissionStatus.Added or AdmissionStatus.AlreadyPresent);

    private void InitializeAdmissionProblemTools()
    {
        _admissionProblemsOnlyBox = new CheckBox { Name = "AdmissionProblemsOnly", VerticalAlignment = VerticalAlignment.Center };
        _admissionProblemsOnlyBox.IsCheckedChanged += (_, _) =>
        {
            if (_admissionProblemToolsSyncing) return;
            _admissionProblemsOnly = _admissionProblemsOnlyBox.IsChecked == true;
            RefreshAdmissionReport();
        };
        _admissionPutBackButton = new Button { Name = "AdmissionPutBack", Classes = { "subtle", "stretch-action" }, IsVisible = false };
        _admissionPutBackButton.Click += (_, _) => PutRejectedBackIntoField();
        EqualWidthWrapPanel actions = new() { Children = { _admissionPutBackButton, _copyAdmissionReport } };
        _admissionProblemTools = new StackPanel
        {
            Name = "AdmissionProblemTools", Spacing = WorkspaceMetrics.Space4, Children = { _admissionProblemsOnlyBox, actions }
        };
    }

    /// <summary>Shows or hides the two tools for the finished results and refreshes their language.</summary>
    private void RefreshAdmissionProblemTools(int rejected, int total)
    {
        if (_admissionProblemTools == null || _admissionProblemsOnlyBox == null || _admissionPutBackButton == null) return;
        // A filter choice only lives while there is something to filter: new results start unfiltered.
        if (rejected == 0 || rejected >= total) _admissionProblemsOnly = false;
        _admissionPutBackButton.IsVisible = rejected > 0;
        // Nothing to filter out when every result is a problem: the box would change nothing.
        _admissionProblemsOnlyBox.IsVisible = rejected > 0 && rejected < total;
        _admissionProblemToolsSyncing = true;
        try { _admissionProblemsOnlyBox.IsChecked = _admissionProblemsOnly && _admissionProblemsOnlyBox.IsVisible; }
        finally { _admissionProblemToolsSyncing = false; }
        _admissionProblemsOnlyBox.Content = Texts.T("admission.problemsOnly", rejected);
        AutomationProperties.SetName(_admissionProblemsOnlyBox, Texts.T("admission.problemsOnly", rejected));
        _admissionPutBackButton.Content = Texts.T("admission.putBack");
        CommandBindings.EnsureIconBeforeText(_admissionPutBackButton, "corner-up-left", wrapLabel: true);
        AutomationProperties.SetName(_admissionPutBackButton, Texts.T("admission.putBack"));
    }

    private void PutRejectedBackIntoField()
    {
        if (_isClosing) return;
        IReadOnlyList<string> rejected = AdmissionProblemPlan.RejectedUrls(_admissionResults.Select(item => (item.Url, IsRejectedAdmission(item))));
        if (rejected.Count == 0) return;
        _admissionFlyout.Hide();
        TextBox field = UrlInput;
        field.Text = AdmissionProblemPlan.FieldText(field.Text, _admissionSubmittedInput, rejected);
        field.Focus();
        field.CaretIndex = field.Text?.Length ?? 0;
    }
}
