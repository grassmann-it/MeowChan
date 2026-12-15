# MeowChan design language

This is the binding standard for desktop UI work and review from 1.2.0 onward.
Apply it to new surfaces and changes to existing ones. Use the [review checklist](#8-review-checklist)
and check the [intentional exceptions](#9-intentional-exceptions) before copying a nearby control.
The rules describe the target. Some 1.2.0 screens still show earlier designs.

[Layout](#2-layout-and-spacing) · [Media](#3-media-sidebar-and-stage) ·
[Lists and tiles](#4-lists-grids-and-tiles) · [Flyouts and dialogs](#5-flyouts-menus-view-and-dialogs) ·
[Copy](#6-empty-states-copy-and-language) · [Keyboard](#7-keyboard-focus-accessibility-and-macos) ·
[Open questions](#open-questions-for-tom)

## 1. Principles

### Leitsätze

1. [Use spare space](#panels-and-navigation) for more facts, tags or replies when they fit comfortably. Fill the width with columns and keep panels only as tall as their content needs.
2. [Fit the picture first](#geometry-and-actions) at its own aspect ratio, up to original size in a dock. Give the remaining space to details.
3. [Keep app corners square](#2-layout-and-spacing), including focus rings. Only pill shapes such as chips and switches stay round.
4. [Inset the page once](#2-layout-and-spacing) by 12 DIP and leave 8 DIP between surfaces. Separate cards with space and omit frames.
5. [Measure before layout](#2-layout-and-spacing) and switch to simpler forms in stages. Never squeeze targets or clip content.
6. [Show the mascot](#6-empty-states-copy-and-language) with one useful message. In a shallow dock put it beside the text.
7. [Show progress](#4-lists-grids-and-tiles) only when the bar conveys measurable work. Keep the row still when the bar disappears.
8. Keep [quick actions](#geometry-and-actions) visible and put display settings in the [View flyout](#view).
9. [Keep short context menus flat](#context-menus). Aim for 12–14 rows and group related commands when at least three belong together.
10. [Keep frequent commands with shortcuts at the top](#context-menus) and separate destructive actions at the bottom. Give every entry an icon.
11. [Flatten a single command](#context-menus) only when no siblings remain. Keep disabled siblings visible and explain why they are unavailable.
12. [Keep popups and menus inside the window](#popup-placement), clear of toolbars and window buttons.
13. [Expose every limit](#limits-and-localization) as a setting with its default, minimum, maximum and unit. Use KiB, MiB and GiB for sizes.
14. [Keep Board, Thread and Reader](#6-empty-states-copy-and-language) in German and use Beiträge for Posts.
15. [Preserve Booru tags and category names](#limits-and-localization) verbatim in all 12 languages, including underscores.
16. [Protect performance](#media-grids-and-pickers) when adding visuals. Reuse cached thumbnails and virtualize grids.

### Examples and rationale

| Rule | Why | Do | Don’t | Evidence |
| --- | --- | --- | --- | --- |
| Give the picture the available space. | A portrait must still be useful in a narrow dock. | Fit and center it on both axes. | Reserve a fixed 4:3 box for every picture. | Astra 1, Media 01–04 · Stage §2.1 |
| Keep tools still while paging. | People repeat a decision at the same pointer position. | Keep one action row and use hysteresis for format changes. | Move the row on every small change in aspect ratio. | Workspace §§2.3–4 · r166 1 |
| Keep quick actions visible. | Rating a series should take one click per item. | Show the heart, five stars, color label and tag button. | Bury them in More to make room for a long counter. | Tom · Astra 2 · R51 14, 31 |
| Edit local tags in a flyout. | An idle editor takes height from every picture. | Anchor the input and suggestions to the tag button. | Stack them under the bar. | Tom · Stage §§2.2–3 |
| Identify the object before offering an action. | The two hearts change different favorites. | Put the thread heart before its title and the picture heart by the image. | Prefix a filename or Booru post with a heart. | Workspace addendum, 11 Dec 16:50 · Targets §1 |
| Make links predictable and the way back explicit. | People need to return to the same item. | Open a thread in Reader and label the return with its origin. | Use a navigation link to write or delete data. | Targets §1 · Workspace §2.8 · R51 22 |
| Show the conversation once. | Repeating the selected post crowds out the picture. | Indent replies beside a fine rule. Offer Post where the thread is absent. | Put another copy below the Reader image. | Astra 4, Downloads 13–17 · R51 03, 05, 11 |
| Use width where it helps reading. | Tables need comparison space. Prose needs a readable line length. | Stretch search, filters and tables. Center Settings navigation and one readable form column in a shared block. | Stretch short numeric inputs or default posts to Full. | Review 3, round 4 a01 · R54 b05 · r166 4 |
| Show what the user is choosing. | Names alone rarely distinguish media. | Give file lists previews and media pickers a grid and stage. | Make people open each file to compare it. | Review 5 · R48 `favorites-overview-stage`, `search-filename-stage` |
| Keep each tile visually together. | A badge in empty space can look like its neighbor’s. | Center portraits and keep selection, caption and badges with the picture. | Pin a narrow portrait to the far left of its tile. | Finds a02 → R54 a02 · Astra, Media grid · Stage §5 |
| Align related actions. | Matching edges make groups easy to scan. | Use equal buttons and center icon and text together on a lone stretched action. | Leave the icon at the far left or wrap into uneven rows. | Review 1–2 · R48 `booru-workbench-error`, `saved-searches-list-de` |
| End a group with its main action. | The next step is easy to find. | Put the accent action at bottom right. | Mix management actions into the exit pair. | Review 4 · R48 `post-filters-dialog` · [DialogFooter](../Desktop/Controls/DialogFooter.cs) |
| Use the same controls in the same places. | Page changes should preserve learned gestures. | Offer all four panel edges and a visible View button. | Require a right-click to discover layout controls. | Tom · Review R53 · View §2 · Stage §6 |
| Treat Booru as a browser. | A search result can exist before a local file does. | Put Source tags first and Save on the right. | Offer personal ratings or a local tag editor on the result. | Tom · Browser §§1–5 · Astra 10 |
| Give every empty and waiting state a mascot. | An empty area needs to explain what is happening. | Use one centered state with a useful next step when possible. | Leave an empty stage above a second empty area. | Tom · R51 08, 17 · R54 a10 · Astra 9 |
| Expose limits as settings. | Users need to understand and change the boundary. | State the default, minimum, maximum and unit. | Hide a cap or crowd the field with “unlimited”. | Tom · R48 `page-settings-downloads` · R54 b09 |
| Use binary units consistently. | The same value should compare directly across screens. | Use KiB, MiB, GiB and MiB/s. | Relabel binary values as KB, MB or GB. | Tom · Workspace §2.1 · [Wording guide](development/terminology.md) |
| Use the shared window frame and theme. | Themes and window controls need to work across the app. | Use square outer corners, the app title bar and semantic tokens. | Draw a second caption or hard-code colors. | Tom · Workspace §§1–2 · View §1 |
| Show focus on the active element. | A border around a whole region obscures which item will act. | Give the focused item a ring and keep selection visible. | Change row width on selection or rely on hover alone. | Workspace §2.9 · Astra, Reader 27–30 |
| Check keyboard ownership on every platform. | A shortcut can shadow text input or a macOS command. | Resolve the gesture in its actual context before assigning it. | Assume replacing Ctrl with Command is sufficient. | Tom · Targets §0 · [EffectiveShortcutBindings](../Desktop/Commands/EffectiveShortcutBindings.cs) |

### Evidence key

Tom denotes the project rules restated on 12 December 2026. The following dated design
notes and swipe records are external review material. The names and case IDs identify
the evidence without requiring access to a particular checkout.

| Key | Record | Scope |
| --- | --- | --- |
| Review | `toms-sichtung-2026-12-10.md` | Tom’s five rules, follow-up rounds and R53 decisions |
| Workspace | `design-vorgabe-arbeitsplatz-2026-12-11.md` | Workspace design 2 and the thread-heart correction |
| Targets | `design-klickziele-2026-12-11.md` | Object links, gestures and action ownership |
| Browser | `design-booru-browser-2026-12-11.md` | Booru search, source data and saving |
| View | `fable-designsprache-2026-12-11.md` | Token and control inventory, in-place settings |
| Stage | `design-ux-regress-2026-12-12.md` | Fable’s revised stage, replacing Targets §§2.2–2.4 for local media |
| Astra | `astra-designsprache-regress-2026-12-12.md` | Ten rules and the Beta 1 to R55 comparisons, including the 360 DIP check |
| r158 | `r158-fixrunde-bilder.md` | Transfer bars, Downloads, page insets, menus and shallow docks |
| r160 | `r160-astra-abstaende-2026-12-12.md` | Spacing measurements. r158 11 rejects the proposed card frames. |
| r161 | `r161-fable-review-plan-2026-12-12.md` | Picture fit, unused area and popup measurements |
| r164 | `r164-fable-gesamturteil-2026-12-12.md` | Review findings and deferred work |
| r165 | `r165-design-nachzug.md` | Popup bounds, contrast, literal text and Tom’s decisions T1–T3 |
| r166 | `r166-vier-rest-120.md` | Adaptive stages, video, albums, forms, empty states, submenus and tag strips |

Swipe IDs refer to `urteile*.json` in `ui-sichtung`, `ui-sichtung-r48`, `ui-sichtung-r51`,
`ui-sichtung-funde` (Finds) and `ui-sichtung-r54`. The five rounds recorded 159, 20, 32, 35
and 23 judgments respectively, counting identical dated copies once. A positive swipe
covers the pictured case only. Review records a01 separately as a decision about post
width and calls a03, a07, a08, a12 and b08 matters of indifference.

## 2. Layout and spacing

All measurements are in device-independent pixels (DIP). Read the base values in
[DesignTokens.axaml](../Desktop/Theming/DesignTokens.axaml) and
[WorkspaceStyles.axaml](../Desktop/WorkspaceStyles.axaml). Use the corresponding
[WorkspaceMetrics](../Desktop/WorkspaceMetrics.cs) and
[DockStageMetrics](../Desktop/Controls/DockStageMetrics.cs) in C#.

| Use | DIP | Resource or member |
| --- | ---: | --- |
| Tight spacing within a group | 4 | `Workspace.Space.4`, `WorkspaceMetrics.Space4` |
| Controls, grid cells and panel gaps | 8 | `Workspace.Space.8`, `Workspace.Layout.Space.ControlGap`, `Workspace.Layout.MediaGrid.Gap` |
| Page inset and group padding | 12 | `Workspace.Space.12`, `Workspace.Layout.Space.PageInset` |
| Separate groups | 16 | `Workspace.Space.16`, `Workspace.Layout.Space.GroupGap` |
| Compact header action | 28 | `Workspace.Layout.ControlHeight.Compact`, `DockStageMetrics.CompactControl` |
| Normal button, field and disclosure row | 32 | `Workspace.Layout.ControlHeight.Normal`, `WorkspaceMetrics.InputHeight`, `DockStageMetrics.SectionHeaderHeight` |
| Two-line detail header | 48 | `DockStageMetrics.HeaderHeight` |
| Stage action bar | 40 | `DockStageMetrics.BandHeight`, `MediaStageBar.Height40` |
| Window title bar and page navigation | 40 | `Workspace.Layout.Band.TitleBar`, `Workspace.Layout.Band.Footer` |

- Build windows with [WindowChrome](../Desktop/WindowChrome.cs) and `WindowChromeBar`.
  Set `Workspace.Shape.Radius.Outer` and its peers `Band`, `Control`, `Card`, `Overlay`
  and `Micro` to 0. Keep cards, buttons, inputs, menus, flyouts, tooltips, clips and focus rings square.
  Only `Pill` stays round for chips, filter and tag pills and switches. See the
  [native macOS frame exception](#9-intentional-exceptions).
- Apply `Workspace.Inset.Page` once around the page (12 DIP). Leave 8 DIP of
  `Workspace.Background` between `Workspace.Panel` surfaces, including the grip.
  Omit card borders, extra table margins and padding around dock pictures (r158 11).
- Measure localized content first. Wrap or reflow, then move secondary actions to
  overflow before any control clips. For single-line metadata, expose the full value
  on focus and hover whenever an ellipsis is needed.
- **Use width where it helps reading.** Keep Settings in one form column.
  Center the header, navigation, form and actions in a block up to 1088 DIP wide,
  with at least 20 DIP on each side. Search, section reset and scroll content
  share the form's 10 DIP insets. The scroll indicator uses the trailing inset.
- Use `Workspace.Type.Body.Size` and `Workspace.Type.Body.LineHeight` (13/18) for content,
  `Workspace.Type.BodyStrong.Weight` for titles, `Workspace.Type.Small.Size` (12) for controls
  and `Workspace.Type.Caption.Size` (11) for secondary facts. Pair `Workspace.Text` with
  `Workspace.Muted`. Use `IconCatalog` icons, normally 16 DIP, instead of text glyphs.
- Choose `Button.ghost` for quiet controls, `Button.subtle` for an outlined action,
  `Button.primary` for the main action and `Button.danger` for a destructive confirmation.
  `Workspace.Size.ControlCompact` is an older 24 DIP token. Use the 28 DIP token above for new compact buttons.
- Give peer actions equal height and width. When wrapping, keep equal columns and common edges.
  A lone action below full-width fields fills the row. Center its `IconLabel` as one unit.
  In Archive, center “Filters and sorting” across the list. Keep number fields short,
  right-aligned on one axis (`Workspace.Size.NumberFieldWidth`, 120).

Settings use three independent width rules.

- From 820 DIP of editor width, navigation takes 176 DIP beside the form,
  with a 16 DIP gap. Below 820 DIP the compact navigator sits above the form.
  The form is up to 876 DIP wide.
- From 760 DIP of usable row width, use the label, a 24 DIP gap and a 340 DIP
  value column. At smaller widths put the value 8 DIP below its label. Count
  conditional indentation before choosing the layout. Keep choice and text
  fields within 400 DIP and within their cell. Numbers use 120 DIP with
  right-aligned digits.
- Folder and footer actions use 700 DIP of available form width as their
  breakpoint. Keep each folder path and its actions together. Related actions
  use their content width, a minimum height of 32 DIP and an 8 DIP gap.

Topics retain their open state for the lifetime of the editor. Search and
Modified only can open the path to their results. The first explicit visit to
Storage and limits shows the topic list with individual limits collapsed.
The footer stays available while the form scrolls.

### Panels and navigation

Offer **Left → Right → Top → Bottom**, then Auto where supported. Apply the same order and
panel-shaped icons to View, panel menus and drag targets. Top must reach the top edge of the
workspace. Mirror the bottom icon for Top. Tag and thread lists become strips on horizontal edges.
Keep the panel toggles visible beside View.

Let columns fill the width before adding rows. Fit automatic panel heights to the
content within the configured limits. Use spare room for available details, tags
or replies only if complete rows fit and the picture keeps its space.
The bottom media dock defaults to 340 DIP (`AdaptiveMediaDockRules.BottomHeightDefault`,
range 160–1200 DIP). Preserve dragged heights. Measure [empty docks](#6-empty-states-copy-and-language) separately.

For the top or bottom Media tag strip, put the title and sort choice above search
and status in a measured left column. Start tag columns at its top edge, reserve
Close at the top right and show empty results in the tag area. Fit as many columns
as possible (at least two at 960 DIP). Use the taller of the header column and
`ceil(visible entries / columns)` rows, plus padding, within the height limits.
Recalculate on resize, filtering or collapse unless the user dragged the grip.
Double-click resets automatic height. Tab through sort, search and tags (r158 12, r166 7).

Use `PanelDockDrag`, `PanelDragZones` and `PanelResizeGrip`. Drag the header outside its buttons.
A link activates on release below 6 DIP of travel. At 6 DIP, start dragging. Escape cancels.
Use an 8 DIP divider and arrow-key steps of 8. Lock layout shows a lock, hides grips, disables
placement changes and explains how to unlock on a drag attempt.

## 3. Media sidebar and stage

Use one pattern in Media, Archive, the full Reader and both Downloads preview tabs.
Start with [MediaStageLayout](../Desktop/Controls/MediaStageLayout.cs),
[MediaStageBar](../Desktop/Controls/MediaStageBar.cs) and `ReaderMediaSidebar`.
The **stage** is the image or video area. The **bar** is the single action row.
The **sidebar** is the dockable panel that contains them, even on a horizontal edge.

### Header and targets

Use `MediaCompactHeader` for the 48 DIP header. Put the object title above its origin.
Keep each to one line, trim the origin first and make full text available on focus and hover.
At narrow widths keep the close button and panel actions visible. Add action labels at 560 DIP.
Center a single empty-state title vertically with the buttons.

| Target | Activation |
| --- | --- |
| Board link | Filter Media to that board. Preserve the other filters. |
| Thread title link | Open the full Reader. Middle-click or “Only this thread” shows that thread’s media. |
| Post number in a preview or reply | Open that post in Reader. In the Reader sidebar, jump to it in place. |
| Filename in the header | Drag the panel. Offer the full filename in a tooltip. |
| Position | Edit the number in place. Enter jumps and Escape cancels. Count the same set the arrows traverse. |
| Picture | Click or Enter enlarges. Space on video controls playback. |
| Named return button | Return to the originating page, selection and scroll position. Escape does the same after inner layers close. |

Use `InlineLinkText` with `workspace-inline-link` for links in the drag handle.
Keep the named Thread action discoverable even when the title also links to Reader.

### Geometry and actions

1. **Side dock.** Subtract the header, tabs and 40 DIP bar. Center the picture with uniform
   fit on `Workspace.Elevation.E0`, capped at original size. In Media and Tagging on either
   side, let portraits use the available height. For landscapes use fitted width divided
   by aspect ratio, bounded by the stage minimum and maximum. Give freed height to details
   below. This replaces the fixed share in Stage §2.1 (r166 1). Use hysteresis so only
   substantial format changes resize the stage, without animation. Keep a stable fallback
   for unknown video dimensions or obscured content. Never reveal protected metadata.
2. **One row below the picture.** Previous · position · next · 12 DIP · heart · five stars ·
   8 DIP · color label · tags with nonzero count · flexible space · More · enlarge.
   Use `FavoriteStar` with `Workspace.Favorite` and `RatingStar` with `Workspace.Rating`.
   Each star has a 20 × 32 target and a transparent resting background, even when checked.
   Clicking the current rating clears it. Color opens the label row, Tags opens the input.
   Put occurrences and secondary commands in More. Show each action once, including in
   [Tagging](#9-intentional-exceptions).
3. **Narrow widths.** At the 360 DIP default keep all four quick actions visible.
   Move enlarge into More, shorten the position and drop the tag count before sacrificing
   direct access. Keep navigation, favorite, rating and More reachable without shrinking
   their targets. At 320 DIP use the color indicator on Tags and move the separate color
   command into More to keep the bar on one row.
4. **Side information.** Start with Info off and remember the choice per page. Anchor
   the 28 DIP Info button 8 DIP inside the picture’s top right with `DockPictureChrome`
   and offer it through View and the media menu. Only the details scroll. Automatic
   sections use spare height below the picture in Tags → Post → File order. Recheck
   whenever a body becomes measurable or the available height changes by more than
   one section header. Use the same fit on both side edges. A manual toggle takes
   precedence for the current medium while automatic fitting remains active across
   selection changes. With automatic fitting disabled, retain the 58% picture
   allocation (minimum 160) and the saved open section.
   Each `DisclosureButton` spans the width with a left-aligned chevron, title and
   optional count, 12 DIP inset and no divider.
5. **Top or bottom dock.** With Info off the stage uses the full width and the row
   centers beneath it within 640 DIP. With Info on, put the picture left of the remembered
   divider and the bar above the detail columns on the right. Automatic picture width
   uses four thirds of the dock body height within the available geometry (r183).
   Fit the picture inside that column. The column remains stable while stepping across
   formats or toggling privacy. Below 200 DIP of free height
   after header and tabs, overlay the bar at the lower edge. Reveal it on pointer entry or
   keyboard focus, including Tab. Respect preview privacy before revealing controls.

Use the section order **Tags → Post → File**. Tags is read-only with a link to the flyout.
Omit Post in Archive, Reader and Downloads → Posts where the conversation is already visible.
Follow the [Downloads → Posts layout](#4-lists-grids-and-tiles) on all four edges.
Keep quick file facts available through `MediaFactsFlyout`. In Downloads → Media reserve
space for a complete grid row and the divider before sizing the stage.

**Regression check.** Astra’s Media 01 comparison found that a 1000 × 1350 portrait in a
360-wide dock fell from about 341 × 460 to 200 × 270 rendered pixels at 1×. Check the
painted picture as well as the slot. With room above the bar it should nearly fill the
inner width. Page to a 1600 × 1000 landscape and then a video with unknown dimensions.
Check for jitter between similar formats and while metadata loads. Repeat with saved
panel preferences and with Info open.

### Video controls

Use one row in Gallery, the media sidebar and inline video. Order it **Play/Pause ·
time · seek slider · volume · speed · full screen · …**. Give buttons at least
32 × 32 DIP and leave 8 DIP gaps. Let the slider fill the remaining width (≥ 80 DIP).
At 240–360 DIP compact the time, then move speed, full screen and other secondary
controls into … as needed. Keep A–B marks on the track and open volume upward in bounds.

Limit the video background to the fitted rectangle. Keep controls clear of every
other bar, including a revealed action row. Use `Workspace.MediaOverlayScrim` with
`Workspace.OnMediaOverlayScrim`. Hide idle controls and reclaim focus after pointer
input so Space still toggles playback.

### Quick tagging

Use [QuickTagPopover](../Desktop/Controls/QuickTagPopover.cs) and `QuickTagSurface`.
Show the color choices and clear action, assigned tags, input and numbered suggestions
1–9 in that order. Keep the flyout anchored while paging, identify the new file and
revalidate the target before each write. Discard stale responses, including those for
identical bytes at another post position. Escape restores focus to the trigger.
A horizontal Tagging dock with an editor uses at least 232 DIP when the queue can
retain 296 DIP. It preserves the saved height. Show complete suggestion rows and
keep the editor's scrolling area above the navigation bar.

## 4. Lists, grids and tiles

**Tables.** Allocate space for the localized heading, sort marker, cell padding and value
before giving flexible space to the title. Align numeric headings over right-aligned
values with `Workspace.Type.FontFeatures.Tabular` or `tnum`. Show status as a dot plus
text (`ThreadStatus`). Drop optional columns as a whole under pressure. Check nine-digit
thread IDs and the Queued and Active counts on first paint, after closing details,
restoring saved widths, changing selection and scrolling horizontally. In Status,
size the source column to content, keep headings on one line and use short headings
with full tooltips before numbers or units would clip.

**Progress.** In Downloads keep the transfer count right-aligned on a common baseline.
Reserve 5 DIP below it for a 2 DIP gap and a 3 DIP bar, inset 12 DIP on both sides.
Show the track and fill only for `total > 0 && done < total`. Use the accent for active
work and muted text color for paused progress. Hide both for unknown, zero or completed
totals (r158 9).

**Posts.** Keep number, author and short date on one line. Trim the author first and
offer the full date in a tooltip. Reserve the thumbnail column for text-only posts.
Use a 2 DIP `Workspace.Line.Strong` rule and 12 DIP inset for reply previews, with 8 DIP
between them. Keep selected and unselected bounds identical. Reserve the 3 DIP left
accent inside the row (`Workspace.Accent.SelectionBar.LeftThickness`) and use
`Workspace.SelectionSurface`.

**Downloads → Posts.** In a left or right dock always put the full-width stage above
the list, even after restoring a split. Size it by aspect ratio and the saved height
limit, leaving at least three visible post lines (≥ 60 DIP). The top and bottom docks
stack below 688 DIP of **usable inner width**. At 688 DIP and above, give at least
320 to posts, 8 to the divider and 360 to media, even after restoring a split
(r158-10, r192).

### Media grids and pickers

Use a virtualized thumbnail grid in albums and media pickers. Reuse the thumbnail cache
and keep decoding off the UI thread. Check scrolling and input with 500+ items against
the [UI performance checklist](development/ui-performance-checklist.md). Drop effects
that slow either down.

Show the first medium and count in the album list. Use the Media tile size with
filenames below. Show a placeholder for unavailable files while other thumbnails load.
Keep selection and focus on the item during drag and keyboard reordering. Follow
[dialog action order](#dialog-actions).

Reuse `InspectorMediaGrid` and `DialogMediaStage` for selection in dialogs.
Use the same navigation as Downloads. Keep the chosen item visible through a list/grid
switch. In Media and Tagging, review `MediaTileView` and `TaggingQueueTileView` together.

- Share **Fit / Crop** across Media, Tagging and Downloads → Media via `MediaTileCrop`.
  Center the image in a `SlotImage` on a `Workspace.Elevation.E1` tile.
  Keep the caption left-aligned to the tile edge, with the full filename available.
- Use the fitted rectangle from `MediaSlotGeometry` for `MediaBadgeLayout`. Put heart,
  selection check and status badges on picture corners. Below 72 DIP of actual picture
  width, use the tile corners to avoid collisions (Stage §5).
- Draw selection inside the tile with a 2 DIP `Workspace.SelectionBorder` and a 1 DIP
  gap. Dim the outline to `Workspace.Muted` when focus leaves the grid. Test a tall
  portrait, square and landscape side by side, including long names and several badges.
  R54 a02 covers the common edge on wide images.

## 5. Flyouts, menus, View and dialogs

| Need | Use | Contents |
| --- | --- | --- |
| A small editor or details near a control | Anchored flyout | Quick tags, file facts or other occurrences |
| Commands on an object | `ContextMenuBuilder` and [MenuItemTemplate](../Desktop/MenuItemTemplate.axaml) | Icon, action, effective shortcut on the right |
| Actions in the toolbar | Toolbar More | Commands for this page or selection |
| Actions on the picture | Bar More and picture context menu | Same `MediaMenuComposition` and slot order, including overflow and video actions |
| Panel position | Header More | This panel’s placement, layout lock and access to more view options |
| Immediate display changes | Visible View button | Page-specific presentation settings |
| A separate task or decision | `DialogWindow`, `DialogFrame`, `DialogFooter` | One title, task content and a predictable exit |

### Context menus

Use [MediaMenuComposition](../Desktop/MediaActions/MediaMenuComposition.cs) for media
context menus and stage More. Apply the same rules to every context menu (r166 6).

Every menu command has a catalog icon. Pure choice rows use the shared check or radio indicator.

1. A context menu acts on the object it was opened on, or on the frozen selection. For a selection it shows the count on top.
2. Frequently used commands and core workflow commands with their own key have direct rows.
3. Aim for 12 to 14 rows. The limit is 18 rows excluding separators and notes. The menu must fit at 960 × 700 without scrolling.
4. Submenus group related commands under Copy, Search, Tags, and on specific surfaces File, Order and group, View, Selection and Video. Each submenu holds at least three visible commands when it opens. One or two stand directly in the menu.
5. Object menus have no “More” group. A command without a declared slot stays on the top level and fails the layout test.
6. Arrange actions in this order: playback, open and mark, the surface’s own workflow, file, thread and post, groups, then destructive commands. Use the same command name, icon and position across surfaces.
7. Mark each block with a separator. Remove from queue, Stop watching, Move to trash and Delete permanently… use the danger style in the last block, with permanent deletion last.
8. Show the effective shortcut on its row at every depth. A key runs the same command on the same target as its row.
9. Include commands that apply to the surface. Disable temporarily unavailable commands and show their reason.
10. Offer the same commands on the picture and its bar. Merge bar overflow actions when they already have a row for the same target. Keep page-wide commands in the toolbar.
11. Hover or → opens a submenu and ← returns to its parent. In both themes require contrast ≥ 4.5:1 for disabled entries and headings, and ≥ 3:1 for disabled bar arrows.

### Popup placement

Keep menus, submenus, flyouts and previews fully inside the window and screen.
Leave at least 8 DIP to window edges, toolbars and caption buttons. Keep the app
menu trigger clear of those buttons even when startup status changes. Constrain
quote previews to `ReaderContentSurface`, above or below the link. Keep Booru hover
previews inside the grid and suppress the competing text tooltip.

Try moving up or left before scrolling. Apply `MenuLayout.IsSubmenuManaged` to
submenus too. Only scroll a popup when its content exceeds window height minus
16 DIP. Keep whole menu rows visible and the final action reachable (r165 2, 13).

Use `Workspace.Overlay`, `Workspace.Elevation.E4.Contour` and `Workspace.Shadow.Popup`.
Keep the host transparent or theme-matched, with no light rim in dark mode.
Allow 12 DIP padding for content, 4 for menus and 32 per menu row. Align the
flyout’s right edge to the trigger with an 8 DIP gap. Keep headers and tabs free. Use
[DockFlyoutPlacement](../Desktop/Controls/Docking/DockFlyoutPlacement.cs) for docked
flyout widths (tags 320, facts 280, occurrences 340 DIP).


### View

Put the sliders button on the right of the toolbar before the panel toggles.
Match adjacent controls in height (32 DIP in Downloads). Order thumbnail choices
**Fit** then **Crop** in Media and Booru, preserving the saved choice.
Reuse [ViewFlyout](../Desktop/Controls/ViewFlyout.cs), `ViewFlyoutModel`, `ViewGroup`
and `ViewRow` with `workspace-view-flyout` (320 wide). Preserve this order and skip
irrelevant groups (View §2).

1. **Show** controls visible parts such as the thread list, media sidebar and filter chips.
2. **Arrange** gives each panel an edge selector, followed by Lock layout.
3. **Tiles, Posts or Rows** controls the current item’s size, captions, columns or reading width.
4. **Playback** controls options such as autoplay, looping and mute.

Use switches for booleans, segments for 2–5 exclusive choices, a combo box for six or
more and chips for multiple selections. Align label left and control right on a 32 DIP
row. Separate groups by 12 DIP. Explain unavailable options in place. Apply and save
changes immediately, keeping the flyout open and focus in the editor. Finish with
**Reset view** on the left and **All settings** on the right, linked to the relevant
section. Keep numeric limits in Settings and temporary Reader filters with Filters.

### Dialog actions

Put the title in the caption once. Use [DialogFooter](../Desktop/Controls/DialogFooter.cs)
for **management actions → status or progress → Cancel or Close → primary action**.
The [platform table](../Desktop/PlatformManners.cs) uses `PrimaryRight` on Windows,
Linux and macOS. In Albums put Filter in Media on the left, then Close and finally
Open in gallery on the far right. Membership-only mode has just Close. Keep Close
and Cancel text-only. Leave 8 DIP between actions. Move long status text above
the actions when narrow. During a running operation, swap Close for Cancel and carry
focus across. A close-only dialog can use the caption close button alone.

For a destructive decision use `DialogPrompt`. Focus the safe choice first. If a third
choice is needed, put it before Cancel and leave the explicit confirmation last.
`DialogEscape` and the caption close button cancel. A stray Enter must be safe.

## 6. Empty states, copy and language

Use [WorkspaceEmptyState](../Desktop/Controls/WorkspaceEmptyState.cs) for empty,
unselected and waiting states. Center the mascot (`Workspace.Size.EmptyStateMascot`,
64 DIP), message and optional action as one group. Limit the reading column to
`Workspace.Size.EmptyStateWidth` (420 DIP) with 8 DIP gaps.

When the measured stack is too tall, center the mascot to the left of the
left-aligned title, description and button. Set the empty dock minimum to the
header plus measured horizontal content plus at least 8 DIP above and below.
If space is still tight, shrink the mascot to its minimum, then move the description
to a tooltip, then show just the title and button on one line. Never clip a part.
Use the fallback icon when the mascot is disabled. Keep the warning glyph for errors
(r158 14, r166 5).

| State | What to communicate |
| --- | --- |
| No entries yet | Say what belongs here and offer one way to add it. |
| No matches | Explain the active constraint and offer to clear it. |
| No selection | Prompt for a selection. Where items exist, offer to select the first. |
| Waiting | Name the operation. Show real progress when known and reserve final thumbnail sizes. Avoid a premature zero count. |
| Failure | State what failed, what stayed unchanged if known and one recovery action. Keep raw exceptions out of the UI. |

Use sentence case and direct verbs. In German, use informal *du* for guidance and
infinitives for commands. End full sentences with a period. Use “…” for a command
that needs further input. Give each concept one name across controls, accessible
names, help and settings.

| English | German | Meaning |
| --- | --- | --- |
| Board | Board | Discussion board |
| Thread | Thread | Conversation on a board |
| Reader | Reader | Full thread view |
| Posts | Beiträge | Messages in a thread |
| Artist, Copyright, Character, General, Meta, Unknown | Artist, Copyright, Character, General, Meta, Unknown | Booru tag categories in all 12 languages |
| View | Ansicht | Display options on this page |
| Media sidebar | Medienleiste | Dockable media preview, including on top or bottom |
| Filters and sorting | Filter und Sortierung | Archive list controls |
| Source tags | Quelltags | Tags supplied by the provider |
| Color label | Farblabel | Personal label on a local medium |
| Watch | Beobachtung | Thread or board monitoring |
| Search watcher | Suchbeobachtung | Saved Booru search checked for new results |
| Source / provider | Quelle / Anbieter | Configured source / external operator |
| Storage and limits | Speicher und Grenzen | Settings section |

### Limits and localization

For every limit expose a setting with its **default, minimum, maximum and unit**.
Use the same values for validation, help and first-run setup, even during invalid input.
For example, [Config](../Desktop/Config.cs)
defines the media panel width as 360 DIP by default, minimum 240 and maximum 900.
Explain special values such as “0 = unlimited” in the hint when applicable. Use
KiB, MiB and GiB for sizes and KiB/s or MiB/s for rates, including the title bar.

Follow the [wording guide](development/terminology.md) and
[pack glossaries](../Desktop/Localization/Packs/README.md). Update English, German and
all ten bundled preview packs together for every new string. Preserve placeholders,
format specifiers and each language’s plural forms. Never translate Booru tags or
the six category names in the glossary.

Never pass raw user text, tags, queries, thread titles or filenames through
`RecognizesAccessKey` in buttons or menus. Use a literal `TextBlock` or escape
`_` as `__` only for display in access-key templates. Show and reuse `cat_ears`,
`_start` and `a__b` character for character (r165 3).

## 7. Keyboard, focus, accessibility and macOS

- Match Tab order to visual order. Make links operable with Enter and section headers
  with Space or Enter. Let the active field or slider own its arrows. Paging must
  preserve focus and playback. Tab or F6 deliberately moves focus between areas.
- Keep local media shortcuts scoped to the current object. The catalog defaults
  include F for picture favorite, R for quick tagging and Primary+G for a position
  jump in the stage. Check existing assignments before adding a shortcut. For
  example, I already opens media details in Media and Gallery.
- Escape dismisses the innermost editor, menu or flyout first. Return focus to the
  invoking control, including a bar revealed by keyboard. Provide a keyboard path
  to context actions, docking and every command exposed on hover.
- Draw `Workspace.FocusRing` at `Workspace.AccentRole.FocusRingWidth` (2) on the
  element. Distinguish focus, selection and `Workspace.Hover`. Pair color with text,
  shape or state. Give every icon button a localized tooltip and accessible name.
  Name each More button by its scope. Announce full positions and color label names.
- With reduced motion (`motion-off`), reveal content immediately and keep placeholders
  still. Under preview privacy, clear protected details, tooltips, accessible text
  and image-derived backgrounds. Respect spoilers and discard stale content.
- Register commands in [CommandCatalog](../Desktop/Commands/CommandCatalog.cs).
  Use `CommandCatalog.ShortcutTooltipDisplay` for labels. Check defaults and saved
  bindings in overlapping focus contexts via `EffectiveShortcutBindings` on Windows,
  Linux and macOS. Include [DefaultShortcutInvariantTests](../tests/MeowChan.DesktopTests/DefaultShortcutInvariantTests.cs)
  in shortcut reviews.
- On macOS, resolve `Primary` to Command and check `InvalidIssueReason`,
  `IsMacSystemKey` and `MacMenuModel`. Protect system gestures such as ⌘H, ⌘Q,
  ⌘Space and Control–Arrow. Keep ⌘W and ⌘M available for their window commands.
  Check Option text entry in the tag field and Control-click for context menus.
  Provide an alternative to Fn-only keys. Verify actual input and menu behavior on a Mac.

## 8. Review checklist

Use the applicable checks for each change. Record the surface, state, dimensions,
theme, language and platform with the evidence.

- [ ] Check shared tokens in both themes. Only pills are round. Verify 12 DIP page insets, 8 DIP gaps and no card frames.
- [ ] Narrow, normal and wide windows keep labels readable and controls inside their bounds.
- [ ] Compare 960 × 700, 1380 × 860 and 1920 × 1040 DIP. Can unused space show more facts, tags or replies? Flag any single empty rectangle over 35% of a panel and explain areas over 50% (r161 D1).
- [ ] Check centered Settings edges, the 820 DIP navigation breakpoint, the 760 DIP row breakpoint and the independent 700 DIP action breakpoint. Filter and open topics without gaps or skipped fields.
- [ ] Peer actions align when wrapped. A stretched button centers its icon and text together.
- [ ] All four edges, drag cancellation, keyboard resize, lock and restored panel positions work.
- [ ] The title, heart, links and named return point to the right object and restore selection.
- [ ] B1 ≥ 0.95. Divide painted area by the largest area that fits the stage at the original aspect ratio, capped at original size. Check small images at 100%.
- [ ] Page through portraits, landscapes and unknown-size video at 320, 360 and 420 DIP. Check for jitter and unused bands above details.
- [ ] Top and bottom docks work at minimum height, the 340 DIP default and restored heights, including Tab and Escape.
- [ ] In shallow empty states and tag strips count 0 clipped component rectangles. Check both edges at 960 × 700 with long translations, a hidden mascot and a manually minimized dock.
- [ ] Video has one row, ≥ 32 × 32 DIP targets, 8 DIP gaps and ≥ 80 DIP of slider even at 240 DIP. No bars overlap.
- [ ] Heart, stars, label and tags are easy to reach. Paging cannot apply an edit to the previous file.
- [ ] Posts appear once. Check the horizontal split at 687 and 688 usable DIP and selection without a jump. On either side, check the full-width stage above at least three lines (≥ 60 DIP).
- [ ] While a preview is covered, check its tile name, help text and tooltip, Booru source
  tags, and Tagging's compact line and inline editor. Reveal and cover again with the
  keyboard. Protected information follows the picture exposure.
- [ ] Transfer bars disappear for zero, unknown or complete totals without moving the counts.
- [ ] Context menus and stage More aim for 12–14 rows and never exceed 18 command rows. At 960 × 700 check fit, icons, shortcut alignment, → / ←, disabled reasons and submenu size.
- [ ] Popups, submenus and quote previews stay inside the window. Overlap with toolbars and caption buttons is 0 px² with ≥ 8 DIP clearance. No light rim appears in dark mode.
- [ ] In both themes disabled menu text reaches ≥ 4.5:1 contrast and disabled bar arrows ≥ 3:1.
- [ ] Tall tiles, long names and multiple badges still read as one item. Counts survive a cold start.
- [ ] Booru keeps source data, Save and Info accessible with one artist and many General tags.
- [ ] View applies changes in place. Reset and All settings reach the intended scope.
- [ ] Empty, filtered, waiting and failure states have distinct copy and the appropriate mascot.
- [ ] Limits show default, minimum, maximum and units. Check all 12 languages for new strings and unchanged Booru categories.
- [ ] Across all 12 languages find 0 size or rate labels matching `KB|MB|GB|kB` and 0 lost `_` characters in buttons, chips and menus.
- [ ] Keyboard and pointer reach the same actions. Focus returns safely after dismissal.
- [ ] Accessible names, reduced motion and preview privacy work without leaking hidden content.
- [ ] Shortcut checks cover macOS system, menu and text-entry conflicts as well as Windows and Linux.

### Repeatable design stories

The desktop harness uses `BooruReviewTestPlatform` with headless Avalonia, Skia,
HarfBuzz, Semi, Ursa and the workspace resources. The [design stories](../tests/MeowChan.DesktopTests/DesignStoryTests.cs)
measure layout and routed input. [DesignLint](../tests/MeowChan.DesktopTests/DesignLint/red-list.md)
checks source against a baseline. A tolerated finding is not an approved design exception.

| Story | Check |
| --- | --- |
| Dialog actions | At 420 DIP the status moves above wrapped actions. At 760 it fits alongside. Check spacing and primary-last order in actual bounds. |
| Destructive confirmation | Cancel has initial focus. Escape closes without confirmation and releases the owner. |
| Filter overlay | `OverlayReveal` under `motion-off` arranges focusable content at full opacity without a transition. |
| Archive actions | `ActionToolBar` with the installed Ursa template keeps grouped actions, overflow, spacing and bounds stable across widths. |

For a scheduled test run, use the pinned SDK from the repository root.

```sh
dotnet test tests/MeowChan.DesktopTests/MeowChan.DesktopTests.csproj \
  --filter 'FullyQualifiedName~DesignStoryTests|FullyQualifiedName~ActionToolBarRenderedStretchTests|FullyQualifiedName~DesignLintTests'
```

For native review in the allocated Linux display slot, use a matching Release smoke assembly.

```sh
python3 scripts/run-desktop-smoke.py \
  --assembly tests/MeowChan.DesktopSmoke/bin/Release/net10.0/MeowChan.DesktopSmoke.dll \
  --output artifacts/design-stories-native --review-artifacts \
  --registry --only dialog-frame --only action-dynamic --require-passed
```

Record visible focus, narrow and wide grouping, motion, native input and screen-reader
output separately from headless geometry. See the [render matrix](development/ui-render-matrix.md)
and [UI performance checklist](development/ui-performance-checklist.md).

## 9. Intentional exceptions

- **macOS window chrome.** `WindowChromeMode.NativeCaptionButtons` keeps native traffic
  lights, full screen and native corners while using the app caption. The shared
  system-title-bar fallback remains available for window-manager compatibility.
- **Footer navigation.** Page buttons follow label width with common padding
  (`Workspace.Footer.TabInset` 16 down to `Workspace.Footer.TabMinInset` 8) and
  4 DIP gaps. Keep the active page’s type size and weight stable (Workspace §2.1).
- **Full Reader.** Start with the thread list hidden. Archive retains its browsing list.
  Full-width posts remain opt-in in either host (Review a01 and R53). Keep the existing
  Archive Reader dock flush with the workspace edge in 1.2.0 (r158 11).
- **Tagging and dialogs.** Keep the editor visible during a deliberate tagging pass.
  Keep its heart, stars and label out of the preview bar. `DialogMediaStage` uses the picture
  and a reduced bar without Info sections (Stage §2.6). Gallery and focus mode retain
  the configurable viewer background.
- **Booru.** Use the browser pattern below. Source information belongs in the panel
  even when local media details would require a flyout.
- **Existing tabbed detail panels.** Keep the 1.1.2 component rules below wherever
  those components are still used. New docked previews follow section 3.

### Booru browser

In `BooruMediaSidebar`, show provider rating, score, dimensions, format and size in the
header as available. Keep the picture and single action row visible while scrolling
details. Place navigation, copy link, open in browser, More and enlarge before the
accent **Save** action on the right. Show progress, retry or Saved in the same slot.
Saved can lead to the verified copy in Media. A provider favorite count is a site statistic.
Keep local hearts, stars, labels, tag editing and the archive tab out of the browser.
F, R and digits must never write local data from a Booru result, even a saved one.

Start with **Source tags** open and **Info** collapsed. Restore both preferences
independently. Keep Info reachable even with many tags.
Stack the tag groups in reading order in narrow panels. At the configured tag-area
width (560 DIP by default), give General its own right column when it shares the
panel with another group. Use equal columns on side docks and give General 60% of
the column space on horizontal docks. Keep search terms visible when collapsing
long groups. Use `Workspace.TagCategory.Artist` and its category peers with text labels.
Click adds to the search draft, Shift-click excludes and right-click opens more actions.
Show this hint by the tags. Let the user collect terms before searching. Distinguish a
missing provider field from an empty list. Check the first fact remains visible when
opening Info (Browser §§1–5 and Astra, Booru 35–39).

### Existing tabbed detail panels

These legacy rules from 23 November 2026 apply only to the named components still
in use in Gallery, tagging Gallery, Reader and Media. Use the
[current stage rules](#3-media-sidebar-and-stage) for new previews.

- `MediaSidebarHeader` uses a 32 DIP row with tabs, `MediaPositionPill` and a visible
  square close button, separated by 8 DIP. Show “No. n / m” with “+” while resolving
  more items. Tagging counts the whole queue. Use the long form for the accessible
  name and tooltip. Honor the host’s keyboard commands.
- `MediaPanelSections` orders Rating → Tags → Info → Actions with one hairline between
  visible sections. Its 32 DIP full-width action rows have left-aligned labels.
  In the rating grid, put Clear to the right of the stars, Favorite below the first
  star and the value below Clear. Keep those axes for the larger popover stars.
  Bind ratings and tags to the displayed medium.
- `MediaSidebarFacts` distinguishes labels from values. Cap labels at 120 DIP and
  40% of the grid. Stack label over value below 260 DIP of content width. Shorten
  filenames in the middle and expose the complete name in the tooltip and Copy action.
  Keep hashes and raw provider values in explicitly opened Gallery details.

### Decisions on 12 December 2026

The [320 DIP tag indicator](#geometry-and-actions) and [shared Fit / Crop](#media-grids-and-pickers)
settle the earlier stage questions. Tom confirmed square corners except pills, German
“Beiträge” and the 340 DIP bottom dock default (r165 T1–T3).

### Open questions for Tom

- Should Booru side docks initially expand Info alongside Source tags (Review R53)?
  The [current default](#booru-browser) opens only Source tags (Browser §1).
