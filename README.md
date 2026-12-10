<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="Assets/meowchan-dark.png">
    <img src="Assets/meowchan.png" alt="MeowChan cat logo" width="256">
  </picture>
</p>

<h1 align="center">MeowChan</h1>

<p align="center"><strong>1.2.0</strong></p>

<p align="center">Read the thread, browse its media and play its videos, right beside your downloads. All of it stays offline.</p>

<p align="center">
  <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-win-x64.zip"><img alt="Download for Windows x64" src="https://img.shields.io/badge/Windows-x64-0078D6?style=for-the-badge&logo=windows&logoColor=white"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-arm64.dmg"><img alt="Download for macOS Apple Silicon" src="https://img.shields.io/badge/macOS-Apple%20Silicon-000000?style=for-the-badge&logo=apple&logoColor=white"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-x64.dmg"><img alt="Download for macOS Intel" src="https://img.shields.io/badge/macOS-Intel-555555?style=for-the-badge&logo=apple&logoColor=white"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-x64.AppImage"><img alt="Download for Linux x64" src="https://img.shields.io/badge/Linux-x64-C2410C?style=for-the-badge&logo=linux&logoColor=white"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-arm64.AppImage"><img alt="Download for Linux arm64" src="https://img.shields.io/badge/Linux-arm64-9A3412?style=for-the-badge&logo=linux&logoColor=white"></a>
</p>

<p align="center">
  <a href="https://github.com/grassmann-it/MeowChan/releases/latest"><img alt="Version" src="https://img.shields.io/github/v/release/grassmann-it/MeowChan?style=for-the-badge&label=version&color=0a7bbb"></a>
  <a href="https://github.com/grassmann-it/MeowChan/releases"><img alt="Downloads" src="https://img.shields.io/github/downloads/grassmann-it/MeowChan/total?style=for-the-badge&label=downloads&color=238636"></a>
  <a href="https://github.com/grassmann-it/MeowChan/stargazers"><img alt="Stars" src="https://img.shields.io/github/stars/grassmann-it/MeowChan?style=for-the-badge&logo=github&color=f5c518"></a>
</p>

MeowChan is a desktop app that watches imageboard threads and boards and saves original media and posts on your computer. You can search and read captured threads offline, browse your media, or export a thread as a portable HTML folder.

