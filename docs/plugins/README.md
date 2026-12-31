# Plugin guide

MeowChan's 1.2 source tree supports C# source plugins and image filters in separate
processes. This guide describes that implementation; it does not announce a
published package or certify a desktop release. See [validation and current
limits](validation.md) for what each check establishes.

For a first try, open **Plugins** in the app menu or footer (under **Tools** in compact views) and follow the
[first-session recipe](using-plugins.md#first-session). The supplied prebuilt
plugins are already listed. Testing editable source uses a separate single-file
candidate and the delivered compiler, with no developer SDK required.

- [Install, edit, test and activate a plugin](using-plugins.md)
- [Write an SDK-only source](source-plugins.md)
- [Settings, image filters and scoped data access](filters-and-settings.md)
- [Additional local media filters](local-media-filters.md) — four local media filters bundled alongside the dimensions example
- [Optional hosting, prebuilt bundles and resources](hosting-and-resources.md)
- [Validate a plugin and interpret failures](validation.md)
- [Source capability matrix](source-capabilities.md) — what each source supports; required template for new sources
- [Limits](../help/limits.md) — what MeowChan does not do (search, duplicates, import, offline)
- [Six-source live results, 2026-10-24](live-sources-2026-10-24.md) — three full acquisition/offline passes; three original-size mismatches

The SDK targets **.NET 10**. [SdkContract](../../MeowChan.PluginSdk/SdkContract.cs)
defines the current version and supported earlier versions. `libmeowchan`,
`MeowChan.PluginSdk` and the optional host APIs are **not stable in 1.x**; minor
releases may change public APIs. A plugin must declare an SDK version
supported by its host. See [SDK contracts](../../MeowChan.PluginSdk/README.md)
and release notes under **Breaking (Library/SDK)** when upgrading.

## Start from maintained code

Use the linked source files directly. Each plugin entry below is a complete,
editable `.cs` file; there is no separate documentation copy to keep in sync.

| Plugin or sample | What it demonstrates | Scope |
| --- | --- | --- |
| [VichanFamily.cs](../../plugins/Examples/VichanFamily/VichanFamily.cs) · [sites, notes and evidence](../../plugins/Examples/VichanFamily/README.md) | One engine-family plugin for several sites: a site table with per-site hosts, routes and evidence-backed quirks; thread/catalog parsing, field presence, ordered primary/additional files, validators | Lainchan, Leftypol, SushiChan, Uboachan, Wizchan and Dobrochan Refuge. See the site notes for evidence and limits. |
| [Kohlchan.cs](../../plugins/Examples/Kohlchan/Kohlchan.cs) · [notes and evidence](../../plugins/Examples/Kohlchan/README.md) | LynxChan OP/reply shape, multiple files, original paths, final archived snapshot | Source plugin; catalog coverage remains limited; see provider notes for evidence and limits |
| [ExperimentalImageboards.cs](../../plugins/Examples/ExperimentalImageboards/ExperimentalImageboards.cs) · [evidence and limits](../../plugins/Examples/ExperimentalImageboards/README.md) | Board and thread JSON from 30 sites, explicit origin and attachment checks | Experimental and read-only |
| [JschanFamily.cs](../../plugins/Examples/JschanFamily/JschanFamily.cs) · [sites, notes and evidence](../../plugins/Examples/JschanFamily/README.md) | Engine family for jschan sites: JSON root opener and replies, provider SHA-256 and size | Source plugin for ZZZchan; see the site notes for evidence and limits |
| [Endchan.cs](../../plugins/Examples/Endchan/Endchan.cs) · [notes and evidence](../../plugins/Examples/Endchan/README.md) | SDK-only plugin with separate sources and JSON parsers: LynxChan OP/replies for `endchan.net`, lynxphp catalog/thread JSON for `magrathea.endchan.net`; both map original-media metadata | Source plugin; see provider notes for evidence and limits |
| [ImageDimensionsFilter.cs](../../plugins/Examples/ImageDimensionsFilter/ImageDimensionsFilter.cs) | Scoped rule schema, domain validation, token-based original-byte reads | Static JPEG/PNG dimensions and aspect ratio; no OCR or general image decoding |
| [SyntheticPlugin.cs](../../samples/MeowChan.PluginSdk.Consumer/SyntheticPlugin.cs) · [consumer](../../samples/MeowChan.PluginSdk.Consumer/Program.cs) | Small independent SDK consumer, settings and passive information | Synthetic data only; references the SDK package |
| [Official source plugins](../../plugins/Official/README.md) | 4chan and 8kun board sources and Danbooru, AIBooru, e621, e926, Safebooru.org, Gelbooru.com, Konachan, yande.re and Derpibooru post search | Bundled official source implementations |
| [Szurubooru](../../plugins/Official/Szurubooru/README.md) | Booru post search, lookup and originals on a user-selected instance | Editable instance template |

## Packaged inventory

The package contains **23 plugins**, including **18 source-plugin entries** and
**5 image filters**, with **16 editable example/filter source files** and one editable instance template.

| Delivery group | Plugin bundles | Source-plugin entries | Image filters | Editable `.cs` files |
| --- | --- | --- | --- | --- |
| Official | 7 | 7 | 0 | 0 |
| Examples / filters | 16 | 11 | 5 | 16 |
| Instance templates | 0 | 0 | 0 | 1 |
| **Total** | **23** | **18** | **5** | **17** |

Each bundle has one `.plugin.json` manifest under `plugins/` and one assembly
under `plugins/assemblies/`. The `plugins/sources/` directory holds the editable examples and filters
alongside the [Szurubooru instance template](../../plugins/Official/Szurubooru/README.md).
The prebuilt official implementations are available in the repository for
[authoring and local builds](../../plugins/Official/README.md#authoring-and-local-builds).

The source-plugin count includes 13 board and thread entries and five Booru
entries for post search. The five Booru bundles serve nine sites: Danbooru and
AIBooru, e621 and e926, Safebooru.org and Gelbooru.com, Konachan and yande.re,
and Derpibooru. Three board plugins provide site switches. They are the vichan family (Lainchan, Leftypol,
SushiChan, Uboachan, Wizchan and Dobrochan Refuge), the jschan family (ZZZchan)
and Experimental imageboards (30 sites, including Kissu Legacy and TVchan). The other example
sources are Kohlchan, Endchan (with magrathea.endchan.net as a separate source of the same plugin), 2ch / Двач, 7chan, BBW-Chan, CapybaraChan,
8chan.moe and Fchan. Filters are Image dimensions,
File rules, Hash blocklist, Animation format and PNG metadata; see the
[local media filter guide](local-media-filters.md).

The inventory comes from
[`_ShippedPluginProject` and `_PluginExampleSource`](../../packaging/PluginDelivery.targets),
checked against [`PLUGINS` and `SOURCES`](../../scripts/package-plugins.py).
The [documentation contract test](../../tests/test_plugin_documentation.py)
checks the counts and delivery split against both allowlists. Registration,
fixture, live, restart and packaged checks remain separate gates; these counts
are not a published release or packaged/native-platform acceptance result.

A plugin references `MeowChan.PluginSdk` and the delivered framework libraries.
It does not reference `libmeowchan`, Avalonia, the desktop application or host
implementation classes. Applications that use the core library may explicitly add
`MeowChan.PluginHost`; the core library does not require the plugin host or compiler.

Local plugin code is trusted code with the user's permissions. A worker process
separates failures and can be stopped; it is **not an OS sandbox**. HTTP declarations
and image grants control the host's services, not arbitrary C# file/network calls.
No marketplace, automatic plugin updater or automatic grant expansion is implied.
