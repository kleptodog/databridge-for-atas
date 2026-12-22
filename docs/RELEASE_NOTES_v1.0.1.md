# DataBridge for ATAS v1.0.1 — Public Beta Release Notes

**Status:** Unofficial community project — **public beta candidate** (not affiliated with, endorsed by, or supported by ATAS).  
**Code signing:** The Windows installer is **currently unsigned**. Windows SmartScreen may display an unrecognized-app warning. Always verify the SHA-256 checksum below before running. Code signing can follow separately.

## Data Mode & Key Limitations

- **Completed bars and per-bar numeric `ValueDataSeries` only.**
- The currently forming bar (`loadedBars - 1`) is always excluded.
- Cannot currently read orderbook/DOM depth, per-price footprint/cluster tables, chart drawings, custom graphics, or standalone ATAS widgets.
- One running ATAS platform at a time (ATAS Classic or ATAS X).
- Read-only observational access only — no alerts, no intrabar trigger monitoring, and no order execution.
- Returned values reflect whatever attached indicators currently store (indicators may recalculate or repaint historical values).

## What Changed in v1.0.1

- **Accurate privacy wording across docs and installer:** Clarified that DataBridge runs locally with no cloud relay or telemetry of its own, **but your connected AI application may send requested tool results to a cloud provider for processing**. Added a privacy notice directly before Step 3's First Test Prompt, documented that an attached reader covers all panels (including hidden numeric series and exposed public scalar indicator settings), noted that saved captures remain available on disk after ATAS closes, and reinforced the warning against sharing `config.json`, tokens, credentials, account numbers, or full chart exports.
- **Build-machine privacy & packaging hardening:**
  - Enabled deterministic Release builds with neutral source-path mapping (`/_/`), disabled debug symbols (`DebugType=none`), and excluded loose `.pdb` files, `web.config`, and static-web-assets manifests from distribution.
  - Added an explicit exclusion filter in `installer/DataBridgeForAtas.iss` and a strict allowlist check in `build-release.ps1`.
  - Added `scripts/Test-ReleasePrivacy.ps1` to verify PE debug directories on all four DataBridge managed DLLs (zero CodeView/PdbChecksum entries or `.pdb` strings), restrict Microsoft's stock .NET 10 `apphost` launcher stubs strictly to `apphost.pdb` (no local paths), check forbidden filenames, and scan staged files, the installer manifest/binary, the matching source archive, and the public-beta ZIP for generic private-path/secret patterns and dynamic local user/machine/repo paths.
- **Single version source (`1.0.1`):** Centralized versioning in `Directory.Build.props`; `Host` and `Reader` now read their assembly informational version at runtime. Wire protocol (`1`), chart metadata schema (`1`), and history manifest format (`1`) are unchanged.
- **Source-build prerequisites & docs:** Clarified that `build-release.ps1` builds both `Reader` and `ReaderX` (requiring both ATAS Classic and ATAS X locally), while end users only need their chosen platform. Added `COMPATIBILITY.md` and these release notes.
- **Complete GPL-3.0 package:** Release bundle includes the installer, matching source archive (with build scripts, installer script, privacy scanner, and `LICENSE`), offline HTML guides, pilot checklist, compatibility matrix, release notes, and `SHA256SUMS.txt`.

## Compatibility & Verification Status

See [COMPATIBILITY.md](COMPATIBILITY.md) for the full compatibility table.

- Built against **ATAS Classic `8.0.17.240`** and **ATAS X `8.0.16.689`** reference assemblies.
- Automated suite (`DataBridge.Tests`, simulated ATAS contracts plus compiled host/proxy integration): **197 passed, 0 failed** (executed via `build-release.ps1` without `-SkipTests`).
- **Pending before final sign-off:** Live `1.0.1` checks on ATAS Classic and ATAS X separately (3 completed bars vs chart, forming-bar rejection, transition to next bar, small two-pass capture + offline readback) and isolated Windows installer/upgrade/restart/uninstall verification.

## Verifying Downloads on Windows

In PowerShell, run:

```powershell
Get-FileHash .\DataBridge-for-ATAS-Setup-1.0.1.exe -Algorithm SHA256
Get-FileHash .\DataBridge-for-ATAS-1.0.1-public-beta.zip -Algorithm SHA256
```

Compare each hash (case-insensitive) with `SHA256SUMS.txt` or `DataBridge-for-ATAS-1.0.1-public-beta.zip.sha256`.

## License

GNU General Public License v3.0 (GPL-3.0). See `LICENSE.txt` (or `LICENSE` in the source archive).
