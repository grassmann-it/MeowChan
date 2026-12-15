# Change the download folder or move managed media

In **Settings → Downloads**, choose an existing download folder. **Save only new
downloads here** is the default: accepted transfers and their retries keep their
recorded destination, and existing files do not move. **Manage download
storage** also opens from the Downloads menu.

To transfer existing media, select active/watched threads or the whole managed
inventory (with optional saved Booru originals). Check the preview: it shows
the selection, source folders, file counts, required space, and excluded or
protected sources. MeowChan copies managed files, verifies their length and
SHA-256, then switches the selected references. Outstanding transfers can
finish before their files follow. Unmanaged files and read-only folder sources
are not removed. You can pause, resume, or stop the remaining transfer.

## What can be freed?

- **Existing downloads, historical paths and shared copies:** **Copy and keep
  old files** still switches the selected references to the new copies. It
  does not free space at the source. MeowChan cannot infer exclusive use from
  a manifest or from the absence of another reference in the current profile.
  An older or offline profile can still point to those files.
- **Exclusive copies created by a transfer:** Check **Reserve the new copies
  for this profile only** when copying to the new folder. This creates a new,
  privately assigned copy; it does not claim ownership of the source. On a
  later move to a different folder, the preview can offer **Move and free
  verified old files** for that copy. Or copy first and ask to free eligible
  source files from the recorded transfer. In a mixed selection, only
  qualifying sources can be freed.
- **Backups and sharing:** Do not share privately assigned folders or make
  manual profile-only clones that still use their media. MeowChan's profile
  snapshot and upgrade-copy paths revoke the existing exclusive assignments
  before copying references, so those copies stay protected even if the
  snapshot moves or is offline. If you have shared a private folder, have an
  unregistered profile-only clone, or are unsure, choose **Copy and keep old
  files**, not release. MeowChan cannot discover raw filesystem clones made
  outside the app.

For example, the first transfer from A to B can make private copies in B but
will not free unassigned files in A. A later transfer from B to C can free the
eligible copies in B without touching A. Choose the exclusive-copy option
again if the copies in C should also qualify on a future move.

The status separates copied, switched, released and protected bytes. An
interrupted release is counted when the stage is fully released; use **Resume
transfer** to retry a still-eligible stage. These are logical file sizes,
not a measurement of free space on the volume. Shared files, pending work,
changed/unavailable disks, failed checksums and unresolved references can
prevent release.

## Recovering after an interruption or upgrade

If an older storage transfer was interrupted while switching references, its
journal might not have a durable profile volume ID. On Linux, a remount can
change the device number; reconnecting the drive at the same path is not enough
if the journal can no longer verify the original directory. Keep the journal
and both sets of media files. Retry startup on the original mount only if its
recorded identity is still available. Otherwise, recover from a verified
pre-transfer backup in a separate location, or seek assistance before editing
the journal or deleting any files.

Even if you never moved your download folder, a pending download from an older
profile may restart from the beginning after an upgrade. If the saved resume
receipt cannot prove that the profile owns the `.part` file, MeowChan will not
reuse or delete it. Restarting can use extra bandwidth and disk space. Do not
remove leftover partial files unless you have independently confirmed their
ownership and that no profile is still using them.

If an old download journal needs confirmation for more than eight historical
destination folders, use **Retry missing media** again to reach the next group
of folders, even if earlier folders are unavailable or you decline them.

## Ownership and restart contract

Relocation keeps its existing journal and switch replay. The private option
adds a receipt only in an output directory created by this transfer; it
binds the profile's physical identity and current random epoch to the
physical directory, its published path, and the exact verified file
inventory. It cannot grant deletion rights to an existing path, a modified
inventory, a different profile, or a relocated/copied directory. Fresh
ordinary downloads are not automatically assigned. The receipt and
profile epoch are not substitutes for the folder-sharing agreement above.

The metadata-only snapshot writers rotate the epoch under the same profile
lock before capture and omit ownership metadata. Revocation is deliberately
conservative: removing a backup, or failing to finish one, does not re-enable
the old epoch. Subsequent transfers can create newly assigned private copies.
The additional fields are optional in the journal and old release markers
alone never authorize deletion.

Release rechecks target identity and contents, reserves the source against
transfers, checks remaining references and the current ownership receipt
under the profile write lock, and verifies the source files. A separate
journal checkpoint precedes the first removal. Replay rechecks those same
conditions; it can accept an already removed file only after an authorized
release checkpoint. Only named, verified inventory members are removed.
The directory, receipt and unrelated files are not recursively removed.
