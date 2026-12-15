using System.ComponentModel;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Data;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>Updates the text of a popup row in place so live counts preserve focus and selection.</summary>
internal sealed class CountedPopupOption : INotifyPropertyChanged
{
    public string Label { get; private set; } = string.Empty;
    public string? Count { get; private set; }
    public string Summary => Count is { } count ? Label + " " + count : Label;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Update(string label, int? count)
    {
        bool changed = Label != label;
        if (changed)
        {
            Label = label;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
        }
        string? figure = count?.ToString("N0", Texts.Culture);
        if (Count != figure)
        {
            Count = figure;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
            changed = true;
        }
        if (changed) PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Summary)));
    }

    internal void BindMenuItem(MenuItem item)
    {
        item.Bind(MenuItem.HeaderProperty, new Binding(nameof(Label)) { Source = this });
        item.Bind(CascadingMenu.CurrentValueProperty, new Binding(nameof(Count)) { Source = this });
        item.Bind(AutomationProperties.NameProperty, new Binding(nameof(Summary)) { Source = this });
    }

    public override string ToString() => Label;
}
