# Reference themes (VS Code Light+)

Traceably versioned reference files for the VS Code Light+ color theme. `ExternalJsonThemesTests`
uses them to prove the import of the reference file with its actual inheritance instead of a
self-made flat fixture.

| File | Upstream path | SHA-256 |
| --- | --- | --- |
| `light_plus.json` | `extensions/theme-defaults/themes/light_plus.json` | `bf64f3ec2a80788fad115086bd10fd4136dd1d760ec478f4107756f098d101ea` |
| `light_vs.json` | `extensions/theme-defaults/themes/light_vs.json` | `fa7d01466a6a32a2b7be30529d12b1fec528959aa5e9938e1a9802550bf19a52` |

- Upstream project: Visual Studio Code (microsoft/vscode), bundled extension `theme-defaults`.
- Version: Visual Studio Code 1.147.0 (stable, product date 2026-11-17), copied verbatim from the
  installed distribution; the SHA-256 digests above pin the exact bytes.
- License: MIT, © Microsoft Corporation. Redistributed here unchanged as test reference data.

## Actual inheritance

`light_plus.json` declares `"include": "./light_vs.json"` and carries no `colors` of its own:
every color of the Light+ theme is inherited from `light_vs.json`. MeowChan never opens
`include` paths (the path is only reported in the import report), so the test resolves the
reference file's actual inheritance the way VS Code does — the included file under the including
file's own members, colors merged per key — and imports the resolved material. The raw file is
additionally checked to stay refused instead of silently resolving its included base.
