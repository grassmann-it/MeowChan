using System;
using System.Text.Json;
using System.Text.Json.Serialization;
using MeowChan.Desktop.Controls.Docking;

namespace MeowChan;

[JsonConverter(typeof(MediaSidebarPlacementConverter))]
// Right was the stored fixed-side choice before Tagging could choose its own edge.
public enum MediaSidebarPlacement { Auto, Right, Bottom, Left, FixedRight, Top }

internal sealed class MediaSidebarPlacementConverter : JsonConverter<MediaSidebarPlacement>
{
    public override bool HandleNull => true;

    public override MediaSidebarPlacement Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String && Enum.TryParse(reader.GetString(), ignoreCase: true, out MediaSidebarPlacement placement)
            && Enum.IsDefined(placement)) return placement;
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int value)
            && Enum.IsDefined((MediaSidebarPlacement)value)) return (MediaSidebarPlacement)value;
        reader.Skip();
        return MediaSidebarPlacement.Auto;
    }

    public override void Write(Utf8JsonWriter writer, MediaSidebarPlacement value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString());
}

internal enum AdaptiveMediaDockSlot { None, Side, Bottom, Top }

internal readonly record struct AdaptiveMediaDockPlan(
    AdaptiveMediaDockSlot Slot,
    bool CollapsedByWidth,
    bool CollapsedByHeight,
    double BottomHeight)
{
    internal bool IsShown => Slot != AdaptiveMediaDockSlot.None;
    internal bool IsSide => Slot == AdaptiveMediaDockSlot.Side;
    internal bool IsBottom => Slot == AdaptiveMediaDockSlot.Bottom;
    internal bool IsTop => Slot == AdaptiveMediaDockSlot.Top;
    internal bool IsHorizontal => Slot is AdaptiveMediaDockSlot.Top or AdaptiveMediaDockSlot.Bottom;
    internal bool IsCollapsed => CollapsedByWidth || CollapsedByHeight;
}

/// <summary>
/// Shared, pure dock-placement rule for media sidebars (Media page, Archive/Reader, Tagging, Booru):
/// docks on the side while horizontal room suffices (with hysteresis), otherwise docks at the bottom while vertical
/// room suffices for content + grip + compact dock (with hysteresis), and hides only when neither fits or the user
/// explicitly closed the sidebar.
/// </summary>
internal enum AdaptiveMediaDockKeyStep { Default, Maximum, Minimum, Grow, Shrink }

internal sealed class AdaptiveMediaDockState
{
    internal bool? WasOnSide { get; set; }
    internal bool? WasAtBottom { get; set; }
    internal double? DragBottomHeight { get; set; }
    internal double DragOrigin { get; set; }
    internal double AppliedBottomHeight { get; set; } = double.NaN;

    internal AdaptiveMediaDockPlan Resolve(
        bool panelEnabled,
        MediaSidebarPlacement placement,
        double hostWidth,
        double nominalSideWidth,
        double hardMinimumSideWidth,
        double availableHeight,
        int savedBottomHeight,
        bool recordHistory = true,
        double contentMinimumHeight = AdaptiveMediaDockRules.ContentMinimumHeight,
        int heightPercent = Config.MediaDockAutoHeightPercentDefault,
        bool manualHeight = false)
    {
        AdaptiveMediaDockPlan plan = AdaptiveMediaDockRules.Resolve(
            panelEnabled,
            placement,
            hostWidth,
            nominalSideWidth,
            hardMinimumSideWidth,
            availableHeight,
            DragBottomHeight ?? AdaptiveMediaDockRules.PreferredHeight(savedBottomHeight, manualHeight, availableHeight, heightPercent),
            WasOnSide,
            WasAtBottom,
            contentMinimumHeight);
        if (recordHistory && panelEnabled)
        {
            if (double.IsFinite(hostWidth) && hostWidth > 0)
                WasOnSide = plan.IsSide;
            if (double.IsFinite(availableHeight) && availableHeight > 0)
                WasAtBottom = plan.IsHorizontal ? true : plan.CollapsedByHeight ? false : null;
        }
        return plan;
    }

    internal void ClearDrag() => DragBottomHeight = null;

    internal void ResetAppliedBottom()
    {
        DragBottomHeight = null;
        AppliedBottomHeight = double.NaN;
    }

    internal double CurrentBottomHeight(int fallback) =>
        double.IsFinite(AppliedBottomHeight) && AppliedBottomHeight > 0 ? AppliedBottomHeight : fallback;
}

