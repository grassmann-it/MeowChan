# UI-Abnahme-Skripte (`scripts/ui/`)

Dieses Verzeichnis enthält Hilfsskripte für die gerenderte visuelle UI-Abnahme von MeowChan im privaten Linux-Xvfb.

- [screenshot-matrix.sh](screenshot-matrix.sh) — erzeugt Screenshots der 1.2.0-Flächen (`plugins`, `details`, `watchers`, `settings`, `firstrun`, `booru-gallery`) über die isolierte `MeowChan.DesktopSmoke`-Infrastruktur (`scripts/run-desktop-smoke.py`, `scripts/run-review-fixtures.py`) samt `matrix-manifest.json` und Offline-Prüfseite `index.html`.

Ausführliche Anleitung, Matrix-Abdeckung, Sicherheitsregeln und die Schnittstelle für das direkte 108-Zellen-Szenario (`ui-render-matrix`):

- [docs/development/ui-render-matrix.md](../../docs/development/ui-render-matrix.md)
