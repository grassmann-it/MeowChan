using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using MeowChan.Desktop.Commands;
using MeowChan.Desktop.Controls;
using MeowChan.Desktop.Localization;

namespace MeowChan.Desktop;

// Q1-L (dock evaluation 2026-12-06, "Quick-Tag-Lupe"): Tag without a walk is a mode of the single-image view that outlives its panel.
// Three things are kept apart:
//   - collapsing the panel (its ×, Primary+Shift+T, the Post segment, the slot closing): the panel and its controller are released as
//     before (no write can finish on a later medium), the mode stays and the gallery goes on in it (GalleryViewer.TagPanel.cs);
//   - leaving the mode (the switch's View half, Shift+T, a walk taking over): EndFreeTagMode (GalleryViewer.Chrome.cs);
//   - closing the gallery for good: the viewer's retirement, which clears the mode with everything else.
// The way back from a collapsed panel to the input is one command, "media.tags.edit" (Primary+Shift+T, Cmd+Shift+T on macOS: the
// existing binding, nothing new to rebind), reachable by key and at the right edge of the toolbar. The Tags row in "More" also opens the
// input while the panel is collapsed. The reopened panel is made anew for the medium shown now: no checkpoint, no "done"/"skip"
// and no queue write exists in this path.
internal sealed partial class GalleryViewer
{
    private readonly ToggleButton _tagInputButton = new() { Name = "GalleryTagInputOpen", Classes = { "command-icon", "gallery-toolbar-action" }, IsVisible = false };

    /// <summary>The way back to the tag input (tests and smokes).</summary>
    internal Button TagInputButton => _tagInputButton;

    /// <summary>A Tag mode without a walk whose panel is collapsed: the mode is on, the input is not on the screen.</summary>
    private bool IsTagInputCollapsed => _freeTagMode && _tagging == null && !_tagPanelOpen && !_terminalRetirement;

    /// <summary>The input can open now: collapsed free Tag mode, an owner that made the panel before and a medium to tag.</summary>
    internal bool CanReopenTagInput => IsTagInputCollapsed && _tagOwner != null && _entry != null;

    /// <summary>
    /// The one availability every way back shares (key, "More" row, button): the same entry and interaction state as the other tag commands
    /// (no navigation pending, interaction available) and loaded tag data. While it is false the collapsed mode is read-only on purpose: the
    /// outgoing medium must not get a panel during a change, and a medium without tag data (revoked Booru access) has nothing to write to.
    /// </summary>
    internal bool CanOpenTagInputNow => CanReopenTagInput && _tagNames != null && CanRequestFavorite && !_detailsPending;

    private void InitializeTagInputButton()
    {
        // The writing layer handles this shortcut before the regular panel key route.
        AddHandler(KeyDownEvent, OnFreeTagPanelWritingKey, RoutingStrategies.Tunnel);
        _nativeVideoOverlay.AddHandler(KeyDownEvent, OnFreeTagPanelWritingKey, RoutingStrategies.Tunnel);
        ToolTip.SetShowOnDisabled(_tagInputButton, true);
        _panelSlot.Children.Add(_tagInputButton);
        _tagInputButton.Click += (_, _) =>
        {
            ReopenTagInput();
            _tagInputButton.IsChecked = _tagPanelOpen;
        };
    }

    /// <summary>
    /// Opens the tag input again at the medium shown now (the panel is made anew for exactly that entry and takes the focus), or does
    /// nothing outside a collapsed Tag mode. Returns whether the input opened.
    /// </summary>
    internal bool ReopenTagInput()
    {
        if (!CanOpenTagInputNow || _tagOwner is not { } owner) return false;
        ShowTagPanel(owner);
        return _tagPanelOpen;
    }

    private void PresentTagInputButton()
    {
        string label = Texts.T("gallery.tagInput.open");
        if (_tagInputButton.Content is GalleryToolbarActionContent content)
        {
            content.Text = label;
        }
        else
        {
            content = new GalleryToolbarActionContent(CommandBindings.Icon("media.tags.edit", 16), label);
            _tagInputButton.Content = content;
        }
        content.ShowLabel = !_compactToolbar;
        content.AllowLabel = !_compactToolbar;
        _tagInputButton.Classes.Set("icon-only", _compactToolbar);
        string tip = CommandBindings.Tooltip("media.tags.edit", null, label);
        AutomationProperties.SetAcceleratorKey(_tagInputButton, CommandCatalog.ShortcutDisplay("media.tags.edit") ?? string.Empty);
        _panelSlot.Describe(_tagInputButton, label, tip);
    }
}
