# Limits: what MeowChan does not do

A short list of things that look similar but are not the same, so a result is not
read as more than it is. These notes apply to MeowChan 1.2.0.

## Search and sources

- **Several tags are one search, not several searches.** A search with two tags asks
  the source once for posts that carry both. It does not combine the results of two
  separate searches.
- **A Danbooru search is limited.** At most two tags plus one optional `rating:` term,
  with a default budget of 5 pages and 20 results per page. Settings allows up to 1000 numbered pages. MeowChan sends the terms exactly as typed
  and adds no rating filter and no extra search terms.
- **Loaded pages are not the whole source.** An empty page or the last allowed page
  only means that nothing more was loaded here. It does not say that the source has
  nothing else. Narrow the tags, or choose **Watch** if the source supports watchers.
- **Sources are read-only.** MeowChan does not post, edit or vote at the provider.
  Gelbooru.com requires an API key, numeric user ID and permission for searches
  and single posts; Gelbooru.com watchers are withheld in 1.2.0 and account
  approval does not unlock them. Some sources, including Danbooru, AIBooru and
  Derpibooru, accept an optional account. [Booru accounts](../Help.md#booru-accounts)
- **Szurubooru** supports anonymous tag search, post lookup and available originals
  on the HTTPS site configured in the [instance template](../../plugins/Official/Szurubooru/README.md).
  It has no accounts or watchers.

## Files and duplicates

- **A file name is not a content comparison.** Two files with the same name can differ,
  and different names can hide the same bytes. Imports compare exact content by SHA-256.
  The optional local photo similarity search (**Find similar…**, off by default)
  compares static local original photos visually by 64-bit perceptual hash and is
  separate from exact SHA-256 deduplication; it never modifies files and respects
  all Booru content rules. [Find similar photos](../Help.md#find-similar-photos)
- **Import is not sync.** Importing copies (or links) files once. Later changes to the
  originals are not followed, and your originals are never moved or changed.
- **A read-only media folder stays read-only.** Tags, favorites and ratings live in
  your profile, not in the files of the folder.

## Offline

- **Offline viewing is not offline editing.** What is saved locally can be read, filtered
  and tagged without a connection. Anything that needs the source (searching, loading
  originals, checking a watcher) waits until you are connected.

## Where each limit is set

Size and count limits are settings under **Settings > Storage and limits**, with a
default, a minimum and a maximum. Fixed ceilings of a source (such as the Danbooru page
limits above) are not settings. See the
[source capability matrix](../plugins/source-capabilities.md) for what each source
supports.
