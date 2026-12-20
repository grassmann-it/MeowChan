# Passive diagnostics

**Status:** MeowChan 1.2.0.

## Understanding an entry

Open **Status → Diagnostics** and select an entry under **Current
requests and problems**. This is a snapshot of the current state, not a complete
request history. In the overview, MeowChan groups entries of the same kind —
including known classified failure causes such as HTTP 429 or 404 — under
localized summaries while preserving individual details and text filtering. The
details separate:

- **Operation:** for example, a thread check, board catalogue check, media download,
  storing captured posts, or media selection/filtering.
- **Observed result:** available error facts, HTTP status and, where supplied,
  a diagnostic code or reported retry time.
- **Next step:** guidance such as checking the source, checking storage or using an
  existing retry action.

**Watched URL (not necessarily the failed endpoint)** identifies the watched
thread/board context. It is not necessarily the address of the failed media
request or its CDN server.

## Interpreting messages

| Display | Meaning and limits |
| --- | --- |
| **HTTP 403** | The server refused the request. Check the source settings and reported status before retrying. |
| **HTTP 404 for a media file** | That file was not found. It does not mean the thread is gone. |
| **HTTP 429** | The server is throttling requests. |
| **Browser check** | Marked Cloudflare or browser-challenge pages (including CAPTCHA responses) are classified distinctly; `Retry-After` and host cooldowns still apply. |
| **DNS, connection or TLS failure** | MeowChan identifies the failed step from structured error data. |
| **Cancellation or timeout** | The operation was canceled or its deadline expired. |
| **Unknown cause** | The available data is insufficient. |

For storage errors, check the destination and free space.

## Showing waits and retrying

With **Problems only** enabled, **Also show waiting operations** adds request rows
and pending work to the list. This extra option starts off; source and text
filters still apply. Without **Problems only**, those rows are already included.
Showing waiting operations leaves batch retry selection unchanged.

**Waiting for request slot** and **Request cooldown** indicate a wait.
**Checking** indicates an active request. **Reported retry time** shows
the time reported by the source.

Retries follow queue, pause and source limits. Batch actions cover the
threads/boards captured when the action starts. Media retries cover missing
files in those threads.

## Sharing details carefully

**Copy details** confirms the copy action and may put unchanged URLs, local paths and raw error messages on the
clipboard. Remove sensitive information before sharing.

Passive diagnostics adds no automatic telemetry or active connection probes.
Viewing, refreshing and copying do not start additional network requests; normal
downloads may continue in the background.

MeowChan's diagnostics record selected operation and failure details without
collecting process memory. For account-bound Booru HTTP, worker service errors
record a fixed message. Full process dumps captured by external tools or the
operating system can contain Booru credentials, including the reversible HTTP
Basic header.
