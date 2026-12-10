using System;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MeowChan.Desktop;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan;

// Audit V4: in the reader (embedded and large) Ctrl+wheel (Cmd+wheel on macOS) and Ctrl+Plus / Ctrl+Minus step the reader's font size, Ctrl+0 sets it back
// to Normal. Presets step through Small, Normal and Large. Exact sizes step in DIP. Both save through QuickSettingsHost.
// The wheel with Ctrl never scrolls the reader.
public partial class ArchivePage
{
    private readonly WheelSteps _readerFontWheel = new();
    private QuickSettingsApplier? _readerFontApplier;
    // The value asked for and not yet confirmed: the next step starts from it, so quick steps add up before the first save has finished.
    private string? _readerFontTarget;

    internal const string ReaderFontLargerCommandId = "reader.font-size.larger";
    internal const string ReaderFontSmallerCommandId = "reader.font-size.smaller";
    internal const string ReaderFontResetCommandId = "reader.font-size.reset";

    private void AttachReaderFontZoom()
    {
        ArchiveReaderPane.AddHandler(PointerWheelChangedEvent, OnReaderFontWheel, RoutingStrategies.Tunnel);
        ArchiveReaderPane.AddHandler(KeyDownEvent, OnReaderFontKeyDown, RoutingStrategies.Bubble);
    }

    private void OnReaderFontWheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.Handled || !ItemActivation.IsZoomWheel(e.KeyModifiers) || _ended || IsReaderDialogOpen) return;
        // Over the Media tab's tiles the wheel belongs to the tile size (TileSizeInput on the tile list, further down this tunnel): the font stays as it is.
        if (WheelBelongsToTileSize(e.Source, ArchiveMediaTiles)) return;
        // Ctrl with the wheel is never a scroll: a step changes the size, the rest of a touchpad gesture waits for the next one.
        e.Handled = true;
        int steps = _readerFontWheel.Add(e.Delta.Y, DateTime.UtcNow);
        if (steps != 0) StepReaderFontSize(steps);
    }

    /// <summary>Whether a Ctrl+wheel from <paramref name="source"/> lands on the shown tile list, whose own size input answers it.</summary>
    internal static bool WheelBelongsToTileSize(object? source, Control tiles) =>
        tiles.IsVisible && source is Visual visual && visual.GetSelfAndVisualAncestors().Any(node => ReferenceEquals(node, tiles));

    private void OnReaderFontKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || _ended || IsInlineMediaTagSource(e.Source) || ShortcutService.IsCapturing || IsReaderDialogOpen
            || CommandRouter.IsNativeInput(e.Source, e.Key)) return;
        if (CommandBindings.Matches(e, ReaderFontLargerCommandId)) { e.Handled = true; StepReaderFontSize(1); }
        else if (CommandBindings.Matches(e, ReaderFontSmallerCommandId)) { e.Handled = true; StepReaderFontSize(-1); }
        else if (CommandBindings.Matches(e, ReaderFontResetCommandId)) { e.Handled = true; ResetReaderFontSize(); }
    }

    /// <summary>Step through the presets or adjust a custom size by one DIP.</summary>
    internal bool StepReaderFontSize(int steps)
    {
        if (steps == 0) return false;
        string current = CurrentReaderFontSize();
        if (int.TryParse(current, NumberStyles.Integer, CultureInfo.InvariantCulture, out int dip))
        {
            QuickIntegerField field = ReaderFontSizeSteps.DipField;
            int next = (int)Math.Clamp((long)dip + steps, field.Minimum, field.Maximum);
            return ApplyReaderFontSize(field, next.ToString(CultureInfo.InvariantCulture));
        }
        return ApplyReaderFontSize(ReaderFontSizeSteps.Field, ReaderFontSizeSteps.Step(current, steps));
    }

    /// <summary>Back to Normal; false when it already is (and no personal DIP override is active).</summary>
    internal bool ResetReaderFontSize() => ApplyReaderFontSize(ReaderFontSizeSteps.Field, ReaderFontSizeSteps.Default);

    private string CurrentReaderFontSize()
    {
        if (_readerFontTarget != null) return _readerFontTarget;
        Config? config = QuickSettingsHost?.CurrentConfig();
        return config?.PersonalAppearance.ReaderFontDip?.ToString(CultureInfo.InvariantCulture) ?? config?.ReadingFontSize ?? ReaderFontSizeSteps.Default;
    }

    private bool ApplyReaderFontSize(QuickSettingField field, string next)
    {
        if (_ended || QuickSettingsHost is not { } host || string.Equals(CurrentReaderFontSize(), next, StringComparison.Ordinal)) return false;
        QuickSettingsApplier applier = _readerFontApplier ??= CreateReaderFontApplier(host);
        if (!applier.Set(field, next)) return false;
        _readerFontTarget = next;
        return true;
    }

    private QuickSettingsApplier CreateReaderFontApplier(QuickSettingsHost host)
    {
        QuickSettingsApplier applier = new(host.SaveAsync, host.Debounce);
        applier.Applied += ids =>
        {
            if (applier.PendingCount == 0) _readerFontTarget = null;
            if (!_ended) host.Applied?.Invoke(ids);
        };
        applier.Failed += (_, error) =>
        {
            _readerFontTarget = null;
            if (!_ended) Message(Texts.T("quicksettings.failed", UserFacingError.Report(error, "Applying a quick setting")), true);
        };
        return applier;
    }
}