[**Get MeowChan 1.2.0 →**](https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.0) · [Quick start](#quick-start) · [User guide](docs/Help.md) · [Release notes](docs/releases/v1.2.0.md)

## Downloads

| Platform | Download 1.2.0 |
| --- | --- |
| Windows x64 | [ZIP](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-win-x64.zip) |
| macOS — Apple Silicon | [DMG](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-arm64.dmg) |
| macOS — Intel | [DMG](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-osx-x64.dmg) |
| Linux x64 | [AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-x64.AppImage) |
| Linux ARM64 | [AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/MeowChan-1.2.0-linux-arm64.AppImage) |

[All 1.2.0 packages, including Linux archives](https://github.com/grassmann-it/MeowChan/releases/tag/v1.2.0) · [SHA256 checksums](https://github.com/grassmann-it/MeowChan/releases/download/v1.2.0/SHA256SUMS)

**Platform status:** Linux is the platform tested by hand for this release. Windows and macOS should work, but were only validated by automated CI runs, and some of those tests still fail. If something breaks there, please [open an issue](https://github.com/grassmann-it/MeowChan/issues).

### Platform requirements and upgrades

All desktop packages include .NET. Linux requires glibc, an X11 or XWayland session and native graphics and font libraries. AppImages and bundled-VLC archives include VLC. For a system-VLC archive, install LibVLC 3 (3.0.20 or newer) and its media and output plugins. Windows and macOS were only validated by automated CI runs, with some tests still failing. The macOS app is ad-hoc signed and may need approval in Privacy & Security on first launch. [Platform requirements](docs/platform-support.md#upstream-requirements-checked-on-2026-10-10) · [Linux startup](docs/Help.md#linux-packages-and-startup) · [macOS first launch](docs/macos-signing.md)

Before opening a 1.1.x profile in 1.2.0, close MeowChan and any other writers. Back up the complete profile and all media folders, including external folders. On first launch, 1.2.0 creates a working copy and a verified pre-upgrade snapshot beside the old profile. Downloaded media stays in place. Returning to 1.1.3 requires a pre-upgrade copy because 1.1.3 cannot open a profile used by 1.2.0. [1.2.0 upgrade notes](docs/releases/v1.2.0.md#upgrading-from-11x) · [Backup guide](docs/Help.md#upgrading-and-backups)

## What you can do with MeowChan

- **Read a thread in Downloads.** Open **Details → Posts** to expand saved photos, follow replies inline or jump to the full Reader. [Downloads mini reader](docs/Help.md#downloads-mini-reader)
- **Watch threads and boards.** Follow a thread on a supported source such as 4chan or 8kun, or watch a board to discover new threads automatically. Preview the board’s threads and filter by title or opening post to choose which ones to follow. [Board watches](docs/Help.md#board-admission-and-exclusions)
- **Control your downloads.** Choose media types and size limits for all downloads or for a particular source, board or thread. Set a bandwidth limit, cap how many parallel transfers a single source may use, give a thread priority, or pause and resume unfinished transfers. After a brief network or server error, an automatic retry can continue an interrupted file with an HTTP byte range when the server supports it. Expired verification receipts can lead to background rechecks at a pace you set under **Settings → Downloads**. [Rules](docs/Help.md#rule-templates) · [Download scheduling](docs/Help.md#download-scheduling)
- **Read and search your archive.** Search captured posts, save a search, and follow quotes and replies in the Reader. Resume at a saved reading position, bookmark a post with a note, or arrange threads into a reading group. Export selected threads and their saved media as one offline HTML collection. [Archive searches](docs/Help.md#archive-filters-and-saved-searches) · [HTML export](docs/Help.md#portable-html-export)
- **Browse the Gallery and Media page.** Zoom in on a photo or play a saved clip in the Gallery. On the Media page, filter your collection by tag, type or rating, see which threads share an identical file, find visually similar local photos with **Find similar…** (opt-in perceptual-hash index), and export matching originals. You can also import your own files or browse read-only media folders. [Media filters](docs/Help.md#media-filters-and-focus-mode) · [Find similar photos](docs/Help.md#find-similar-photos) · [Importing files](docs/Help.md#importing-your-own-files)
- **Tag and rate what you save.** Give a thread or an exact media revision private tags. Work through untagged files in the tagging queue, apply a set of tags with a stamp, mark favourites with a heart and rate media from one to five stars. [Tagging queue](docs/Help.md#tagging-queue-and-settings) · [Media ratings](docs/Help.md#media-ratings)
- **Search Booru sources.** Keep separate search tabs, browse results as a list, grid or gallery, and inspect source tags beside the selected image. Save available originals or follow supported searches from **Downloads → Booru Watchers**. [Booru setup](docs/Help.md#set-up-booru) · [Source maturity and limits](docs/plugins/using-plugins.md#source-maturity-tiers-stable-beta-experimental)
- **Manage plugins and sources.** Choose the bundled sites for a new profile during setup or change them later under **Plugins → Sources**. The Plugins page groups sources by type and shows notices by saved on/off state, with next steps where available. Bundled source plugins can share worker processes, restart automatically after unexpected exits and isolate repeatedly crashing plugins into their own process for the session. Five local filters cover dimensions, file size and names, SHA-256 blocklists, animation and file formats, and PNG metadata. [Plugin guide and inventory](docs/plugins/README.md)
- **Make the interface yours.** New profiles start in Simple view. Choose Barebones for a compact layout or Advanced for more controls. Pick a light, dark, system, sepia or classic theme, choose one of six colour presets (each with its own heart and star colours), import a theme from Base16, KDE, VS Code, Windows Terminal or GTK, set fonts, rounding and density, and customise keyboard shortcuts and toolbars. The interface offers 12 languages, including ten preview translations that are stored compressed in the app and load when you choose them. Toolbars move actions that can change places into **More** when space runs out. Some actions always stay in that menu. [Desktop views](docs/Help.md#desktop-view-defaults) · [Toolbars](docs/Help.md#toolbar-layout) · [Language packs](docs/Help.md#language-packs) · [Keyboard shortcuts](docs/Help.md#customizing-shortcuts)
- **Run quietly in the tray.** Staggered watch startup, verification receipts, read budgets and process-wide disk-read diagnostics under **Status → Performance** keep background work calm and visible. Bundled source plugins can share worker processes to save memory. The network history graph keeps recording while the window is hidden. [Performance details](docs/releases/v1.2.0.md#performance)

## New in 1.2.0

### Your media, up front

- **Mini reader in Downloads.** Select a thread and read it on the spot. Expand saved photos, open replies under the post they answer and jump to the full Reader when you want more room. [Downloads and mini reader](docs/releases/v1.2.0.md#downloads-and-mini-reader)
- **Grid and stage.** The **Media** tab shows everything a thread has saved as a grid. Pick a tile to open it large on a resizable stage, photo or video, while the grid stays in reach. Use **←** and **→** to move through it across rows, and right-click for rating, tags, export and more.
- **The same media beside every list.** Media, Reader, Tagging and Booru keep the selected file large next to its details. In a narrow window the panel moves below the content.
- **Booru with the whole page in view.** Gallery keeps one image large with its source tags, and the rest of the page sits in the **Posts** dock as tiles or a list. Step between images and pages separately, or play supported clips in the preview. [Booru setup](docs/Help.md#set-up-booru) · [Source tiers](docs/plugins/using-plugins.md#source-maturity-tiers-stable-beta-experimental)
- **A more capable offline Reader.** Search within a thread, jump to a posting day and follow plain-text replies such as `>>123`. Open **Watched · n of m** in the header to check the thread now or jump to Downloads. [Reader search and navigation](docs/Help.md#reader-find-thread-overview-and-jump-to-day)

### Faster and calmer

- **Start working from the first frame.** All main pages are available as soon as the main window appears. On a warm start, Downloads shows your saved list until the live rows arrive.
- **Less work in the background.** MeowChan skips rereading files it has already verified and paces background checks with a read budget. During 1.2.0 development on Linux, this and other changes cut background CPU use by about 90% compared with an earlier internal 1.2.0 build. We have not measured it against 1.1.3. [Performance measurements](docs/releases/v1.2.0.md#performance)

### And more

- **A redesigned start dialog.** The theme-aware mascot and progress display accompany release highlights and the **Report a bug** and **Support development** links.
- **Opt-in Media Privacy.** Turn on **Blur local media previews** under **Settings → Reading & media** and choose the areas to cover.
- **Light and Dark throughout the workspace.** The Gallery, filmstrip and media controls follow the active theme. Try colors live in Theme Studio, import a palette or share a local `.meowpack` with fonts, icons and a mascot. [Theme Studio and packages](docs/Help.md#theme-studio-imports-and-theme-packages)
- **Toolbar labels adapt to available space.** Labels for higher-priority actions stay visible longer as the window narrows. [Toolbar layout](docs/Help.md#toolbar-layout)
- **Compare files and review Trash.** Compare similar photos and duplicate or conflicting imports in a large image view. Trash shows an image preview or an available video poster before you restore or permanently delete a file. [Find similar photos](docs/releases/v1.2.0.md#find-similar-photos)
- **Download and plugin timing.** New profiles start with a 5 MiB/s download bandwidth limit. On Windows, stalled downloads honor the read timeout from the first read, and plugin workers honor the restart delay after a failure. [Release notes](docs/releases/v1.2.0.md)
- **Confirm a download folder for several threads at once.** MeowChan checks files already in the folder, adopts matching originals and queues missing files. The progress display lets you stop the check between threads. [Download scheduling](docs/Help.md#download-scheduling)

[Full 1.2.0 changes](CHANGELOG.md#120) · [Upgrading and backups](docs/Help.md#upgrading-and-backups)

Earlier highlights: 1.1.3 added side-by-side reading of text-only posts, animated GIFs in the media sidebars, picture look-ups with SauceNAO, IQDB or Google Lens, and background cycling with **B** in the Gallery. [1.1.3 release notes](docs/releases/v1.1.3.md)

## Take a look around · 1.1.3 captures

In the **Gallery**, the heart and five stars mark this cat portrait as a favourite. Choose another photo from the filmstrip below. [All 12 screenshots and capture notes](docs/screenshots/1.1.3/README.md)

[![Five-star favourite beneath pink flowers, with a filmstrip of saved photos below](docs/screenshots/1.1.3/gallery-overview.png)](docs/screenshots/1.1.3/gallery-overview.png)

| Reader · meet Pirate | Media · sort by rating |
| --- | --- |
| [![Pirate curled up in a blanket, with the original post beside the photo](docs/screenshots/1.1.3/reader-pirate.png)](docs/screenshots/1.1.3/reader-pirate.png) | [![Cat photos sorted by rating with the selected portrait in the light sidebar](docs/screenshots/1.1.3/media-rating-sort-de.png)](docs/screenshots/1.1.3/media-rating-sort-de.png) |

| Booru · resize the sidebar | Tagging · queue and ratings |
| --- | --- |
| [![A widened Danbooru preview beside the search results, with a tooltip on the divider](docs/screenshots/1.1.3/booru-sidebar-divider.png)](docs/screenshots/1.1.3/booru-sidebar-divider.png) | [![A five-star favourite selected in a grid of cat photos queued for tagging](docs/screenshots/1.1.3/tagging-grid.png)](docs/screenshots/1.1.3/tagging-grid.png) |

| Archive · favourite threads | Gallery · transparency |
| --- | --- |
| [![Hearts beside saved threads with Pirate’s post open in the Reader](docs/screenshots/1.1.3/archive-favourite-hearts.png)](docs/screenshots/1.1.3/archive-favourite-hearts.png) | [![A checkerboard behind the cat’s ears and whiskers with the background menu open](docs/screenshots/1.1.3/gallery-checkerboard.png)](docs/screenshots/1.1.3/gallery-checkerboard.png) |

[Earlier captures](docs/screenshots/) · [1.2.0 gallery plan](Assets/screenshots/1.2.0/README.md) · [1.1.2](docs/screenshots/1.1.2/README.md) · [1.1.1](docs/screenshots/1.1.1/README.md) · [1.1.0](docs/screenshots/v1.1.0/README.md) · [1.0.1](docs/screenshots/v1.0.1/README.md) · [1.0.0](docs/screenshots/v1.0.0/README.md) · [0.9.0 layout and screenshots](docs/history/0.9.0-layout.md)

<!-- Publish this section after the four final release screenshots are in place.

## Take a look around · 1.2.0

[Full 1.2.0 gallery](Assets/screenshots/1.2.0/README.md#release-screenshots)

<a href="Assets/screenshots/1.2.0/rc-01-downloads-inline-reply-en-dark.png"><img src="Assets/screenshots/1.2.0/rc-01-downloads-inline-reply-en-dark.png" alt="Downloads shows a saved cat photo with the reply expanded underneath."></a>

*Read the reply right below the cat photo while you stay in Downloads.*

<a href="Assets/screenshots/1.2.0/rc-02-booru-danbooru-gallery-en-dark.png"><img src="Assets/screenshots/1.2.0/rc-02-booru-danbooru-gallery-en-dark.png" alt="A large Danbooru cat image sits beside its source tags and the current page’s thumbnails."></a>

*One Danbooru post up close, with its source tags and the rest of the page beside it.*

<a href="Assets/screenshots/1.2.0/rc-03-media-gallery-filmstrip-en-dark.png"><img src="Assets/screenshots/1.2.0/rc-03-media-gallery-filmstrip-en-dark.png" alt="A night photo from the Recent Photo Thread fills the Gallery above its filmstrip."></a>

*Open a photo from Media and browse the saved shots in the filmstrip.*

<a href="Assets/screenshots/1.2.0/rc-04-downloads-bottom-dock-de-dark.png"><img src="Assets/screenshots/1.2.0/rc-04-downloads-bottom-dock-de-dark.png" alt="A narrow German Downloads window shows the post and photo side by side below the download list."></a>

*At 900 pixels wide, the photo and its replies sit below the download list.*
-->

## Quick start

1. Choose your package under [Downloads](#downloads). On Windows, extract the whole ZIP and run `MeowChan.exe`. On macOS, open the DMG and drag `MeowChan.app` to Applications. On Linux, make the AppImage executable and run it, or extract a Linux archive and run `./MeowChan`.
2. Open **Settings**, choose a download folder and save. In **Downloads**, paste a supported thread or board URL and choose **Add**. For a board, review the threads you want to watch.
3. Open **Archive** after posts and media have been saved. Double-click a thread to read it, or right-click and choose **Open in gallery** or **Export as HTML**.

Moving from GChan? [Import your watches and saved files](docs/Help.md#moving-from-gchan) · [Deutsche Anleitung](docs/user-guide/gchan-umstieg.md)

## Build and run

From a source checkout, use the .NET 10 SDK specified in [global.json](global.json). Restore the locked dependencies, build the solution and start the desktop app.

```sh
dotnet restore MeowChan.sln -p:Configuration=Release --locked-mode
dotnet build MeowChan.sln -c Release --no-restore
dotnet run --project MeowChan.csproj -c Release --no-build --no-restore
```

To use the downloader in your own .NET application, build the library package locally with `dotnet pack libmeowchan/libmeowchan.csproj -c Release -o artifacts/packages`. [Library guide](libmeowchan/README.md) · [Package consumer sample](samples/LibMeowChan.Consumer/README.md)

## Contributing

To report a problem, include your MeowChan version, operating system, package and the steps that reproduce it. Corrections to the preview translations are welcome. [Open an issue](https://github.com/grassmann-it/MeowChan/issues/new) · [Language pack guide](Desktop/Localization/Packs/README.md)

For code changes, run `dotnet test MeowChan.sln -c Release`. For desktop changes, the smoke harness also exercises the interface with local fixtures. [Desktop smoke instructions](tests/MeowChan.DesktopSmoke/README.md) · [Dependency updates](docs/platform-support.md#dependency-restores-and-updates)

You can also support development through the About window or [via PayPal](https://www.paypal.com/donate/?hosted_button_id=YZEZM64SX7GVN).

## Use and sources

When downloading, storing or sharing content, respect the source’s access rules and the permissions for that content.

## License

MeowChan uses the Artistic License 2.0. The bundled Inter and Noto Sans fonts use the SIL Open Font License 1.1. [License](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)

Cat photos of Mila (grey) and Simba (orange) by Alexander Huxel. [Webentwicklung Huxel](https://webentwicklung-huxel.de/) · [Flickr](https://flickr.com/people/204852984@N05/)
