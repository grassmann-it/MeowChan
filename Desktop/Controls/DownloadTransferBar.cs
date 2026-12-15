using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace MeowChan.Desktop.Controls;

/// <summary>The reserved transfer band below a Downloads row's numeric count.</summary>
public sealed class DownloadTransferBar : Control
{
    public static readonly StyledProperty<int> DoneProperty = AvaloniaProperty.Register<DownloadTransferBar, int>(nameof(Done));
    public static readonly StyledProperty<int> TotalProperty = AvaloniaProperty.Register<DownloadTransferBar, int>(nameof(Total));
    public static readonly StyledProperty<bool> PausedProperty = AvaloniaProperty.Register<DownloadTransferBar, bool>(nameof(Paused));
    public static readonly StyledProperty<IBrush?> AccentProperty = AvaloniaProperty.Register<DownloadTransferBar, IBrush?>(nameof(Accent));
    public static readonly StyledProperty<IBrush?> MutedProperty = AvaloniaProperty.Register<DownloadTransferBar, IBrush?>(nameof(Muted));

    public static readonly StyledProperty<IBrush?> CompleteProperty = AvaloniaProperty.Register<DownloadTransferBar, IBrush?>(nameof(Complete));
    public static readonly StyledProperty<IBrush?> TrackProperty = AvaloniaProperty.Register<DownloadTransferBar, IBrush?>(nameof(Track));

    static DownloadTransferBar() =>
        AffectsRender<DownloadTransferBar>(DoneProperty, TotalProperty, PausedProperty, AccentProperty, MutedProperty, CompleteProperty, TrackProperty);

    public int Done { get => GetValue(DoneProperty); set => SetValue(DoneProperty, value); }
    public int Total { get => GetValue(TotalProperty); set => SetValue(TotalProperty, value); }
    public bool Paused { get => GetValue(PausedProperty); set => SetValue(PausedProperty, value); }
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public IBrush? Muted { get => GetValue(MutedProperty); set => SetValue(MutedProperty, value); }

    public IBrush? Complete { get => GetValue(CompleteProperty); set => SetValue(CompleteProperty, value); }
    public IBrush? Track { get => GetValue(TrackProperty); set => SetValue(TrackProperty, value); }

    internal static (Rect Track, Rect Fill) Rectangles(Size size, int done, int total)
    {
        double fraction = total > 0 ? (double)Math.Clamp(done, 0, total) / total : 0;
        return (new Rect(size), new Rect(0, 0, size.Width * fraction, size.Height));
    }

    public override void Render(DrawingContext context)
    {
        var bars = Rectangles(Bounds.Size, Done, Total);
        if (Track is { } track) context.FillRectangle(track, bars.Track);
        IBrush? fill = Total > 0 && Done >= Total ? Complete : Paused ? Muted : Accent;
        if (bars.Fill.Width > 0 && fill is not null)
            context.FillRectangle(fill, bars.Fill);
    }
}