internal static class AdaptiveMediaDockRules
{
    internal const double WidthHysteresis = 32;
    internal const double HeightHysteresis = 16;
    internal const double GripHeight = DetailsDockRules.Grip;
    internal const int BottomHeightDefault = 340;
    internal const int BottomHeightMinimum = (int)DetailsDockRules.CompactHeight;
    internal const int BottomHeightMaximum = 1200;
    internal const double ContentMinimumHeight = 296;
    internal const double MinimumHeaderFallbackHeight = 36;
    internal const double HorizontalContentMinimumWidth = 480;
    internal const double HorizontalContentReturnRoom = 8;
    internal const double KeyStep = DetailsDockRules.KeyStep;

    internal static bool FitsHorizontalContent(double width, bool? currentlyHorizontal,
        double minimumWidth = HorizontalContentMinimumWidth)
    {
        if (!double.IsFinite(width) || width <= 0) return currentlyHorizontal ?? false;
        return width >= minimumWidth + (currentlyHorizontal == false ? HorizontalContentReturnRoom : 0);
    }

    /// <summary>
    /// Width threshold for side placement with hysteresis, never below <paramref name="hardMinimumSideWidth"/>.
    /// </summary>
    internal static double SideWidthThreshold(double nominalSideWidth, double hardMinimumSideWidth, bool? currentlyOnSide = null)
    {
        double minimum = Math.Max(0, hardMinimumSideWidth);
        double nominal = Math.Max(minimum, nominalSideWidth);
        return currentlyOnSide switch
        {
            false => nominal + WidthHysteresis,
            true => Math.Max(minimum, nominal - WidthHysteresis),
            null => nominal
        };
    }

    /// <summary>
    /// Whether the host is wide enough for side placement, keeping the current decision inside the hysteresis band.
    /// An unmeasured width (&lt;= 0 or non-finite) counts as fitting unless a previous decision exists.
    /// </summary>
    internal static bool FitsOnSide(double hostWidth, double nominalSideWidth, double hardMinimumSideWidth, bool? currentlyOnSide = null)
    {
        if (!double.IsFinite(hostWidth) || hostWidth <= 0) return currentlyOnSide ?? true;
        return hostWidth >= SideWidthThreshold(nominalSideWidth, hardMinimumSideWidth, currentlyOnSide);
    }

    /// <summary>
    /// Height threshold for bottom-dock placement with hysteresis (content minimum + grip + minimum dock height).
    /// </summary>
    internal static double BottomHeightThreshold(double contentMinimumHeight = ContentMinimumHeight, bool? currentlyAtBottom = null)
    {
        double content = Math.Max(0, contentMinimumHeight);
        double nominal = content + GripHeight + BottomHeightMinimum;
        double floor = Math.Max(120, content - HeightHysteresis) + GripHeight + BottomHeightMinimum;
        return currentlyAtBottom switch
        {
            false => nominal + HeightHysteresis,
            true => Math.Max(floor, nominal - HeightHysteresis),
            null => nominal
        };
    }

    /// <summary>
    /// Whether the available content+dock height suffices to show the bottom dock without starving the list/grid.
    /// An unmeasured height (&lt;= 0 or non-finite) counts as fitting unless a previous decision exists.
    /// </summary>
    internal static bool FitsAtBottom(double availableHeight, double contentMinimumHeight = ContentMinimumHeight, bool? currentlyAtBottom = null)
    {
        if (!double.IsFinite(availableHeight) || availableHeight <= 0) return currentlyAtBottom ?? true;
        return availableHeight >= BottomHeightThreshold(contentMinimumHeight, currentlyAtBottom);
    }

    internal static int ClampBottomHeight(double height) => double.IsFinite(height)
        ? (int)Math.Clamp(Math.Round(height), BottomHeightMinimum, BottomHeightMaximum)
        : BottomHeightDefault;

    internal static double MaximumBottomHeight(double availableHeight, double contentMinimumHeight = ContentMinimumHeight)
    {
        if (!double.IsFinite(availableHeight) || availableHeight <= 0) return BottomHeightMaximum;
        double room = availableHeight - Math.Max(0, contentMinimumHeight) - GripHeight;
        return Math.Clamp(room, BottomHeightMinimum, BottomHeightMaximum);
    }

    // Existing profiles wrote 340 even for untouched docks. A manual flag distinguishes a
    // deliberate drag to exactly that value. All other saved heights remain absolute.
    internal static int PreferredHeight(int saved, bool manual, double availableHeight, int percent) =>
        manual || saved != BottomHeightDefault || !double.IsFinite(availableHeight) || availableHeight <= 0
            ? saved : ClampBottomHeight(availableHeight * percent / 100);

