# Contributing

Thanks for your interest in Sea Power Together.

## Before you start

- The mod is built against the game's managed assemblies from a local install. Game DLLs are copyrighted and must never be committed to this repository.
- Build with `-p:GameDir="<path to Sea Power>"` or set the `SEA_POWER_DIR` environment variable.
- Target framework is `net472`; use the .NET SDK installed on your machine (tested with .NET 8 SDK). BepInEx 5.4.x is the runtime.

## Project layout

- `src/` — plugin source (C#). Keep subsystems in their folders: `Ai`, `Net`, `Session`, `Sim`, `Time`, `Training`, `Ui`.
- `tools/probe/` — standalone protocol probe, independent of the plugin.
- `Docs/` — technical notes and scenario-fitting notes.
- `package/` — multiplayer test guide.
- `使用说明.md` — the user manual. Update it when you change a user-facing feature, hotkey, button or config key.

## Pull requests

- Keep changes focused and describe the scenario/setup you tested.
- Include the tested game version, BepInEx version and relevant log lines (`BepInEx/LogOutput.log`, `spt-air.log`, `spt-autotest.log`).
- Do not add binaries, game files, personal paths, emails, tokens or other private information. Use placeholders (e.g. `<SteamLibrary>\steamapps\common\Sea Power`) in docs and comments.
- Match the existing code style: no new external dependencies without discussion.

## Issues

Please use the issue template and include:

1. Game version and BepInEx version.
2. What you did, what you expected, what happened.
3. Log excerpts and, for UI problems, a screenshot.

## License

By contributing you agree that your contributions are licensed under the MIT License (see `LICENSE`).
