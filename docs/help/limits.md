# Limits: what MeowChan does not do

MeowChan 1.2.1.

## Search and sources

- **Tag searches.** A search with two tags returns posts that carry both.
- **Danbooru.** At most two tags plus one optional `rating:` term,
  with a default budget of 5 pages and 20 results per page. Settings allows up to 1000 numbered pages. MeowChan sends the terms exactly as typed
  and adds no rating filter and no extra search terms.
- **Page limits.** If the results stop at an empty page or the page limit,
  narrow the tags, or choose **Watch** if the source supports watchers.
- **Sources are read-only.** MeowChan does not post, edit or vote at the provider.
  Gelbooru.com requires an API key, numeric user ID and permission for searches
  and single posts; Gelbooru.com watchers are withheld in 1.2.1 and account
  approval does not unlock them. Some sources, including Danbooru, AIBooru and
  Derpibooru, accept an optional account. [Booru accounts](../Help.md#booru-accounts)
- **Szurubooru** supports anonymous tag search, post lookup and available originals
  on the HTTPS site configured in the [instance template](../../plugins/Official/Szurubooru/README.md).
  It has no accounts or watchers.

## Files and duplicates

- **Duplicates.** Imports compare file contents by SHA-256.
  The optional local photo similarity search (**Find similar…**, off by default)
  compares static local original photos visually by 64-bit perceptual hash and is
  separate from exact SHA-256 deduplication; it never modifies files and respects
  all Booru content rules. [Find similar photos](../Help.md#find-similar-photos)
- **Import is not sync.** Importing copies (or links) files once. Later changes to the
  originals are not followed, and your originals are never moved or changed.
- **Read-only media folders.** Tags, favorites and ratings live in
  your profile, not in the files of the folder.

## Offline

- You can read, filter and tag saved content offline. Anything that needs the source (searching, loading
  originals, checking a watcher) waits until you are connected.

## Where each limit is set

Size and count limits are settings under **Settings > Storage and limits**, with a
default, a minimum and a maximum. Fixed ceilings of a source (such as the Danbooru page
limits above) are not settings. See the
[source capability matrix](../plugins/source-capabilities.md) for what each source
supports.