    internal static double EffectiveBottomHeight(double desiredHeight, double availableHeight, double contentMinimumHeight = ContentMinimumHeight) =>
        Math.Clamp(ClampBottomHeight(desiredHeight), BottomHeightMinimum, MaximumBottomHeight(availableHeight, contentMinimumHeight));

    internal static int StepBottomHeight(
        AdaptiveMediaDockKeyStep step,
        double currentHeight,
        double availableHeight,
        double contentMinimumHeight = ContentMinimumHeight)
    {
        double target = step switch
        {
            AdaptiveMediaDockKeyStep.Default => BottomHeightDefault,
            AdaptiveMediaDockKeyStep.Maximum => MaximumBottomHeight(availableHeight, contentMinimumHeight),
            AdaptiveMediaDockKeyStep.Minimum => BottomHeightMinimum,
            AdaptiveMediaDockKeyStep.Grow => EffectiveBottomHeight(currentHeight + KeyStep, availableHeight, contentMinimumHeight),
            AdaptiveMediaDockKeyStep.Shrink => EffectiveBottomHeight(currentHeight - KeyStep, availableHeight, contentMinimumHeight),
            _ => BottomHeightDefault
        };
        return ClampBottomHeight(target);
    }

    /// <summary>
    /// Available height below an optional header row. Before the first measure pass, a visible header reserves at least one input row.
    /// </summary>
    internal static double AvailableVerticalRoom(double hostHeight, double headerHeight, bool headerVisible)
    {
        if (!double.IsFinite(hostHeight) || hostHeight <= 0) return 0;
        double reserved = !headerVisible ? 0
            : double.IsFinite(headerHeight) && headerHeight > 0 ? headerHeight : MinimumHeaderFallbackHeight;
        return Math.Max(0, hostHeight - reserved);
    }

    /// <summary>
    /// Resolves where the media sidebar docks: None (off or insufficient room), Side, or Bottom.
    /// </summary>
    internal static AdaptiveMediaDockPlan Resolve(
        bool panelEnabled,
        MediaSidebarPlacement placement,
        double hostWidth,
        double nominalSideWidth,
        double hardMinimumSideWidth,
        double availableHeight,
        double desiredBottomHeight,
        bool? currentlyOnSide = null,
        bool? currentlyAtBottom = null,
        double contentMinimumHeight = ContentMinimumHeight)
    {
        if (!panelEnabled)
            return new(AdaptiveMediaDockSlot.None, CollapsedByWidth: false, CollapsedByHeight: false, BottomHeight: 0);

        bool sideFits = PanelDockAvailability.SideAllowed
            && FitsOnSide(hostWidth, nominalSideWidth, hardMinimumSideWidth, currentlyOnSide);
        bool horizontalFits = FitsAtBottom(availableHeight, contentMinimumHeight, currentlyAtBottom);
        bool bottomFits = PanelDockAvailability.Allows(PanelDragEdge.Bottom) && horizontalFits;
        if (!PanelDockAvailability.AllowsPlacement(placement)) placement = MediaSidebarPlacement.Auto;

        return placement switch
        {
            MediaSidebarPlacement.Right or MediaSidebarPlacement.Left or MediaSidebarPlacement.FixedRight => sideFits
                ? new(AdaptiveMediaDockSlot.Side, CollapsedByWidth: false, CollapsedByHeight: false, BottomHeight: 0)
                : new(AdaptiveMediaDockSlot.None, CollapsedByWidth: true, CollapsedByHeight: false, BottomHeight: 0),

            MediaSidebarPlacement.Top or MediaSidebarPlacement.Bottom when horizontalFits
                => new(placement == MediaSidebarPlacement.Top ? AdaptiveMediaDockSlot.Top : AdaptiveMediaDockSlot.Bottom, CollapsedByWidth: false, CollapsedByHeight: false,
                    EffectiveBottomHeight(desiredBottomHeight, availableHeight, contentMinimumHeight)),
            MediaSidebarPlacement.Top or MediaSidebarPlacement.Bottom
                => new(AdaptiveMediaDockSlot.None, CollapsedByWidth: false, CollapsedByHeight: true, BottomHeight: 0),

            _ => sideFits
                ? new(AdaptiveMediaDockSlot.Side, CollapsedByWidth: false, CollapsedByHeight: false, BottomHeight: 0)
                : bottomFits
                    ? new(AdaptiveMediaDockSlot.Bottom, CollapsedByWidth: false, CollapsedByHeight: false,
                        EffectiveBottomHeight(desiredBottomHeight, availableHeight, contentMinimumHeight))
                    : new(AdaptiveMediaDockSlot.None, CollapsedByWidth: true, CollapsedByHeight: true, BottomHeight: 0)
        };
    }
}
