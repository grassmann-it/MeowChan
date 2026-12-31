# Experimental imageboards

The **Experimental imageboards** plugin reads public board catalogs and threads.
A new profile enables the 30 sources below. When you upgrade, existing source
choices stay in place. To enable a new site, open **Sources** and use its switch.
The plugin switch controls the whole group. Turning it on grants no exception
for mismatched sizes or checksums.

Use the HTTPS host and optional prefix shown below. Kissu links must use
the [legacy interface](https://kissu.moe/faq). Mint Board uses the `/vichan` prefix.

| API format | Board | Thread | Original file path |
| --- | --- | --- | --- |
| [Vichan](https://github.com/vichan-devel/vichan-API) | `/{board}/` | `/{board}/res/{id}.html` | `/{board}/src/{token}{extension}` |
| [jschan](https://gitgud.io/fatchan/jschan) | `/{board}/` | `/{board}/thread/{id}.html` | `/file/{filename}` |
| LynxChan | `/{board}/` | `/{board}/res/{id}.html` | `/.media/{filename}` |
| LynxChan with a nested opener | `/{board}/` | `/{board}/thread/{id}` | `/{board}/src/{filename}` |

Each source has its own ID and a single permitted host. The site table selects
the parser and routes. The host checks metadata through the SDK. It rejects
a response from another endpoint, mismatched thread identities and unsupported
file paths. Catalogs use `catalog.json` under the board. Thread metadata uses
`.json` in place of `.html` or appended to the thread ID. A missing thread
does not establish a permanent end to a watch.

## Checks

On 2026-12-31, the plugin worker parsed one public catalog and one thread per
site using real JSON held in memory. The table gives counts for the selected
catalog, the posts and live attachments in the selected thread, and the number
of those attachments with a provider checksum. These are point-in-time samples.
The other boards, actual original downloads, long-running watches and archive
retrieval were outside this check. Sites can change their routes or availability.

| Site | Source ID | HTTPS host and prefix | API format | Board | Catalog entries | Posts | Attachments | With checksum |
| --- | --- | --- | --- | --- | ---: | ---: | ---: | ---: |
| Kissu Legacy | `kissu` | `original.kissu.moe` | Vichan | `b` | 328 | 48 | 24 | 24 |
| TVchan | `tvchan` | `tvch.moe` | Vichan | `tv` | 149 | 11 | 7 | 7 |
| 4chon.me | `fourchonme` | `4chon.me` | Vichan | `lounge` | 599 | 2 | 1 | 1 |
| Cuatrochan | `cuatrochan` | `cuatrochan.org` | jschan | `b` | 81 | 442 | 407 | 407 |
| Wired-7 | `wired7` | `wired-7.org` | Vichan | `tech` | 87 | 70 | 22 | 22 |
| Nichan | `nichan` | `nichan.net` | Vichan | `int` | 100 | 177 | 85 | 85 |
| Diochan | `diochan` | `www.diochan.com` | Vichan | `hd` | 99 | 8 | 1 | 1 |
| Netherchan | `netherchan` | `www.netherchan.org` | Vichan | `linux` | 2 | 2 | 1 | 1 |
| Rainchan | `rainchan` | `rain.meth.cat` | Vichan | `tech` | 15 | 24 | 5 | 5 |
| GNFOS | `gnfos` | `gnfos.vip` | Vichan | `jp` | 749 | 10 | 4 | 4 |
| Ponyville | `ponyville` | `ponyville.us` | Vichan | `canterlot` | 74 | 7 | 5 | 5 |
| The Squarty | `thesquarty` | `thatsnuts.online` | jschan | `qa` | 87 | 13 | 7 | 7 |
| Arisuchan | `arisuchan` | `arisuchan.xyz` | Vichan | `q` | 13 | 20 | 4 | 4 |
| Qa2triots | `qa2triots` | `qa2triots.win` | Vichan | `q` | 20 | 6 | 6 | 6 |
| AlogsSpace | `alogs` | `alogs.space` | LynxChan | `robowaifu` | 234 | 32 | 11 | 0 |
| Bandada | `bandada` | `bandada.club` | LynxChan | `tech` | 250 | 14 | 2 | 0 |
| Induschan | `induschan` | `induschan.site` | jschan | `meta` | 40 | 8 | 1 | 1 |
| Junkuchan | `junkuchan` | `junkuchan.org` | jschan | `shelter` | 69 | 2 | 1 | 1 |
| Marzichan | `marzichan` | `marzichan.org` | jschan | `meta` | 41 | 58 | 14 | 14 |
| Smuglo | `smuglo` | `smuglo.li` | Vichan | `a` | 149 | 58 | 55 | 0 |
| Ziemniachan | `ziemniachan` | `ziemniachan.org` | Vichan | `b` | 200 | 250 | 141 | 141 |
| Sportschan | `sportschan` | `sportschan.org` | jschan | `sp` | 81 | 557 | 447 | 447 |
| OurChan | `ourchan` | `ourchan.org` | jschan | `meta` | 200 | 97 | 18 | 18 |
| Erischan | `erischan` | `erischan.org` | jschan | `cat` | 70 | 2 | 1 | 1 |
| Anthro.boo | `anthro` | `anthro.boo` | jschan | `anthro` | 499 | 322 | 167 | 167 |
| Heolkek | `heolkek` | `heolkek.cafe` | jschan | `site` | 6 | 16 | 3 | 3 |
| Averi.foo | `averi` | `averi.foo` | jschan | `q` | 102 | 235 | 33 | 33 |
| Mint Board | `mintboard` | `mintboard.org/vichan` | Vichan | `jp` | 193 | 389 | 388 | 388 |
| 39chan | `39chan` | `39chan.moe` | LynxChan with a nested opener | `mmd` | 58 | 10 | 3 | 3 |
| Wapchan | `wapchan` | `wapchan.org` | LynxChan with a nested opener | `cel` | 243 | 379 | 393 | 393 |

AlogsSpace, Bandada and Smuglo supplied no usable digest in the sampled
attachments. Kissu's [Vichan API](https://github.com/ECHibiki/Kissu-JSON-API-Docs/blob/main/README.md#vichan-ui--vichan-api-style)
uses a field named `md5` that also contained Base64-encoded hexadecimal text.
The adapter passes a 32-digit value as MD5. It requires a SHA-256 match for
a 64-digit value. The samples did not verify those values against original
files. For a provider mismatch, leave the original untrusted and inspect
the source data. The adapter does not accept a personal integrity waiver.

The [offline tests](../../../tests/MeowChan.ExamplePlugins.Tests/ExperimentalImageboardsTests.cs)
use synthetic data for identity, routes, attachments, error handling and size limits.
The original Vichan and jschan plugins keep their own declarations and permissions.
