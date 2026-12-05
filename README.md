<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="Assets/meowchan-dark.png">
    <img src="Assets/meowchan.png" alt="MeowChan cat logo" width="256">
  </picture>
</p>

<h1 align="center">MeowChan</h1>

<p align="center"><strong>1.1.3 · Latest release</strong></p>

<p align="center">Original media. Better viewing. Your archive, offline.</p>

MeowChan is a desktop app that watches imageboard threads and boards and saves original media and posts on your computer. You can search and read captured threads offline, browse your media, or export a thread as a portable HTML folder.

[**Get MeowChan 1.1.3 →**](https://github.com/grassmann-it/MeowChan/releases/tag/v1.1.3) · [Quick start](#quick-start) · [User guide](docs/Help.md) · [Release notes](docs/releases/v1.1.3.md)

## What you can do with MeowChan

- **Watch threads and boards.** Follow a thread on a supported source such as 4chan or 8kun, or watch a board to discover new threads automatically. Preview the board’s threads and filter by title or opening post to choose which ones to follow. [Board watches](docs/Help.md#board-admission-and-exclusions)
- **Control your downloads.** Choose media types and size limits for all downloads or for a particular source, board or thread. Set a bandwidth limit, give a thread priority, or pause and resume unfinished transfers. After a brief network or server error, an automatic retry can continue an interrupted file with an HTTP byte range when the server supports it. [Rules](docs/Help.md#rule-templates) · [Download scheduling](docs/Help.md#download-scheduling)
- **Read and search your archive.** Search captured posts, save a search, and follow quotes and replies in the Reader. Resume at a saved reading position, bookmark a post with a note, or arrange threads into a reading group. Export selected threads and their saved media as one offline HTML collection. [Archive searches](docs/Help.md#archive-filters-and-saved-searches) · [HTML export](docs/Help.md#portable-html-export)
- **Browse the Gallery and Media page.** Zoom in on a photo or play a saved clip in the Gallery. On the Media page, filter your collection by tag, type or rating, see which threads share an identical file, and export matching originals. You can also import your own files or browse read-only media folders. [Media filters](docs/Help.md#media-filters-and-focus-mode) · [Importing files](docs/Help.md#importing-your-own-files)
- **Tag and rate what you save.** Give a thread or an exact media revision private tags. Work through untagged files in the tagging queue, apply a set of tags with a stamp, mark favourites with a heart and rate media from one to five stars. [Tagging queue](docs/Help.md#tagging-queue-and-settings) · [Media ratings](docs/Help.md#media-ratings)
- **Search Booru sources.** Browse tag searches as a list, grid or gallery and restore saved search tabs at startup. Choose **Download original** to save an available original. Gelbooru.com requires an API key and numeric user ID. Approve access for searches and single posts or separately for watchers. [Booru setup](docs/Help.md#set-up-booru) · [Booru accounts](docs/Help.md#booru-accounts)
- **Manage plugins and sources.** In 1.2, choose the bundled sites for a new profile during setup or change them later under **Plugins → Sources**. Five local filters cover dimensions, file size and names, SHA-256 blocklists, animation and file formats, and PNG metadata. [Plugin guide and inventory](docs/plugins/README.md)
- **Make the interface yours.** New profiles start in Simple view. Choose Barebones for a compact layout or Advanced for more controls. Pick a light or dark theme, choose one of six colour presets (each with its own heart and star colours), and customise keyboard shortcuts. The interface offers 12 languages, including ten preview translations. [Desktop views](docs/Help.md#desktop-view-defaults) · [Language packs](docs/Help.md#language-packs) · [Keyboard shortcuts](docs/Help.md#customizing-shortcuts)

## New in 1.1.3

- Read a text-only post and its saved replies side by side with the thread in the Reader.
- Watch selected GIFs in the media sidebars with interface animations enabled. Booru plays animated previews and samples from the source.
- Look up a picture’s public URL with SauceNAO, IQDB or Google Lens from its context menu.
- Press **B** in the Gallery to cycle picture backgrounds, or choose **Flip horizontally** to mirror the current image or video.

[Full 1.1.3 release notes](docs/releases/v1.1.3.md)

## Take a look around · 1.1.3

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

<!-- RELEASE-GALLERY-1.2.0:START:readme -->
<!--
## Take a look around · 1.2.0

All 1.2.0 captures use a fixed 1600×1000 window over a neutral SFW demo profile in light and dark themes. [All 1.2.0 screenshots and capture notes](Assets/screenshots/1.2.0/README.md)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/downloads-details-en-dark.png">
  <img src="Assets/screenshots/1.2.0/downloads-details-en-light.png" alt="MeowChan 1.2.0 — Downloads workspace with docked Details inspector">
</picture>

| Thread Reader | Media & Gallery |
| --- | --- |
| <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/reader-en-dark.png"><img src="Assets/screenshots/1.2.0/reader-en-light.png" alt="MeowChan 1.2.0 — Offline Thread Reader with quotes, replies, and media sidebar"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/media-gallery-en-dark.png"><img src="Assets/screenshots/1.2.0/media-gallery-en-light.png" alt="MeowChan 1.2.0 — Media and Gallery viewer with filmstrip and ratings"></picture> |

| Tagging | Booru Gallery |
| --- | --- |
| <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/tagging-en-dark.png"><img src="Assets/screenshots/1.2.0/tagging-en-light.png" alt="MeowChan 1.2.0 — Tagging queue with stamp set and quick-tag panel"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/booru-gallery-en-dark.png"><img src="Assets/screenshots/1.2.0/booru-gallery-en-light.png" alt="MeowChan 1.2.0 — Booru search and inline gallery over SFW demo posts"></picture> |

| Booru Watchers | Sources & Plugins |
| --- | --- |
| <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/booru-watchers-en-dark.png"><img src="Assets/screenshots/1.2.0/booru-watchers-en-light.png" alt="MeowChan 1.2.0 — Booru watchers overview and status indicators"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/plugins-en-dark.png"><img src="Assets/screenshots/1.2.0/plugins-en-light.png" alt="MeowChan 1.2.0 — Merged Sources and Plugins page"></picture> |

| Settings | Status & Performance |
| --- | --- |
| <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/settings-en-dark.png"><img src="Assets/screenshots/1.2.0/settings-en-light.png" alt="MeowChan 1.2.0 — Settings editor with category navigation and search"></picture> | <picture><source media="(prefers-color-scheme: dark)" srcset="Assets/screenshots/1.2.0/status-performance-en-dark.png"><img src="Assets/screenshots/1.2.0/status-performance-en-light.png" alt="MeowChan 1.2.0 — Status page with Statistics, Performance diagnostics, and Diagnostics"></picture> |
-->
<!-- RELEASE-GALLERY-1.2.0:END -->

## Quick start

1. Choose your package below. On Windows, extract the whole ZIP and run `MeowChan.exe`. On macOS, open the DMG and drag `MeowChan.app` to Applications. On Linux, make the AppImage executable and run it, or extract a Linux archive and run `./MeowChan`.
2. Open **Settings**, choose a download folder and save. In **Downloads**, paste a supported thread or board URL and choose **Add**. For a board, review the threads you want to watch.
3. Open **Archive** after posts and media have been saved. Double-click a thread to read it, or right-click and choose **Open in gallery** or **Export as HTML**.

Moving from GChan? [Import your watches and saved files](docs/Help.md#moving-from-gchan) · [Deutsche Anleitung](docs/user-guide/gchan-umstieg.md)

## Downloads

| Platform | Download 1.1.3 |
| --- | --- |
| Windows x64 | [ZIP](https://github.com/grassmann-it/MeowChan/releases/download/v1.1.3/01-MeowChan-1.1.3-win-x64.zip) |
| macOS — Apple Silicon | [DMG](https://github.com/grassmann-it/MeowChan/releases/download/v1.1.3/02-MeowChan-1.1.3-osx-arm64.dmg) |
| macOS — Intel | [DMG](https://github.com/grassmann-it/MeowChan/releases/download/v1.1.3/03-MeowChan-1.1.3-osx-x64.dmg) |
| Linux x64 | [AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.1.3/04-MeowChan-1.1.3-linux-x64.AppImage) |
| Linux ARM64 | [AppImage](https://github.com/grassmann-it/MeowChan/releases/download/v1.1.3/05-MeowChan-1.1.3-linux-arm64.AppImage) |

[All 1.1.3 packages, including Linux archives](docs/releases/v1.1.3.md#downloads) · [SHA256 checksums](https://github.com/grassmann-it/MeowChan/releases/download/v1.1.3/SHA256SUMS) · [Package validation](docs/releases/v1.1.3.md#validation-status)

### Platform requirements and upgrades

All desktop packages include .NET. Linux requires glibc, an X11 or XWayland session and native graphics and font libraries. AppImages and bundled-VLC archives include VLC. For a system-VLC archive, install LibVLC 3 (3.0.20 or newer) and its media and output plugins. The macOS app is ad-hoc signed and may need approval in Privacy & Security on first launch. [Platform requirements](docs/platform-support.md#upstream-requirements-checked-on-2026-10-10) · [Linux startup](docs/Help.md#linux-packages-and-startup) · [macOS first launch](docs/macos-signing.md)

Before upgrading, close MeowChan and any other writers, then back up the complete profile and media folders. Keep that copy separate so you can restore it if you need to go back. A profile used by 1.2.0 cannot be downgraded to 1.1.3; only a backup made before the upgrade runs with 1.1.3 again. [Backup guide](docs/Help.md#upgrading-and-backups) · [1.1.1 upgrade notes](docs/releases/v1.1.1.md#upgrading-from-110) · [1.1.0 upgrade notes](docs/releases/v1.1.0.md#upgrading-from-102)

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

You can also support development through the About window or [donate via PayPal](https://www.paypal.com/donate/?hosted_button_id=5BR4MK748PDSQ).

## Use and sources

When downloading, storing or sharing content, respect the source’s access rules and the permissions for that content.

## License

MeowChan uses the Artistic License 2.0. The bundled Inter and Noto Sans fonts use the SIL Open Font License 1.1. [License](LICENSE) · [Third-party notices](THIRD-PARTY-NOTICES.md)

Cat photos of Mila (grey) and Simba (orange) by Alexander Huxel. [Webentwicklung Huxel](https://webentwicklung-huxel.de/) · [Flickr](https://flickr.com/people/204852984@N05/)
