# Opening MeowChan links and forwarding URLs

MeowChan selects the profile using its usual default, environment variables, or
`--profile <directory>`. Each open profile has its own local activation channel.

## Short links

Replace `https://` in a board or thread address with `meow-open://` to open it
or `meow-add://` to add it. Each short link carries one target.

```sh
MeowChan 'meow-open://boards.4chan.org/g/thread/123/title?view=full#p456'
MeowChan 'meow-add://boards.4chan.org/g/thread/123/title'
MeowChan 'meow-open://boards.4chan.org/g/'
MeowChan 'meowchan://boards.4chan.org/g/thread/123/title'
```

With a dotted host, `meowchan://` also opens the address. The action names
`open` and `add` remain reserved in this scheme.

Bookmarklets can prepend `meow-add:` or `meow-open:` directly to a full HTTP
or HTTPS address. For example, `meow-add:https://example.org/b/` and
`meow-add://https://example.org/b/` both add `https://example.org/b/`.
An explicit `http://` stays HTTP. Keep the target's existing percent escapes.
Unicode, plus signs, query parameters (even `&url=`) and fragments pass
through as part of the target. Quote links in the shell.

## Encoded links and CLI commands

```sh
MeowChan --profile /path/to/profile 'meowchan://add?url=https%3A%2F%2Fboards.4chan.org%2Fg%2Fthread%2F123'
MeowChan 'meowchan://open?url=https%3A%2F%2Fexample.org%2F'
MeowChan --profile /path/to/profile add --json 'https://boards.4chan.org/g/thread/123'
MeowChan open 'https://example.org/'
MeowChan --profile /path/to/profile status --json
```

An encoded `meowchan://` link has exactly one action (`add` or `open`) and one or more
`url` parameters. Percent-encode each target as a single UTF-8 query value.
Repeat `&url=…` for more targets. A literal plus remains a plus. Unknown
parameters, malformed escapes and outer fragments invalidate the link.

All forms require an HTTP or HTTPS target with a host. Credentials, control
characters (including escaped controls), raw whitespace and backslashes are
rejected. CLI `add` takes one or more addresses as separate arguments.
CLI `open` takes one.

`add` uses the Downloads admission flow and its per-address feedback. With
the board wizard enabled, adding a new board still requires approval in the
window. A source that needs to be enabled or granted permission must be
reviewed in Downloads. External requests carry no settings or file paths.
Once an address is admitted, the profile’s normal download rules and destination
apply. Command-line URL launches use console diagnostics and skip the
recent-profile list.

`open` opens a captured thread from the Downloads list in the reader or an
editable lookup or search in an enabled Booru workbench with a content choice. For other
addresses, a selectable URL preview is shown. Opening does not submit a search
or add a watch or download.

When a profile is already open, its window comes forward and handles the
request. The launcher waits for the reply. A cold launch keeps its request
in memory while the session and any initial setup load. It submits after
setup completes. Deferring setup reports `setupRequired` and asks the user
to reopen the link after completing setup. A running instance can also report
`starting`, `setupRequired`, or `busy` while it cannot handle a request.
`status --json` queries an existing instance. It does not open a window or
start a profile.

## Browser links

Open **Settings → Session and window → Links from the browser**. Each profile
accepts browser links by default. The three standard switches start on.
Disabling `meowchan` also disables its encoded `open` and `add` forms.
Disabling `meow-add` disables that scheme alone. The switches control schemes,
not the underlying actions. **Accept links from the browser** gates all schemes
together. The explicit CLI commands `add`, `open` and `status` remain available.

On Linux and Windows, choose **Add scheme**, enter a name such as `chan` and
select **Open** or **Add**. Each custom link carries one target and follows
the same rules as `meow-open` and `meow-add`. These examples all target the same URL.

```sh
MeowChan 'chan://example.org/b/'
MeowChan 'chan:https://example.org/b/'
MeowChan 'chan://https://example.org/b/'
```

