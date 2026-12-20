using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;
using MeowChan.Desktop;
using MeowChan.Desktop.Controls;

namespace MeowChan;

/// <summary>
/// One labelled choice in the shared "Export…" dialog: the format or the scope.
/// Several options show a drop-down; a single option is plain text, so a fixed choice never looks
/// like an input.
/// </summary>
internal sealed class ExportChoiceField : StackPanel
{
    internal sealed record Option(object Value, string Label)
    {
        public override string ToString() => Label;
    }

    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _fixedSlot;
    private bool _updating;

    internal ExportChoiceField(string name)
    {
        Name = name + "Field";
        Classes.Add("workspace-field");
        _label.Name = name + "Label";
        Box = new ComboBox { Name = name, HorizontalAlignment = HorizontalAlignment.Stretch, MinWidth = 0 };
        Box.SelectionBoxItemTemplate = new FuncDataTemplate<Option>((option, _) =>
            new TrimTipTextBlock { Text = option?.Label });
        Fixed = new TextBlock { Name = name + "Fixed", FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center };
        _fixedSlot = new Border { Child = Fixed,
            [!MinHeightProperty] = new DynamicResourceExtension("Workspace.Layout.ControlHeight.Active") };
        _label.Classes.Add("workspace-field-label");
        AutomationProperties.SetLabeledBy(Box, _label);
        AutomationProperties.SetLabeledBy(Fixed, _label);
        Children.Add(_label);
        Children.Add(Box);
        Children.Add(_fixedSlot);
        Box.SelectionChanged += (_, _) =>
        {
            if (!_updating && Box.SelectedItem is Option option) Chosen?.Invoke(option.Value);
        };
    }

    internal ComboBox Box { get; }
    internal TextBlock Fixed { get; }
    internal TextBlock Label => _label;
    internal object? Value => (Box.SelectedItem as Option)?.Value;
    internal bool IsChoice => Box.IsVisible;

    /// <summary>Raised for a user choice only; refreshing the options never raises it.</summary>
    internal event Action<object>? Chosen;

    internal void Set(string label, IReadOnlyList<Option> options, object? selected, bool enabled)
    {
        _updating = true;
        try
        {
            _label.Text = label;
            // Replace the items only when they changed, so a refresh never closes an open drop-down.
            if (Box.ItemsSource is not IReadOnlyList<Option> current || !current.SequenceEqual(options))
                Box.ItemsSource = options.ToArray();
            IReadOnlyList<Option> shown = (IReadOnlyList<Option>)Box.ItemsSource!;
            int index = -1;
            for (int i = 0; i < shown.Count; i++) if (Equals(shown[i].Value, selected)) { index = i; break; }
            Box.SelectedIndex = index >= 0 ? index : shown.Count > 0 ? 0 : -1;
            bool choice = shown.Count > 1;
            Box.IsVisible = choice;
            Box.IsEnabled = enabled;
            _fixedSlot.IsVisible = Fixed.IsVisible = shown.Count == 1;
            Fixed.Text = shown.Count == 1 ? shown[0].Label : string.Empty;
            IsVisible = shown.Count > 0;
            AutomationProperties.SetName(Box, label);
        }
        finally { _updating = false; }
    }
}
