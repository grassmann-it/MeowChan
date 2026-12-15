<table>
  <tr>
    <td width="42%" valign="middle">
      <h1>
        <picture>
          <source media="(prefers-color-scheme: dark)" srcset="Assets/meowchan-dark.png">
          <img src="Assets/meowchan.png" alt="MeowChan cat logo" width="56" align="absmiddle">
        </picture>
        MeowChan
      </h1>
      <p>Desktop app for watching imageboard threads, boards, and Booru searches. Read saved threads, browse photos, and play videos offline.</p>
      <p><code>v1.2.0</code> · Windows · macOS · Linux</p>
      <p><a href="https://github.com/grassmann-it/MeowChan/releases/latest"><strong>⬇ Download latest →</strong></a> · <a href="#downloads">Packages</a> · <a href="docs/releases/v1.2.0.md">What’s new</a></p>
    </td>
    <td width="58%" align="center" valign="middle">
      <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/meowchan-1.2.0-walkthrough.mp4">
        <img src="Assets/screenshots/1.2.0/video-poster.png" alt="Watch the MeowChan 1.2.0 walkthrough video (1:49 MP4)" width="500">
      </a>
      <br>
      <sub><strong>Demo video:</strong> <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/meowchan-1.2.0-walkthrough.mp4"><strong>▶ Walkthrough (1:49)</strong></a> · <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/meowchan-1.2.0-teaser.mp4">▶ Teaser (1:15)</a></sub>
    </td>
  </tr>
</table>

<p align="center">
  <a href="https://github.com/grassmann-it/MeowChan/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/grassmann-it/MeowChan?style=flat&amp;label=release&amp;color=0969da"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases/latest"><img alt="Release date" src="https://img.shields.io/github/release-date/grassmann-it/MeowChan?style=flat&amp;label=released&amp;color=0969da"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases"><img alt="Total downloads" src="https://img.shields.io/github/downloads/grassmann-it/MeowChan/total?style=flat&amp;label=downloads&amp;color=238636"></a>
  <a href="https://github.com/grassmann-it/MeowChan/blob/main/LICENSE"><img alt="License: Artistic 2.0" src="https://img.shields.io/badge/license-Artistic%202.0-0969da?style=flat"></a>
  <a href="https://github.com/grassmann-it/MeowChan/commits"><img alt="Last commit" src="https://img.shields.io/github/last-commit/grassmann-it/MeowChan?style=flat&amp;label=last%20commit&amp;color=57606a"></a>
  <a href="https://github.com/grassmann-it/MeowChan/stargazers"><img alt="GitHub stars" src="https://img.shields.io/github/stars/grassmann-it/MeowChan?style=flat&amp;logo=github&amp;label=stars&amp;color=bf8700"></a>
  <br>
  <a href="https://github.com/grassmann-it/MeowChan/blob/main/global.json"><img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-512BD4?style=flat&amp;logo=dotnet&amp;logoColor=white"></a>
  <a href="https://github.com/grassmann-it/MeowChan/blob/main/Directory.Build.props"><img alt="Avalonia 12" src="https://img.shields.io/badge/Avalonia-12-8B44AC?style=flat"></a>
  <a href="https://github.com/grassmann-it/MeowChan/blob/main/docs/plugins/README.md"><img alt="27 built-in sources" src="https://img.shields.io/badge/sources-18%20boards%20%C2%B7%209%20boorus-0e7490?style=flat"></a>
  <a href="https://github.com/grassmann-it/MeowChan/tree/main/MeowChan.PluginSdk"><img alt="C# Plugin SDK" src="https://img.shields.io/badge/plugins-C%23%20SDK-0e7490?style=flat"></a>
  <a href="https://github.com/grassmann-it/MeowChan/tree/main/Desktop/Localization/Packs"><img alt="12 UI languages" src="https://img.shields.io/badge/UI-12%20languages-57606a?style=flat"></a>
</p>

## Downloads

