# UI-Abnahme-Skripte (`scripts/ui/`)

Dieses Verzeichnis enthält Hilfsskripte für die gerenderte visuelle UI-Abnahme von MeowChan im privaten Linux-Xvfb.

- [screenshot-matrix.sh](screenshot-matrix.sh) — erzeugt Screenshots der 1.2.0-Flächen (`plugins`, `details`, `watchers`, `settings`, `firstrun`, `booru-gallery`) über die isolierte `MeowChan.DesktopSmoke`-Infrastruktur (`scripts/run-desktop-smoke.py`, `scripts/run-review-fixtures.py`) samt `matrix-manifest.json` und Offline-Prüfseite `index.html`.
- [release-gallery.sh](release-gallery.sh) — erzeugt kuratierte 1.2.0-Release-Screenshots (`1600×1000`, hell/dunkel, `en`/`de`, verlustfrei PNG-optimiert) über das neutrale SFW-Demo-Profil (`tests/Fixtures/demo-profile/`) sowie `screenshot-matrix.sh`/`DesktopSmoke` für `Assets/screenshots/1.2.0/`, `README.md` und `docs/Help.md`.

- [rc-screenshots.py](rc-screenshots.py) — nimmt die Werbemotive von 1.2.0 im finalen Linux-RC mit kuratiertem Wegwerfprofil und privatem Xvfb auf. Szenen, Sprachen und Freigabe stehen in der [Aufnahmeanleitung](../../docs/development/rc-screenshots-1.2.0.md).

Ausführliche Anleitungen, Abdeckung, Sicherheitsregeln und Szenario-Verträge:

- [docs/development/ui-render-matrix.md](../../docs/development/ui-render-matrix.md)
- [docs/development/release-gallery.md](../../docs/development/release-gallery.md)
- [tests/Fixtures/demo-profile/README.md](../../tests/Fixtures/demo-profile/README.md)
