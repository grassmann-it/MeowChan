# Source maturity and stability — Stable, Beta and Experimental

Reclassifying a bundled source requires documented evidence for that exact build
and a decision on how existing profiles retain their plugin selections, site
switches and permissions.

Scope: the 27 registerable sources across the 17 bundled source-plugin entries
(12 Chan adapters with 18 sources and 5 Booru adapters with 9 sources), plus the
separate Szurubooru instance template. **Stable** and **Beta** describe MeowChan's
verified adapter coverage for the shipped build; neither is website-operator
approval, a promise about provider availability, content or completeness, or a
grant of execution authority. Every source keeps running in the plugin worker;
nothing moves into the app process.

## 1. Maturity tiers and what the code switches control

### Display maturity tiers (1.2.0)

| Tier | Meaning for the user | Requirements and promotion / demotion boundary | 1.2.0 sources |
| --- | --- | --- | --- |
| **Stable** | Checked against the declared API and error contract for its offered scope. No Beta/Experimental warning badge. | **Boorus:** provider-specific fixtures plus verified worker, original-queue and restart paths with exact size and MD5 verification. **Chans:** existing unlabelled defaults (`4chan`, `8kun`, `Lainchan`) continue without a label; promoting any previously marked Chan requires the full S1–S6 packaged two-run protocol below. | **Boorus (4):** Danbooru, AIBooru, e621, e926. **Unlabelled Chans (3):** 4chan, 8kun, Lainchan. |
| **Beta** | Intermediate tier: structured API/JSON parsing works for documented parts of the workflow, with a concise localized hint naming the concrete limit. | Uses a structured protocol/API contract (not HTML-only scraping and not blocked by mandatory challenge/login gates), has **no** observed provider size/MD5 contradiction requiring an integrity exception, and displays a source-specific scope/limit hint in all twelve UI languages. Remains **Beta** while either functional/verification limits remain (missing DAPI original file size, SHA-512 instead of MD5, withheld watchers, reconstructed fixture media hosts) or the full S1–S6 packaged two-run / real-process-restart Chan series is still open. | **Boorus (5):** Konachan, yande.re, Safebooru.org, Gelbooru.com, Derpibooru. **Chans (6):** SushiChan, Uboachan, Dobrochan Refuge, ZZZchan, BBW-Chan, CapybaraChan. |
| **Experimental** | Not yet broadly verified, blocked by known integrity contradictions, fragile HTML scraping, active challenge gates, or user-configured external instances. | Kept for sources whose delivered originals contradict provider size/MD5 metadata (requiring an explicit personal exception), combined archive/transport gaps (`2ch`), young special backend paths (`Magrathea`), HTML-only parsers (`7chan`, `Fchan`), challenge-gated APIs (`8chan.moe`) or external self-hosted templates (`Szurubooru`). | **Chans (9):** 2ch / Двач, Kohlchan, Leftypol, Wizchan, Endchan, Magrathea, 7chan, 8chan.moe, Fchan. **Template (1):** Szurubooru. |

A separate non-source function recommendation applies to `yt-dlp` single-video
import (**Beta**: requires a separately installed `yt-dlp`, supported websites
depend on its version). Local file/folder imports, native transfers, sidecars
and the five bundled image filters carry no source maturity badge.

### Three independent switches in code

A reclassification must change presentation and policy intentionally and must
not loosen integrity checks or alter existing profiles by accident.

| Switch | Where | Effect today |
| --- | --- | --- |
| Declared maturity | `Maturity = SourceMaturity.Experimental` in `SourceDescription` (15 Chan IDs, 8 Booru IDs and the configured Szurubooru template; `4chan`, `8kun`, `Lainchan` and `Derpibooru` declare `Unspecified`) | Raw wire contract only knows `Unspecified = 0` and `Experimental = 1`; changing it changes the assembly and execution revision. For a display-only release, host-owned presentation evidence overrides the label for the exact delivered build without altering plugin bytes. |
| Host opt-in list | `Desktop/ExperimentalSourceActivationPolicy.cs` (Chan owner/source IDs including family tables, Magrathea under Endchan, and historical single-site IDs) | Controls default off-state on profiles without bundled defaults, the URL activation dialog flow, and the strict/mismatch split below. Kept unchanged for display-only promotions so saved user choices and defaults stay identical. |
| Integrity policy | Same file: `IsStrictExperimentalSource` (**2ch, Uboachan, ZZZchan, SushiChan, Dobrochan Refuge** — 5 strict sources) and `RequestsMismatchPermission` (the remaining listed Chans) | Strict: no size/MD5 exception can be granted, and any saved grant is ignored. Others: URL activation may ask for an explicit profile/source mismatch exception. |

Two consequences for promotions and future adapter releases:

- **Decouple display promotion from host opt-in and strict locks.** `IsStrictExperimentalSource`
  is only true for listed IDs; removing a source from `IsEligible` without a
  separate strict-source guard would drop its size/MD5 lock and change old-profile
  missing-key defaults. Display-only Stable/Beta promotions therefore keep the
  existing `IsEligible` and strict-lock lists untouched, perform **no profile
  write**, preserve every saved user switch, and keep all size/MD5 checks strict.
- **Exact-build host evidence only.** Presentation maturity (`Stable`, `Beta`,
  `Experimental`) and localized replacement texts for outdated raw declarations
  bind to the exact bundled plugin ID, source ID, execution revision and complete
  description SHA-256. Modified, local, stale or ambiguous candidates fail closed
  to their own raw declaration, and every overridden raw description or
  information entry stays inspectable verbatim under **Developer details →
  Original declaration**.

## 2. Criteria for promoting a Chan to Stable (S1–S6)

