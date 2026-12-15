# Szurubooru in MeowChan 1.2

1. Copy `plugins/sources/Szurubooru.cs` from the desktop package to an editable location.
2. Set `InstanceOrigin` to the HTTPS website origin of an instance you operate or have permission to use.
   The adapter supports an ASCII or Punycode DNS hostname with at least one dot, HTTPS on port 443, and an installation at
   the website root. Use the bare origin, for example `https://booru.example/`.
   The instance must allow anonymous post and media reads and serve its media on the same origin.
3. Use **Plugins → Add plugin…** to install the edited file in the active profile and restart.
   Enable **Szurubooru** in Plugins if needed. The unedited template exposes no source.
4. Open **Booru** and choose **Szurubooru (hostname)**. Search with space-separated tags or choose
   **Post link or ID**, enter the numeric ID or a post link such as `https://booru.example/post/123`,
   and choose **Look up post**. Results show the canonical post page and the provider's source claim
   as text. Choose **Download original** to queue an available original. Disable the plugin in
   Plugins to stop using this source.

The hostname is part of the stored source identity. Changing it in your local copy and activating that
revision creates a distinct source for saved posts and downloads.

Search sends `GET /api/posts/?query=…&offset=…&limit=…`. It accepts up to six literal tags, including
exclusions with `-`, and one optional `rating:safe`, `rating:sketchy` or `rating:unsafe` term. MeowChan
applies the profile's content ceiling and blacklist to results and media. The ratings map to General,
Questionable and Explicit. A single post uses `GET /api/post/<id>`.

The adapter exposes the provider's generated JPEG thumbnail and supported image or video originals when the original has
a positive file size and a valid `checksumMD5`. It accepts same-origin HTTPS media URLs and resolves relative
paths against the website origin. A source claim does not trigger a request. Tag aliases are included for
local filtering. Instance-defined categories are shown as Unknown. Search uses numbered pages, capped at
200 pages and 20 results per page. Accounts, watchers, and separate samples are outside this adapter's scope.

[Official API](https://github.com/rr-/szurubooru/blob/master/doc/API.md)
· [Deployment and API routing](https://github.com/rr-/szurubooru/wiki/Installation-without-Docker#wiring-szurubooru-to-the-web-server)
· [Server post serializer](https://github.com/rr-/szurubooru/blob/master/server/szurubooru/func/posts.py)
