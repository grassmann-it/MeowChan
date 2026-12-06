using System.ComponentModel;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop.Controls;

/// <summary>Updates the text of a popup row in place so live counts preserve focus and selection.</summary>
internal sealed class CountedPopupOption : INotifyPropertyChanged
{
    public string Label { get; private set; } = string.Empty;
    public string? Count { get; private set; }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Update(string label, int? count)
    {
        if (Label != label)
        {
            Label = label;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Label)));
        }
        string? figure = count?.ToString("N0", Texts.Culture);
        if (Count != figure)
        {
            Count = figure;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Count)));
        }
    }

    public override string ToString() => Label;
}
