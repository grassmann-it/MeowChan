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

    static DownloadTransferBar() =>
        AffectsRender<DownloadTransferBar>(DoneProperty, TotalProperty, PausedProperty, AccentProperty, MutedProperty);

    public int Done { get => GetValue(DoneProperty); set => SetValue(DoneProperty, value); }
    public int Total { get => GetValue(TotalProperty); set => SetValue(TotalProperty, value); }
    public bool Paused { get => GetValue(PausedProperty); set => SetValue(PausedProperty, value); }
    public IBrush? Accent { get => GetValue(AccentProperty); set => SetValue(AccentProperty, value); }
    public IBrush? Muted { get => GetValue(MutedProperty); set => SetValue(MutedProperty, value); }

    internal static (Rect Track, Rect Fill)? Rectangles(Size size, int done, int total)
    {
        if (total <= 0 || done >= total) return null;
        Rect track = new(size);
        return (track, new Rect(0, 0, size.Width * Math.Max(0, done) / total, size.Height));
    }

    public override void Render(DrawingContext context)
    {
        if (Rectangles(Bounds.Size, Done, Total) is not { } bars) return;
        if (Muted is { } track)
        {
            using var opacity = context.PushOpacity(0.12);
            context.FillRectangle(track, bars.Track);
        }
        if (bars.Fill.Width > 0 && (Paused ? Muted : Accent) is { } fill)
            context.FillRectangle(fill, bars.Fill);
    }
}
