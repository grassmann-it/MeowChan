# Source capability matrix

This matrix includes the Magrathea source added in MeowChan 1.2.0; older
observations retain their original dates. This page is the **required template
for every new source**: before a source is announced, add one row and fill each
column with *yes*, *no* or *not verified* plus the date and the evidence. A blank
cell means "not checked", never "yes".

For observations on selected threads, see the [live results from 2026-10-24](live-sources-2026-10-24.md).

## Columns

- **Search by tags**: MeowChan can send a tag search to the source.
- **Link import**: a pasted post, thread or board address is recognised and routed to the source.
- **Profile import**: an account or profile page of the source can be imported as a whole.
- **Originals**: original media can be saved through the normal download queue.
- **Login**: MeowChan can sign in to the source.
- **Direction**: read-only means MeowChan never posts, edits or votes at the source.

## Matrix

| Source | Search by tags | Link import | Profile import | Originals | Login | Direction | Evidence |
| --- | --- | --- | --- | --- | --- | --- | --- |
| Danbooru (official plugin) | Yes: at most two tags plus one optional `rating:` term; 20 results per page, at most 5 pages | Yes: post links and post IDs; no board or thread routes | No | Yes, on request ("Download original"); nothing is loaded on selecting a result | No (public requests only) | Read-only | [Danbooru guide](../user-guide/danbooru.md), [official plugins](../../plugins/Official/README.md); `libmeowchan/Booru/DanbooruTagQuery.cs` |
| 4chan (official plugin) | No (board and thread watching, no tag search) | Yes: board and thread links | No | Yes, through the download queue | No | Read-only | [official plugins](../../plugins/Official/README.md); live result PASS 2026-10-24 for one selected thread |
| 8kun (official plugin) | No | Yes: board and thread links | No | Yes, through the download queue | No | Read-only | [official plugins](../../plugins/Official/README.md); live result PASS 2026-10-24 for one selected thread |
| Vichan family (Lainchan, Leftypol, SushiChan, Uboachan, Wizchan, Dobrochan Refuge) | No | Yes, for board and thread links of the listed sites | No | Yes, through the download queue. Wizchan had an original size mismatch in the 2026-10-24 live check. | No | Read-only | [packaged inventory](README.md#packaged-inventory), [live results](live-sources-2026-10-24.md), [Dobrochan evidence](../../plugins/Examples/VichanFamily/Sites/Dobrochan/README.md) |
| Kissu Legacy | No | Yes, board and thread links on `original.kissu.moe` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| TVchan | No | Yes, board and thread links on `tvch.moe` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| 4chon.me | No | Yes, board and thread links on `4chon.me` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Cuatrochan | No | Yes, board and thread links on `cuatrochan.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Wired-7 | No | Yes, board and thread links on `wired-7.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Nichan | No | Yes, board and thread links on `nichan.net` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Diochan | No | Yes, board and thread links on `www.diochan.com` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Netherchan | No | Yes, board and thread links on `www.netherchan.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Rainchan | No | Yes, board and thread links on `rain.meth.cat` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| GNFOS | No | Yes, board and thread links on `gnfos.vip` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Ponyville | No | Yes, board and thread links on `ponyville.us` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| The Squarty | No | Yes, board and thread links on `thatsnuts.online` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Arisuchan | No | Yes, board and thread links on `arisuchan.xyz` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Qa2triots | No | Yes, board and thread links on `qa2triots.win` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| AlogsSpace | No | Yes, board and thread links on `alogs.space` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Bandada | No | Yes, board and thread links on `bandada.club` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Induschan | No | Yes, board and thread links on `induschan.site` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Junkuchan | No | Yes, board and thread links on `junkuchan.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Marzichan | No | Yes, board and thread links on `marzichan.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Smuglo | No | Yes, board and thread links on `smuglo.li` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Ziemniachan | No | Yes, board and thread links on `ziemniachan.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Sportschan | No | Yes, board and thread links on `sportschan.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| OurChan | No | Yes, board and thread links on `ourchan.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Erischan | No | Yes, board and thread links on `erischan.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Anthro.boo | No | Yes, board and thread links on `anthro.boo` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Heolkek | No | Yes, board and thread links on `heolkek.cafe` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Averi.foo | No | Yes, board and thread links on `averi.foo` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Mint Board | No | Yes, board and thread links on `mintboard.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| 39chan | No | Yes, board and thread links on `39chan.moe` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Wapchan | No | Yes, board and thread links on `wapchan.org` | No | Not verified live, original links supported | No | Read-only | [2026-12-31 metadata checks](../../plugins/Examples/ExperimentalImageboards/README.md#checks) |
| Jschan family (ZZZchan) | No | Yes: board and thread links | No | Yes, through the download queue | No | Read-only | [packaged inventory](README.md#packaged-inventory) |
| Other board example sources (Kohlchan, Endchan, 2ch, 7chan, BBW-Chan, CapybaraChan, 8chan.moe, Fchan) | No | Yes: board and thread links | No | Yes, through the download queue; Kohlchan and Endchan: original size mismatch in the 2026-10-24 live check | No | Read-only | [packaged inventory](README.md#packaged-inventory), [live results](live-sources-2026-10-24.md) |
| Magrathea (magrathea.endchan.net, served by the Endchan plugin) | No | Yes: board, catalog and thread links of `magrathea.endchan.net`, kept apart from `endchan.net` | No | Yes, through the download queue; live `GET` with verified original bytes not documented | No | Read-only | [Endchan and Magrathea notes](../../plugins/Examples/Endchan/README.md#magratheaendchannet): fixtures based on public metadata observed on 2026-12-04; original URL checked with `HEAD` |
| Local media folders | No (use the own-tag filter of the Media page) | No (added with **Add folder…**, not by link) | No | Not applicable: files are read in place and never copied, written or moved | Not applicable | Read-only | [Read-only media folders](../Help.md#read-only-media-folders) |

## How to read a row

- *Read-only* is a property of MeowChan's access, not a statement about the provider.
- A *yes* for Originals means the original goes through the normal download queue
  with its size and hash guards; it does not mean every post offers an original.
- Rows for sources of the same engine family share a row only while their
  capabilities and live evidence are identical; split the row as soon as they differ.
- Do not copy a capability from another source or from the engine family without
  checking it for the new source.

## Adding a source

Copy a row, set every column and put the date and evidence into the last column.
A column that cannot be answered yet is written as *not verified (date)*.
A booru post-search source also declares its endpoints, tag syntax, paging limits,
access mode and request spacing in its source profile; see the
[booru source contract](booru-source-contract.md).
