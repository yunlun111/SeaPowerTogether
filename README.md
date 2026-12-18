# Sea Power Together

A co-op multiplayer and AI adjutant mod for **Sea Power: Naval Combat in the Missile Age**.

English summary below · [使用说明（中文）](使用说明.md)

- **Host-authoritative co-op**: the host runs the whole simulation; a guest loads the same battle, sees the full picture and issues orders that the host replays with the game's own APIs.
- **Paradox-style time control**: every player holds a speed request; the slowest request wins and anyone can pause.
- **AI adjutant**: give units to the AI for patrol, escort, ASW, AAW, surface strike, land strike, recon and more, with PLA / Warsaw Pact / NATO command terminology, formation deployment, free-text orders and one-click autopilot.
- **Unattended scenario testing**: autopilot can play a queue of scenarios end-to-end and log the outcome.

> Unofficial community mod. Not affiliated with Triassic Games.
> This repository contains no game assemblies, models, missions or other game assets; the game DLLs are referenced from your local installation at build time.

![.NET Framework 4.7.2](https://img.shields.io/badge/.NET_Framework-4.7.2-purple)
![BepInEx 5](https://img.shields.io/badge/BepInEx-5.4.x-blue)
![License: MIT](https://img.shields.io/badge/license-MIT-green)

---

## Installation

You need an installed copy of **Sea Power** and **BepInEx 5.4.x**.

1. Install BepInEx 5.4.x into the game folder (`BepInEx/` and `winhttp.dll` next to `Sea Power.exe`).
2. Put `SeaPowerTogether.dll` and `LiteNetLib.dll` into `<Sea Power>/BepInEx/plugins/`.
3. Launch the game; press `F9` to open the panel. `BepInEx/LogOutput.log` should contain `Sea Power Together v0.1.0 ready`.

For the full tutorial — multiplayer setup, AI adjutant, free-text orders, task catalog, hotkeys, configuration and troubleshooting — read **[使用说明.md](使用说明.md)**.

## Build from source

Requires the .NET SDK and a local, legally installed copy of Sea Power.

```powershell
dotnet build src/SeaPowerTogether.csproj -p:GameDir="<SteamLibrary>\steamapps\common\Sea Power"
```

`GameDir` can also be supplied through the `SEA_POWER_DIR` environment variable. Build output goes to `src/bin/Debug/net472/`. Without `-p:SkipDeploy=true` the build copies the DLLs into `<GameDir>/BepInEx/plugins/`.

The source is compiled against **Sea Power 0.9.3 Build 261116 Public Beta**. In-game verification of this version is ongoing; please report what works and what does not. The previous line targeted 0.8.7-261021.

## At a glance

| Area | What it does |
|---|---|
| Multiplayer | 2 players (host + guest), LiteNetLib UDP on port 7877, host saves and ships the battle, guest simulation frozen and driven by the host's state stream |
| Time | Each player requests pause or 0.5x–50x; slowest wins; host applies the clock; guest requests are forwarded |
| Adjutant | Suggest-and-approve advice with historical notes for some scenarios, plus full `副官托管` autopilot mode |
| Task catalog | Air defence, ASW, anti-surface, land strike, screening/blockade, reconnaissance, manoeuvre |
| Orders | Natural-language/free-text orders (e.g. `021 051 在右侧构建防空网络 间距12`), map-click task areas, formations, roles and spacing |
| Automation | Unattended scenario runner (`Commander/AutoTest`), policy search and episode runner for experiments |

### Task catalog

The three terminology sets select the same behaviour (no functional difference). The set is picked from the player's nation or can be cycled on the panel.

| Category | PLA | Warsaw Pact | NATO | Behaviour |
|---|---|---|---|---|
| Air defence | 防空巡逻 | Патруль ПВО | AAW Patrol | Air-space patrol |
| ASW | 反潜巡逻 | Поиск ПЛ | ASW Patrol | Area search |
| ASW | 反潜警戒线 | Рубеж ПЛО | ASW Barrier | Line patrol |
| Anti-surface | 反舰突击 | Удар по кораблям | ASUW Strike | Close and strike |
| Anti-surface | 拦截 | Перехват | Intercept | High-speed intercept |
| Land strike | 对陆攻击 | Удар по берегу | Land Strike | Land target attack |
| Screen/blockade | 编队警戒 | Охранение | Screen | Ring screen |
| Screen/blockade | 前出警戒 | Дозор | Picket | Forward picket |
| Screen/blockade | 伴随护航 | Сопровождение | Escort | Close escort |
| Screen/blockade | 海上封锁 | Блокада | Blockade | Area blockade |
| Recon | 区域侦察 | Разведка | Recon | Area search |
| Recon | 跟踪监视 | Слежение | Shadow | Stand-off shadow |
| Manoeuvre | 区域巡逻 | Боевое патрулирование | Area Patrol | Patrol/hold |
| Manoeuvre | 待机 | Район ожидания | Hold | Hold station |
| Manoeuvre | 脱离 | Выход из боя | Disengage | Evade threat |
| Manoeuvre | 返航 | Возвращение на базу | RTB | Return to base |

### Hotkeys

`1` AAW · `2` ASW patrol · `3` ASW barrier · `4` ASUW strike · `5` intercept · `6` land strike · `7` screen · `8` picket · `9` escort · `0` blockade · `P` patrol · `N` recon · `T` shadow · `C` hold · `V` disengage · `H` RTB · `L` cancel. `F9` toggles the panel; `F8` forces a resync.

## Known limitations

- **2 players** maximum (host + 1 guest); the transport is written for more clients but session logic is not.
- No weapon/missile state stream: the guest does not see missiles in flight; hit results are authoritative on the host.
- Contact tables (radar/sonar contacts) are not synchronised; the guest sees contacts from its own copy of the scenario.
- AI task state is not echoed back to the guest panel.
- No reconnect and no Steam P2P relay: use port forwarding or a virtual LAN.
- Linear campaigns are not supported; ordinary scenarios work.
- Game time compression is capped by the game's DOTS clock (about 2x actual on 0.8.7, 50x nominal); long extraction scenarios may time out.

## Project layout

```
src/            BepInEx plugin (C#, net472)
  Ai/           adjutant, AI commander, intent parser, task catalog, auto-test
  Net/          messages and LiteNetLib transport
  Session/      co-op session and scene sync
  Sim/          command replay, input blocking, snapshots
  Time/         time authority and patches
  Training/     episode runner and policy search
  Ui/           HUD and theme
  Plugin.cs     plugin entry point
tools/probe/    standalone protocol probe (net8.0)
Docs/           technical notes (Chinese)
package/        multiplayer test guide
使用说明.md      full user guide (Chinese)
```

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md). Issues and pull requests are welcome; please include the game version, BepInEx version and the relevant lines from `BepInEx/LogOutput.log` (and `spt-air.log` if aircraft are involved).

## License

MIT — see [LICENSE](LICENSE). Third-party dependencies are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md): BepInEx 5 (LGPL-2.1), HarmonyX (MIT), LiteNetLib (MIT). This project contains no game code or assets and is not affiliated with the game's developers or publisher.
