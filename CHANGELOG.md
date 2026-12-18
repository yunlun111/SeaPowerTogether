# Changelog

## 0.1.0 — 2026-12-19

First public release.

- Co-op multiplayer: host-authoritative simulation, guest scene load from host save, host state stream, guest command replay.
- Time authority: per-player speed requests, slowest request wins, pause by any player.
- AI adjutant and autopilot: task catalog with PLA / Warsaw Pact / NATO terminology, formations, free-text orders, advice with historical notes, one-click `副官托管`.
- Unattended scenario runner (`Commander/AutoTest`), episode runner and policy search.
- Cold-war style HUD and configurable panel.
- Build compatibility updated for **Sea Power 0.9.3** (`Globals.OpenMission`, `LayerKind.All`, read-only mission-path property); in-game verification of 0.9.3 is ongoing.
- Repository prepared for public release: MIT license, user guide, third-party notices, no binaries or game assemblies in the repository.

### Known issues

- 2 players maximum.
- Missile flight and contact table are not synchronised to the guest.
- No reconnect; no Steam P2P relay.
- Linear campaigns are not supported.