Names are case insensitive. Start with an ASCII letter, then use ASCII letters,
digits, plus, hyphen or dot. Use at least two characters to avoid drive letters.
Use `c4` instead of `4c`. Standard names, duplicates, known system, browser and
application schemes and the prefixes `ms-`, `x-`, `chrome-` and `edge-` are reserved.
Choose an unused name. The blocklist cannot cover every installed application.

**Save** stores the switches, limits and list in this profile. Settings export
and import include them. The profile owner chooses the action, even when the
launcher has an older copy of the settings. An unknown or disabled scheme
that reaches the owner produces a warning and `browserLinksDisabled`.

**Register** applies the saved active set to the current **OS account**.
Registering from a different profile replaces this shared set. An OS link
uses the usual startup profile selection. Registration does not pin a profile.
**Registered** requires all active schemes to point to this installation with
no obsolete managed entries. Existing three-scheme registrations still qualify.
Click **Register** once to upgrade a single-scheme registration, apply changes
or update a moved executable. With no active schemes, use **Remove**.

Linux writes `org.meowchan.desktop.url-handler.desktop` in
`$XDG_DATA_HOME/applications` (normally `~/.local/share/applications`), selects
each scheme with `xdg-mime` and verifies the defaults. AppImages use the outer
file path. Windows uses a marked key per scheme under `HKCU\Software\Classes`.
An existing unmarked key there blocks registration. **Remove** also clears
obsolete managed entries for deleted and disabled names. Other handlers
may still be available, including those declared by an installed package.