[**Latest release →**](https://github.com/grassmann-it/MeowChan/releases/latest) · [v1.2.0 packages & Linux archives](https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.0) · [SHA256SUMS](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/SHA256SUMS) · [Release notes](docs/releases/v1.2.0.md) · [User guide](docs/Help.md) · [Quick start](#quick-start)

| Platform | Download (1.2.0) |
| --- | --- |
| **Windows** | [x64 ZIP](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-win-x64.zip) |
| **macOS** | [Apple Silicon DMG](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-arm64.dmg) · [Intel DMG](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-x64.dmg) |
| **Linux** | [x64 AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-x64.AppImage) · [ARM64 AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-arm64.AppImage) · [All archives (tar.gz)](https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.0) |

<details>
<summary>Platform requirements and upgrading from 1.1.x</summary>

All desktop packages include .NET. Linux requires glibc, an X11 or XWayland session and native graphics and font libraries. AppImages and bundled-VLC archives include VLC. For a system-VLC archive, install LibVLC 3 (3.0.20 or newer) and its media and output plugins. The macOS app is ad-hoc signed and may need approval in Privacy & Security on first launch. [Platform requirements](docs/platform-support.md#upstream-requirements-checked-on-2026-10-10) · [Linux startup](docs/Help.md#linux-packages-and-startup) · [macOS first launch](docs/macos-signing.md)

Before opening a 1.1.x profile in 1.2.0, close MeowChan and any other writers. Back up the complete profile and all media folders, including external folders. On first launch, 1.2.0 creates a working copy and a verified pre-upgrade snapshot beside the old profile. Downloaded media stays in place. Returning to 1.1.3 requires a pre-upgrade copy because 1.1.3 cannot open a profile used by 1.2.0. [1.2.0 upgrade notes](docs/releases/v1.2.0.md#upgrading-from-11x) · [Backup guide](docs/Help.md#upgrading-and-backups)

</details>

## Features at a glance

<table>
  <tr>
    <td align="center" valign="top" width="33%">
      <a href="Assets/screenshots/1.2.0/gifs/meowchan-sidebar-autohide.gif"><img src="Assets/screenshots/1.2.0/gifs/meowchan-sidebar-autohide.gif" alt="Animated: Media sidebar overlay with controls fading out when idle to leave the full photo." width="280"></a><br>
      <strong>Auto-hide media stage</strong><br>
      <sub>Overlay controls fade away when idle</sub>
    </td>
    <td align="center" valign="top" width="33%">
      <a href="Assets/screenshots/1.2.0/gifs/meowchan-details-dock.gif"><img src="Assets/screenshots/1.2.0/gifs/meowchan-details-dock.gif" alt="Animated: Downloads details panel docked below the list, expanded to full height, and docked back on the right." width="280"></a><br>
      <strong>Dockable details</strong><br>
      <sub>Dock posts and media right, left, or below</sub>
    </td>
    <td align="center" valign="top" width="33%">
      <a href="Assets/screenshots/1.2.0/gifs/meowchan-media-gallery.gif"><img src="Assets/screenshots/1.2.0/gifs/meowchan-media-gallery.gif" alt="Animated: Gallery stepping through saved cat photos with the arrow keys above the filmstrip." width="280"></a><br>
      <strong>Gallery &amp; filmstrip</strong><br>
      <sub>Step through saved photos and rate them</sub>
    </td>
  </tr>
  <tr>
    <td align="center" valign="top" width="33%">
      <a href="Assets/screenshots/1.2.0/gifs/meowchan-booru-hover.gif"><img src="Assets/screenshots/1.2.0/gifs/meowchan-booru-hover.gif" alt="Animated: Booru search grid enlarging tiles on hover beside source tags and post details." width="280"></a><br>
      <strong>9 Booru sources</strong><br>
      <sub>Hover to zoom tiles beside source tags</sub>
    </td>
    <td align="center" valign="top" width="33%">
      <a href="Assets/screenshots/1.2.0/gifs/meowchan-reader-thread.gif"><img src="Assets/screenshots/1.2.0/gifs/meowchan-reader-thread.gif" alt="Animated: Opening a saved photo's post details and jumping directly into its thread in the Reader." width="280"></a><br>
      <strong>Offline thread Reader</strong><br>
      <sub>Jump from any saved photo to its thread</sub>
    </td>
    <td align="center" valign="top" width="33%">
      <a href="Assets/screenshots/1.2.0/gifs/meowchan-archive-calendar.gif"><img src="Assets/screenshots/1.2.0/gifs/meowchan-archive-calendar.gif" alt="Animated: Archive view using the Jump to day calendar to move through saved posts." width="280"></a><br>
      <strong>Archive &amp; Jump to day</strong><br>
      <sub>Search threads offline or pick a date</sub>
    </td>
  </tr>
  <tr>
    <td align="center" valign="top" width="33%">
      <a href="Assets/screenshots/1.2.0/gifs/meowchan-downloads-paste.gif"><img src="Assets/screenshots/1.2.0/gifs/meowchan-downloads-paste.gif" alt="Animated: Pasting a thread URL into Downloads to add it immediately and start saving media." width="280"></a><br>
      <strong>Paste to start watching</strong><br>
      <sub>Drop in a thread or board URL to save it</sub>
    </td>
    <td align="center" valign="top" width="33%">
      <a href="Assets/screenshots/1.2.0/gifs/meowchan-plugins-sources.gif"><img src="Assets/screenshots/1.2.0/gifs/meowchan-plugins-sources.gif" alt="Animated: Sources and plugins overview listing 27 built-in sources across 18 imageboards and 9 boorus." width="280"></a><br>
      <strong>27 sources &amp; plugins</strong><br>
      <sub>18 imageboards, 9 Boorus, and C# plugins</sub>
    </td>
    <td align="center" valign="top" width="33%">
      <a href="Assets/screenshots/1.2.0/gifs/meowchan-themes.gif"><img src="Assets/screenshots/1.2.0/gifs/meowchan-themes.gif" alt="Animated: Settings switching between Dark and Light themes." width="280"></a><br>
      <strong>Themes &amp; OLED Dark</strong><br>
      <sub>OLED Dark, soft Dark, Light, and accents</sub>
    </td>
  </tr>
</table>

<p align="center">
  <sub><a href="Assets/screenshots/1.2.0/README.md"><strong>More 1.2.0 screenshots →</strong></a> · <a href="Assets/screenshots/1.2.0/README.md#promo-screenshots">24 full-res promo captures</a> · <a href="Assets/screenshots/1.2.0/README.md#release-screenshots">Release capture notes</a></sub>
</p>

MeowChan 1.2.0 is the biggest update so far for UX, UI, and quality of life. Honestly, I’m running out of ideas for what else to build—if you’re missing something or have wishes, ideas, or bugs to report, please [open a GitHub issue](https://github.com/grassmann-it/MeowChan/issues/new). 1.2.1 is already planned and on the way, focused on performance and polish.

## Quick start

1. Choose your package under [Downloads](#downloads). On Windows, extract the whole ZIP and run `MeowChan.exe`. On macOS, open the DMG and drag `MeowChan.app` to Applications. On Linux, make the AppImage executable and run it, or extract a Linux archive and run `./MeowChan`.
2. Open **Settings**, choose a download folder and save. In **Downloads**, paste a supported thread or board URL and choose **Add**. For a board, review the threads you want to watch.
3. Open **Archive** after posts and media have been saved. Double-click a thread to read it, or right-click and choose **Open in gallery** or **Export thread as HTML**.

Moving from GChan? [Import your watches and saved files](docs/Help.md#moving-from-gchan) · [Deutsche Anleitung](docs/user-guide/gchan-umstieg.md)

## New in 1.2.0

- 🖼️ **Overlay media sidebar with auto-hide.** Full-height photo and video stage with translucent controls that fade out when idle—right beside your downloads, media, archive and reader.
- 🐱 **More Booru sources.** Danbooru is joined by AIBooru, e621, e926, Safebooru.org, Konachan, yande.re, Derpibooru and Gelbooru.com.
- ⚡ **Open the main pages while your profile loads.** Actions that write to the profile become available after verification.

[Full 1.2.0 changes](CHANGELOG.md#120) · [Release notes](docs/releases/v1.2.0.md) · [Upgrading and backups](docs/Help.md#upgrading-and-backups)

<details>
<summary>All 1.2.0 highlights</summary>

### Your media, up front

- **Mini reader in Downloads.** Select a thread and read it on the spot. Filter posts, expand saved photos, open replies under or beside short posts and jump to the full Reader when you want more room. [Downloads and mini reader](docs/releases/v1.2.0.md#downloads-and-mini-reader)
- **Grid and stage.** The **Media** tab shows everything a thread has saved as a grid. Select a tile to open it large on a resizable stage, photo or video, while the grid stays in reach. **←** and **→** move through the files across rows (holding an arrow key skips intermediate tiles), and a right-click offers rating, tags, export and more.
- **A dockable media panel with an auto-hiding overlay.** Downloads, Media, Archive, Reader, Tagging and Booru give the selected media a stage with relevant details and actions. In Downloads, Media, Archive and Reader, compact controls sit as a translucent overlay that hides after an idle delay (configurable, or switch to fixed bars in Settings).
- **Gallery in every theme.** The Gallery, filmstrip and media controls follow the active theme, Light included. In the Reader and the mini reader, hovering over a saved video can play a muted loop. [Reader and Archive](docs/releases/v1.2.0.md#reader-and-archive)
- **Booru gallery with the whole page in view.** Gallery keeps one image large with its source tags, and the rest of the page sits in the **Posts** dock as tiles or a list. Step between images and pages separately, or play supported clips in the preview. [Booru setup](docs/Help.md#set-up-booru) · [Source tiers](docs/plugins/using-plugins.md#source-maturity-tiers-stable-beta-experimental)

### Startup and background work

- **Start working from the first frame.** All main pages are available as soon as the main window appears. On a warm start, Downloads shows your saved list until the live rows arrive.
- **Less background work.** MeowChan keeps its archive index and file checks across restarts, staggers the first checks of restored watches and limits background reads (64 MiB/min by default for each of the two read budgets); responsiveness is confirmed in dogfood use. [Performance details](docs/releases/v1.2.0.md#performance)

### And more

- **Reader.** Search within a thread, jump to a posting day and follow plain-text replies such as `>>123`. Open the thread status in the header to check the thread or jump to Downloads. [Reader search and navigation](docs/Help.md#reader-find-thread-overview-and-jump-to-day)
- **Compare and Trash.** Compare similar photos and duplicate or conflicting imports in a large image view. Trash shows a preview before you restore or permanently delete a file. [Find similar photos](docs/releases/v1.2.0.md#find-similar-photos)
- **Media Privacy (opt-in).** Turn on **Blur local media previews** under **Settings → Reading & media** and choose the areas to cover.
- **Themes.** **Dark** uses pure black for OLED screens while **Dark (soft)** keeps the softer gray palette, both with your saved or system accent. Try colors live in Theme Studio, import a palette or share a local `.meowpack` with fonts, icons and a mascot. [Theme Studio and packages](docs/Help.md#theme-studio-imports-and-theme-packages)
- **Start dialog and toolbars.** The start dialog shows release highlights with **Report a bug** and **Support development** links. Toolbar labels stay visible longer for higher-priority actions as the window narrows. [Toolbar layout](docs/Help.md#toolbar-layout)
- **Downloads.** New profiles start with a 5 MiB/s bandwidth limit. Confirm a download folder for several threads at once: MeowChan adopts matching originals already in the folder and queues only missing files. [Download scheduling](docs/Help.md#download-scheduling)

</details>

## What you can do with MeowChan

<details>
<summary>Full feature overview and guide links</summary>

MeowChan watches imageboard threads, boards, and Booru searches and saves their posts and original media on your computer. Read a thread in the mini reader, browse its media as a grid, in the Gallery or beside any list, search everything offline, or export a thread as a portable HTML folder.

- **Read a thread in Downloads.** Open **Details → Posts** to expand saved photos, follow replies inline or jump to the full Reader. [Downloads mini reader](docs/Help.md#downloads-mini-reader)
- **Browse a thread as a grid with a stage.** The **Media** tab shows the thread’s saved files as tiles. Select one to open the photo or video large on a resizable stage beside the grid. [Grid and stage](docs/releases/v1.2.0.md#downloads-and-mini-reader)
- **Keep the selected file in view.** Dock the media panel and its details on the left, right, top or bottom, as space allows. [Media filters](docs/Help.md#media-filters-and-focus-mode)
- **Open the Gallery.** Zoom in on a photo, play a saved clip and move through the filmstrip. Mark favourites with a heart and rate media from one to five stars. [Gallery filmstrip](docs/Help.md#gallery-filmstrip--filmstreifen-in-der-galerie) · [Media ratings](docs/Help.md#media-ratings)
- **Search Booru sources.** Keep separate search tabs and browse results as a list, grid or gallery with source tags beside the selected image. Save available originals or follow supported searches from **Downloads → Booru Watchers**. [Booru setup](docs/Help.md#set-up-booru) · [Source maturity and limits](docs/plugins/using-plugins.md#source-maturity-tiers-stable-beta-experimental)
- **Watch threads and boards.** Follow a thread on a supported source such as 4chan or 8kun, or watch a board and choose which of its threads to follow. [Board watches](docs/Help.md#board-admission-and-exclusions)
- **Control your downloads.** Set media types and size limits globally or per source, board or thread. Limit bandwidth and parallel transfers, prioritise a thread, or pause and resume. [Rules](docs/Help.md#rule-templates) · [Download scheduling](docs/Help.md#download-scheduling)
- **Read and search your archive.** Search captured posts, follow quotes and replies in the Reader, bookmark posts and export threads with their media as an offline HTML collection. [Archive searches](docs/Help.md#archive-filters-and-saved-searches) · [HTML export](docs/Help.md#portable-html-export)
- **Sort your collection.** On the Media page, filter by tag, type or rating, tag files in a queue, find visually similar local photos (opt-in) and import your own files. [Tagging queue](docs/Help.md#tagging-queue-and-settings) · [Find similar photos](docs/Help.md#find-similar-photos) · [Importing files](docs/Help.md#importing-your-own-files)
- **Manage plugins and sources.** Choose the bundled sites during setup or later under **Plugins → Sources**. Five local filters cover dimensions, file size and names, SHA-256 blocklists, animation and file formats, and PNG metadata. [Plugin guide and inventory](docs/plugins/README.md)
- **Make the interface yours.** Choose the Barebones, Simple or Advanced view, a theme and colour preset, fonts, density, keyboard shortcuts and toolbars. The interface offers 12 languages, ten of them preview translations. [Desktop views](docs/Help.md#desktop-view-defaults) · [Toolbars](docs/Help.md#toolbar-layout) · [Language packs](docs/Help.md#language-packs) · [Keyboard shortcuts](docs/Help.md#customizing-shortcuts)
- **Run quietly in the tray.** Staggered watch checks and read budgets keep background work low, and **Status → Performance** shows what the app is doing. [Performance details](docs/releases/v1.2.0.md#performance)

</details>

<details>
<summary>Earlier releases &amp; screenshot archive</summary>

Earlier highlights: 1.1.3 added side-by-side reading of text-only posts, animated GIFs in the media sidebars, picture look-ups with SauceNAO, IQDB or Google Lens, and background cycling with **B** in the Gallery. [1.1.3 release notes](docs/releases/v1.1.3.md)

[All 12 screenshots from 1.1.3](docs/screenshots/1.1.3/README.md) · [Earlier captures](docs/screenshots/) · [1.1.2](docs/screenshots/1.1.2/README.md) · [1.1.1](docs/screenshots/1.1.1/README.md) · [1.1.0](docs/screenshots/v1.1.0/README.md) · [1.0.1](docs/screenshots/v1.0.1/README.md) · [1.0.0](docs/screenshots/v1.0.0/README.md) · [0.9.0 layout and screenshots](docs/history/0.9.0-layout.md)

</details>

## Build and run

From a source checkout, use the .NET 10 SDK specified in [global.json](global.json). Restore the locked dependencies, build the solution and start the desktop app.

```sh
dotnet restore MeowChan.sln -p:Configuration=Release --locked-mode
dotnet build MeowChan.sln -c Release --no-restore
dotnet run --project MeowChan.csproj -c Release --no-build --no-restore
```

To use the downloader in your own .NET application, build the library package locally with `dotnet pack libmeowchan/libmeowchan.csproj -c Release -o artifacts/packages`. [Library guide](libmeowchan/README.md) · [Package consumer sample](samples/LibMeowChan.Consumer/README.md)

## Contributing

All desktop UI changes and reviews must follow the [MeowChan design language](docs/design.md).

To report a problem, include your MeowChan version, operating system, package and the steps that reproduce it. Corrections to the preview translations are welcome. [Open an issue](https://github.com/grassmann-it/MeowChan/issues/new) · [Language pack guide](Desktop/Localization/Packs/README.md)

For code changes, run `dotnet test MeowChan.sln -c Release`. For desktop changes, the smoke harness also exercises the interface with local fixtures. [Desktop smoke instructions](tests/MeowChan.DesktopSmoke/README.md) · [Dependency updates](docs/platform-support.md#dependency-restores-and-updates)

You can also support development through the About window or [via PayPal](https://www.paypal.com/donate/?hosted_button_id=YZEZM64SX7GVN).

## Use and sources

When downloading, storing or sharing content, respect the source’s access rules and the permissions for that content.

## License

MeowChan uses the Artistic License 2.0. The bundled Inter and Noto Sans fonts use the SIL Open Font License 1.1. [License](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)

Cat photos of Mila (grey) and Simba (orange) by Alexander Huxel. [Webentwicklung Huxel](https://webentwicklung-huxel.de/) · [Flickr](https://flickr.com/people/204852984@N05/)