All six criteria must hold for the exact build that is to ship. One failure
keeps the source in **Beta** or **Experimental** (or demotes a promoted source
back to **Experimental**). A source may enter **Beta** earlier once it satisfies
the Beta boundaries in Section 1; SushiChan, Uboachan and ZZZchan are the first
Chan candidates for completing S1–S6.

**S1 · Live path.** Catalog → thread → original → archive → reader/gallery → offline,
on **three different boards**, in **two runs at least seven days apart**. Both runs use
the same parser code; the second run uses the exact assembly SHA-256 that ships.

**S2 · Integrity without exception.** Every downloaded original matches the declared
size byte for byte and every hash the provider supplies. No integrity exception
granted or needed during the run. A source that needs one (today Kohlchan, Wizchan,
Endchan, Leftypol) cannot become stable.

A source that provides **neither a hash nor an exact size** for a file (7chan shows only a
rounded size; 2ch reports an md5 and a size that, per three live runs on 11.11.2026, describe a different
file than the bytes it serves, so its plugin passes neither) can still count; the evidence then keeps `integrityBasis: "none"` and a note
(`original.integrityNote`). This applies only when the source provides nothing for that
file: a provided size or hash that mismatches stays a failure. In that case the run must
show: the HTTP `Content-Length` of the original, if present, equals the received bytes
(`contentLength`, `contentLengthMatched`; a response without Content-Length is recorded
as such, a differing one fails); the saved file decodes through the gallery's image codec
(`decoded`); and the thread and file reopen offline after the process restart.

**S3 · Real delivery.** The run uses the bundle from the built package
(`scripts/package-plugins.py`), not a source build. Offline is checked after a **real
OS process restart** with network blocked, not with a fresh host in the same process
(the 24.10. runs only did the latter).

**S4 · No gate in the way.** Public read access without login, members-only page,
challenge or age-gate bypass. The plugin never solves challenges or takes over cookies.
8chan.moe (POWBlock) and Anon Imageboards (members-only) fail here.

**S5 · Known failures are named.** For rate limit (429/503), challenge page and domain
move/redirect: what the user sees, which state the thread keeps, and a fixture test
for each. Observed real failures go into the evidence file.

**S6 · Demotion without data loss.** A test moves the source from Stable or Beta
back to Experimental: archived threads, media, tags, favorites and ratings stay
readable, no saved state is deleted, and saved enablement choices and strict
integrity locks remain intact.

## 3. Live run protocol

Each run needs the user's approval in chat for that chan and date before the first request.

- Harness as on 24.10. ([live-sources-2026-10-24](live-sources-2026-10-24.md)):
  `DesktopSessionHost` with `providers: null`, real HostHttp, exact-URL audit gate,
  isolated throwaway profile, never a personal profile.
- Budget per board: one catalog GET, one thread GET (≤ 8 MiB each), one original
  (≤ 2 MiB). No retries, no HEAD/Range probes, no unplanned redirects. Three boards ×
  two runs = 18 GETs per chan. A planned redirect (for example 2ch `.hk` → `.su`) is
  listed in the run plan before the run.
- Pick a thread with at least one image attachment; prefer the board's first catalog
  entry that has one and that the source does not mark pinned/sticky, so the choice is
  not cherry-picked. A pinned thread is skipped because it is often an endless
  megathread, not a representative or small thread (a 2ch pinned thread was 637 KB).
  The skip applies only where the catalog delivers the flag (JSON catalogs); where it is
  unknown (an HTML catalog) the first entry with an image is taken. If every candidate is
  pinned, the first one is used. The run records the skipped pinned threads
  (`details.selection`, `details.pinnedThreadsSkipped`).
- The original is the first image attachment within the 2 MiB cap. Where the source shows
  only a rounded size (7chan: "355.92KB"), an attachment whose displayed size plus 1 % for
  rounding already exceeds the cap is passed over before any request; the run records
  how many (`details.selection`, `details.originalsSkippedByDisplayedSize`). A real body
  that still exceeds the cap stops the chan as before.
- Stop at the first unexpected response (challenge, login, 4xx/5xx). Record it; do not
  retry in the same run.
- After download: archive check, reader/gallery opens the file, process exits; new
  process with rejecting transport opens thread and media offline.

## 4. Evidence format

One file per run: `plugins/Examples/<Plugin>/Evidence/stability-<YYYYMMDD>.json`, next
to the existing integrity research files. Raw receipts can stay outside Git; the file
names them with hashes.

```json
{
  "kind": "source-stability-run",
  "contract": "docs/plugins/source-stability.md@<commit>",
  "pluginId": "meowchan.source.sushichan",
  "sourceId": "sushichan",
  "executionRevision": "<from the package manifest>",
  "assemblySha256": "<bundle assembly>",
  "descriptionSha256": "<SourceWording.DescriptionFingerprint>",
  "package": "<package file name and SHA-256>",
  "approvedByUser": "2026-11-12, chat",
  "windowUtc": ["2026-11-12T10:00:00Z", "2026-11-12T10:03:00Z"],
  "boards": [
    {
      "board": "lounge",
      "thread": "12345",
      "requests": [{"url": "...", "status": 200, "bytes": 51234}],
      "original": {"expectedBytes": 98765, "receivedBytes": 98765, "providerHash": "md5:...", "hashMatched": true, "receivedMd5": "...", "sha256": "..."},
      "archive": "pass", "reader": "pass", "offlineAfterRestart": "pass"
    }
  ],
  "integrityExceptionUsed": false,
  "failuresObserved": [],
  "receipts": [{"path": "...", "sha256": "..."}],
  "outcome": "pass"
}
```

Promotion to **Stable** cites the two run files. A later release check that fails
S1, S2 or S4 demotes the source back to **Experimental** in the next release (or
immediately via host presentation evidence); the failing run file stays as evidence.