On macOS Launch Services registers the three schemes declared in the app bundle.
The profile switches control admission and Settings checks the active standard
handlers. Custom schemes are unavailable. Imported custom entries are preserved
for export. Apple documents that [handler capability depends on CFBundleURLTypes](https://developer.apple.com/documentation/coreservices/1447760-lssetdefaulthandlerforurlscheme).
MeowChan leaves the signed bundle and Launch Services preferences unchanged.

### 1.2.1 browser link checklist

- [ ] Check the untouched three-scheme registration. Upgrade a single-scheme installation in one click.
- [ ] Disable each standard individually. Save, register and check that only the disabled name is refused. Also check encoded links.
- [ ] Add `chan` for opening and `arch` for adding. Check all three short forms with the profile closed and running. Check the reported action with `--json`.
- [ ] Try `4c`, `HTTP`, a duplicate with different case and an overlong name. Check inline errors and keyboard focus. Set the count to zero with an empty list.
- [ ] Export and import the saved list. Delete one entry and disable a standard. Verify the stale status, then register again. Repeat with **Remove** and check for leftover associations.
- [ ] On Windows check the marked HKCU keys and preservation of foreign keys. On macOS check the unavailable message and each standard via Launch Services.

### Linux registration check

1. Register the copy you intend to use. Check that the three queries below
   return `org.meowchan.desktop.url-handler.desktop`.
2. Run the open command and check the reader or preview. To test adding,
   replace the example with a thread you want to monitor. Check Downloads
   for the new entry or the feedback that the thread is already present.
3. Save with browser links disabled and repeat. The receiving profile should
   decline both links. Re-enable the switch to resume accepting links.
4. To check **Remove**, repeat the queries after removal. None should name
   the managed desktop entry. Other handlers may still be available.

```sh
for scheme in meowchan meow-open meow-add; do
    xdg-mime query default "x-scheme-handler/$scheme"
done
xdg-open 'meow-open://boards.4chan.org/g/thread/123'
xdg-open 'meow-add://boards.4chan.org/g/thread/123'
```

## JSON output, schema version 1

With `--json`, standard output contains a single JSON object followed by a
newline. Cold launches emit the object when the work completes or is rejected.
The cold launcher is the desktop process and exits when the desktop closes.
On Windows, start the GUI executable with redirected streams and wait for the
process when reading its exit code from a script.

```json
{
  "schemaVersion": 1,
  "results": [
    { "index": 1, "action": "add", "accepted": true, "code": "added" },
    { "index": 2, "action": "add", "accepted": false, "code": "unsupported" }
  ],
  "error": null
}
```

- `index` is the one-based input position. Duplicate addresses retain separate
  positions, and input addresses are omitted from output.
- `action` is `add` or `open`. `accepted` is true for `added`,
  `alreadyPresent`, `opened` and `preview`.
- Rejection codes are `invalidUrl`, `urlTooLong`, `tooManyUrls`,
  `unsupported`, `confirmationRequired`, `archiveOncePending`,
  `superseded`, `canceled`, `failed`, `busy`, `starting`,
  `setupRequired`, `startupFailed`, `unavailable`, `outcomeUnknown` and
  `browserLinksDisabled`.
  `superseded` means a later Booru search from the same batch took precedence.
  `outcomeUnknown` means the request may have reached admission before the
  connection ended. The launcher never resends it automatically.
- If the command or link envelope cannot be parsed, `results` is empty and
  `error` is a string such as `usage`, `invalidLink`, `tooManyUrls`, or
  `urlTooLong`. Otherwise `error` is null.
- Without `--json`, each line has the index, action and code, separated by
  tabs. Command or link envelope errors go to standard error.

```json
{ "schemaVersion": 1, "status": "ready", "error": null }
```

For `status --json`, `status` is `ready`, `starting`, `setupRequired`,
`busy`, `canceled`, `startupFailed`, `notRunning`, or `unavailable`.
An invalid invocation uses `error: "usage"`.

Exit codes for URL requests are 0 when all entries were accepted, 1 for one
or more rejections, 2 for an invalid invocation, and 3 when startup or
communication fails or the outcome is unknown. A successful status query
returns 0. No instance or an unreachable instance returns 3.

## Profile configuration and local transport

These values are integers in the active profile’s `settings.json`.

| Key | Unit | Default | Minimum | Maximum |
| --- | --- | ---: | ---: | ---: |
| `CustomSchemeCount` | maximum custom schemes | 8 | 0 | 32 |
| `CustomSchemeLength` | maximum ASCII characters per custom name | 32 | 2 | 64 |
| `ProfileUrlCount` | addresses per request | 32 | 1 | 64 |
| `ProfileUrlLengthKiB` | KiB of UTF-8 per target after scheme decoding | 4 | 1 | 16 |
| `ProfileUrlTimeoutMilliseconds` | milliseconds for URL and status exchanges | 15000 | 500 | 60000 |

`EnableMeowChan`, `EnableMeowOpen`, `EnableMeowAdd` and `AcceptBrowserLinks`
are booleans. A custom list looks like
`"CustomBrowserSchemes": [{"Name":"chan","Action":"open"},{"Name":"arch","Action":"add"}]`.

The launcher reads the profile limits without opening the profile for writes.
The owner checks its own limits again. The IPC timeout bounds the response
wait and stops submission of remaining entries. Admission work already started
can finish. The cold-launch request can wait for initial setup to finish.

The existing same-user endpoint uses a Windows named pipe or a Unix domain
socket with mode `0600`. It is associated with the physical working profile,
including a published profile upgrade. The old activation exchange still uses
request byte 1 and acknowledgement byte 2. In the new exchange the client
sends byte 3 for CLI commands or byte 7 for named browser links. It waits for
byte 4 before sending a version-1 frame. For byte 7 only, an ASCII scheme
prefixed with its one-byte length precedes the request frame. The chosen
action byte precedes the reply frame. Old byte-6 senders omit the scheme
and are accepted only when all standard schemes are enabled. The request
contains a version and an entry count (one byte each), then an action byte
(1 for add, 2 for open), a two-byte little-endian UTF-8 length, and the URL bytes
per entry. A zero count queries status. The reply starts with byte 5, followed
by version, count and a result byte per entry (one result for status). The JSON
interface is the interface for scripts and external launchers.
