# Public desktop plugin inventory

The MeowChan 1.2.0 build uses an explicit allowlist for the public desktop package.
The package contains exactly the 22 bundle identities below, their generated
manifests and assemblies, the 15 editable example and filter source files, and
the editable Szurubooru instance template.
The official post-search bundles provide Danbooru and AIBooru (Danbooru), e621 and e926,
Safebooru.org and Gelbooru.com (Gelbooru 0.2), Konachan and yande.re (Moebooru), and Derpibooru (Philomena).

## Bundled plugin identities

Every row produces `plugins/<identity>.plugin.json` and
`plugins/assemblies/<identity>.dll` in the application package.

| Group | Assembly identity |
| --- | --- |
| Official | `MeowChan.Plugin.FourChan` |
| Official | `MeowChan.Plugin.EightKun` |
| Official | `MeowChan.Plugin.Danbooru` |
| Official | `MeowChan.Plugin.E621` |
| Official | `MeowChan.Plugin.Gelbooru02` |
| Official | `MeowChan.Plugin.Moebooru` |
| Official | `MeowChan.Plugin.Philomena` |
| Examples / filters | `MeowChan.Plugin.VichanFamily` |
| Examples / filters | `MeowChan.Plugin.Kohlchan` |
| Examples / filters | `MeowChan.ImageDimensionsFilter` |
| Examples / filters | `MeowChan.Plugin.Endchan` |
| Examples / filters | `MeowChan.FileRulesFilter` |
| Examples / filters | `MeowChan.HashBlocklistFilter` |
| Examples / filters | `MeowChan.AnimationFormatFilter` |
| Examples / filters | `MeowChan.PngMetadataFilter` |
| Examples / filters | `MeowChan.Plugin.Dvach` |
| Examples / filters | `MeowChan.Plugin.JschanFamily` |
| Examples / filters | `MeowChan.Plugin.SevenChan` |
| Examples / filters | `MeowChan.Plugin.BbwChan` |
| Examples / filters | `MeowChan.Plugin.CapybaraChan` |
| Examples / filters | `MeowChan.Plugin.EightchanMoe` |
| Examples / filters | `MeowChan.Plugin.Fchan` |

For each bundle, the verifier requires the manifest schema, assembly path,
assembly SHA-256, SDK/compiler fingerprints and empty resource list to match.
It also requires the exact assembly filename and rejects missing, extra,
symlinked, special or build-output files.

## Editable source files

These files are copied to `plugins/sources/` for the delivered compiler:

`VichanFamily.cs`, `Kohlchan.cs`, `ImageDimensionsFilter.cs`, `Endchan.cs`,
`FileRulesFilter.cs`, `HashBlocklistFilter.cs`, `AnimationFormatFilter.cs`,
`PngMetadataFilter.cs`, `Dvach.cs`, `JschanFamily.cs`, `SevenChan.cs`,
`BbwChan.cs`, `CapybaraChan.cs`, `EightchanMoe.cs`,
`Fchan.cs` and `Szurubooru.cs`.

The vichan family bundle replaces the single-site bundles of Lainchan, Leftypol,
SushiChan, Uboachan and Wizchan, and the jschan family bundle the ZZZchan bundle
(1.0.x); each site keeps its source ID.

Install an edited copy of the [Szurubooru instance template](../../plugins/Official/Szurubooru/README.md)
through the active profile's plugin workflow. Without an instance the template
declares zero sources. The other official implementations are delivered as
prebuilt bundles.

## Enforcement and final gates

`packaging/PluginDelivery.targets` contains the explicit project/source
allowlist and fails closed if build outputs do not have the expected identities
or if helper output contains links. `scripts/package-plugins.py --verify`
checks the exact inventory, manifest/checksum/fingerprint bindings, helper
runtime layout and compiler toolchain. `scripts/check-desktop-package.py`
rejects repository, build and profile artifacts in the desktop payload while
preserving the legal macOS alias view.

This change has synthetic offline inventory and mutation coverage only. A final
release still needs the normal per-RID locked restore, self-contained publish,
package verifier, desktop-package verifier, and platform/native acceptance
gates. This document does not grant overall release approval.
