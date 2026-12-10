<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="Assets/meowchan-dark.png">
    <img src="Assets/meowchan.png" alt="MeowChan cat logo" width="256">
  </picture>
</p>

<h1 align="center">MeowChan</h1>

<p align="center"><strong>1.2.0</strong></p>

<p align="center">Read saved threads, browse their photos and play their videos right beside your downloads, all offline.</p>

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

MeowChan is a desktop app that watches imageboard threads and boards and saves their posts and original media on your computer. Read a thread in the mini reader, browse its media as a grid, in the Gallery or beside any list, search everything offline, or export a thread as a portable HTML folder.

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
- **Browse a thread as a grid with a stage.** The **Media** tab shows the thread’s saved files as tiles. Select one to open the photo or video large on a resizable stage beside the grid. [Grid and stage](docs/releases/v1.2.0.md#downloads-and-mini-reader)
- **Keep the selected file in view.** Media, Reader, Tagging and Booru show it large beside the list with its details, or below the content in a narrow window. [Media filters](docs/Help.md#media-filters-and-focus-mode)
- **Open the Gallery.** Zoom in on a photo, play a saved clip and move through the filmstrip. Mark favourites with a heart and rate media from one to five stars. [Gallery filmstrip](docs/Help.md#gallery-filmstrip--filmstreifen-in-der-galerie) · [Media ratings](docs/Help.md#media-ratings)
- **Search Booru sources.** Keep separate search tabs and browse results as a list, grid or gallery with source tags beside the selected image. Save available originals or follow supported searches from **Downloads → Booru Watchers**. [Booru setup](docs/Help.md#set-up-booru) · [Source maturity and limits](docs/plugins/using-plugins.md#source-maturity-tiers-stable-beta-experimental)
- **Watch threads and boards.** Follow a thread on a supported source such as 4chan or 8kun, or watch a board and choose which of its threads to follow. [Board watches](docs/Help.md#board-admission-and-exclusions)
- **Control your downloads.** Set media types and size limits globally or per source, board or thread. Limit bandwidth and parallel transfers, prioritise a thread, or pause and resume. [Rules](docs/Help.md#rule-templates) · [Download scheduling](docs/Help.md#download-scheduling)
- **Read and search your archive.** Search captured posts, follow quotes and replies in the Reader, bookmark posts and export threads with their media as an offline HTML collection. [Archive searches](docs/Help.md#archive-filters-and-saved-searches) · [HTML export](docs/Help.md#portable-html-export)
- **Sort your collection.** On the Media page, filter by tag, type or rating, tag files in a queue, find visually similar local photos (opt-in) and import your own files. [Tagging queue](docs/Help.md#tagging-queue-and-settings) · [Find similar photos](docs/Help.md#find-similar-photos) · [Importing files](docs/Help.md#importing-your-own-files)
- **Manage plugins and sources.** Choose the bundled sites during setup or later under **Plugins → Sources**. Five local filters cover dimensions, file size and names, SHA-256 blocklists, animation and file formats, and PNG metadata. [Plugin guide and inventory](docs/plugins/README.md)
- **Make the interface yours.** Choose the Barebones, Simple or Advanced view, a theme and colour preset, fonts, density, keyboard shortcuts and toolbars. The interface offers 12 languages, ten of them preview translations. [Desktop views](docs/Help.md#desktop-view-defaults) · [Toolbars](docs/Help.md#toolbar-layout) · [Language packs](docs/Help.md#language-packs) · [Keyboard shortcuts](docs/Help.md#customizing-shortcuts)
- **Run quietly in the tray.** Staggered watch checks and read budgets keep background work low, and **Status → Performance** shows what the app is doing. [Performance details](docs/releases/v1.2.0.md#performance)

## New in 1.2.0

**The biggest MeowChan update so far**, with nearly 4,000 commits since 1.1.3:

- 🖼️ **Media sidebar with a stage.** Grid, big photo and video player right beside your downloads.
- 🐱 **9 Booru sources instead of 1.** Danbooru is joined by AIBooru, e621, e926, Safebooru.org, Konachan, yande.re, Derpibooru and Gelbooru.com.
- ⚡ **Loading no longer blocks you.** Every main page is there from the first frame while your profile loads in the background.
- 🔋 **About 90% less background CPU** than our early 1.2.0 builds, measured on Linux.

### Your media, up front

- **Mini reader in Downloads.** Select a thread and read it on the spot. Expand saved photos, open replies under the post they answer and jump to the full Reader when you want more room. [Downloads and mini reader](docs/releases/v1.2.0.md#downloads-and-mini-reader)
- **Grid and stage.** The **Media** tab shows everything a thread has saved as a grid. Select a tile to open it large on a resizable stage, photo or video, while the grid stays in reach. **←** and **→** move through the files across rows, and a right-click offers rating, tags, export and more.
- **The media panel beside every list.** Media, Reader, Tagging and Booru keep the selected file large next to its details. In a narrow window the panel moves below the content.
- **Gallery in every theme.** The Gallery, filmstrip and media controls follow the active theme, Light included. In the Reader and the mini reader, hovering over a saved video can play a muted loop. [Reader and workflow](docs/releases/v1.2.0.md#reader-and-workflow)
- **Booru gallery with the whole page in view.** Gallery keeps one image large with its source tags, and the rest of the page sits in the **Posts** dock as tiles or a list. Step between images and pages separately, or play supported clips in the preview. [Booru setup](docs/Help.md#set-up-booru) · [Source tiers](docs/plugins/using-plugins.md#source-maturity-tiers-stable-beta-experimental)

### Faster and calmer

- **Start working from the first frame.** All main pages are available as soon as the main window appears. On a warm start, Downloads shows your saved list until the live rows arrive.
- **Easier on CPU and disk.** MeowChan now keeps its archive index and file checks across restarts, starts watches staggered instead of all at once and caps background reads (64 MiB/min by default). The 90% compares the finished work with an early internal 1.2.0 build on Linux; we have not measured 1.1.3. [Performance measurements](docs/releases/v1.2.0.md#performance)

### And more

- **Reader.** Search within a thread, jump to a posting day and follow plain-text replies such as `>>123`. **Watched · n of m** in the header checks the thread now or jumps to Downloads. [Reader search and navigation](docs/Help.md#reader-find-thread-overview-and-jump-to-day)
- **Compare and Trash.** Compare similar photos and duplicate or conflicting imports in a large image view. Trash shows a preview before you restore or permanently delete a file. [Find similar photos](docs/releases/v1.2.0.md#find-similar-photos)
- **Media Privacy (opt-in).** Turn on **Blur local media previews** under **Settings → Reading & media** and choose the areas to cover.
- **Themes.** Try colors live in Theme Studio, import a palette or share a local `.meowpack` with fonts, icons and a mascot. [Theme Studio and packages](docs/Help.md#theme-studio-imports-and-theme-packages)
- **Start dialog and toolbars.** The start dialog shows release highlights with **Report a bug** and **Support development** links. Toolbar labels stay visible longer for higher-priority actions as the window narrows. [Toolbar layout](docs/Help.md#toolbar-layout)
- **Downloads.** New profiles start with a 5 MiB/s bandwidth limit. Confirm a download folder for several threads at once: MeowChan adopts matching originals already in the folder and queues only missing files. [Download scheduling](docs/Help.md#download-scheduling)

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
