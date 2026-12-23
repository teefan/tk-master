# TK Master — Three Kingdoms Mod Workbench

**A friendly, local mod workbench for *Total War: THREE KINGDOMS*, built for the Feral native Linux port and powered by [RPFM](https://github.com/Frodo45127/rpfm).**

[![License: MIT](https://img.shields.io/badge/license-MIT-3ddc97.svg)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-5c2d91.svg)](https://dotnet.microsoft.com/)
[![Platform: Linux](https://img.shields.io/badge/platform-Linux-f2c14e.svg)](#requirements)

TK Master wraps the things modders actually do into one local web app — no terminal knowledge needed, no cloud, nothing leaves `127.0.0.1`:

- **Mods & Load Order** — see every Workshop and local pack, edit `user.script.txt` with drag-free ↑/↓ buttons, automatic backups.
- **Mod Doctor** — run RPFM diagnostics against your 3K vanilla dependency cache and triage 777 findings at a glance instead of scrolling a raw tree.
- **Translation Fixer** — search `.loc` keys or text across vanilla + all mods in a few hundred milliseconds, then fix a wrong line into a **patch pack** without ever touching the original mod.
- **Extract & Inspect** — browse vanilla game files or any mod pack and export files or TSV tables to disk.
- **Map** — opens the companion [TK Map](https://github.com/teefan/tk-map) 3D campaign map viewer (hex board, real campaign terrain, illustrated map) right inside TK Master, or in a new tab, with live status of the viewer server and the map bundle on disk.
- **Dashboard** — one glance at the Feral port layout, RPFM connection, dependency cache and load order.

![Dashboard](docs/screenshots/dashboard.png)

---

## Features in detail

### Mods & Load Order
- Scans the Feral port's Workshop symlinks (`~/.local/share/feral-interactive/Three Kingdoms/VFS/Local/mods/`) and local packs in `<game>/share/data/data/` (vanilla packs are filtered out using RPFM's `LnxSteam` vanilla list).
- Reads and writes `VFS/User/AppData/Roaming/The Creative Assembly/ThreeKingdoms/scripts/user.script.txt`.
- **Order rule on the Feral port: the first entry has the highest priority** (it overrides everything below it). TK Master keeps that rule front and centre.
- Every save writes a timestamped backup to `~/.local/share/tk-master/backups/`.
- Reports broken symlinks, target existence and pack sizes.

![Mods & Load Order](docs/screenshots/load-order.png)

### Mod Doctor
- Pick packs (presets: *Active load order*, *All local*, *All workshop*, *Clear*) and run RPFM's diagnostics with the 3K vanilla data as reference.
- Summary chips by level (error / warning / info) and by report type; filter by level, type or free text; up to 4 000 findings are pulled with a clear truncation note.
- On a 162 MB Workshop overhaul pack, a full pass took ~0.3–0.6 s and surfaced 777 findings (655 info `FileOverwrite`, 106 warning `NoReferenceTableNorColumnFoundNoPak`, 13 `FieldWithPathNotFound`, 1 `FileITM`, 2 `TableIsDataCoring`) — instantly filterable.
- No Assembly Kit on Linux is expected: Lua gets syntax checks only, and AK-only references are reported with `NoPak` in the type name.

![Mod Doctor](docs/screenshots/mod-doctor.png)

### Translation Fixer
- Search `.loc` tables by **key**, **text**, or **both**, across *all sources*, *vanilla only*, or *active load order*.
- A full scan of 262 loc files across 33 packs + vanilla took ~250 ms on NVMe.
- Click **Edit…**, change the text, and TK Master will:
  1. copy the `.loc` file into a new **Mod**-type patch pack (`~/.local/share/tk-master/patches/<name>.pack`),
  2. update the exact key's row through RPFM's `table.edit`,
  3. save the pack (a 112 109-row loc file becomes a ~26 MB pack in ~0.3 s),
  4. optionally copy it to `share/data/data/` (`chmod +x`) and put it **first** in `user.script.txt` (with backup of the previous file).
- Reusing the same patch name **accumulates fixes**: the existing patch pack is opened and edited instead of replaced.
- The original Workshop mod is never modified; Steam updates can't wipe your fix.

![Translation Fixer](docs/screenshots/translation-fixer.png)
![Fix modal](docs/screenshots/fix-modal.png)

### Extract & Inspect
- Pick *Vanilla game files* or any pack, enter a path prefix (`db/units_tables`, `text/`, `script/`, …) and list matching files.
- Extract them to a folder under your home or `/run/media` — DB/Loc tables can be written as **TSV** for spreadsheets.

![Extract & Inspect](docs/screenshots/extract.png)

### Map — TK Map integration
- Embeds [TK Map](https://github.com/teefan/tk-map) (a separate Vite + three.js app, `teefan/tk-map`) in a tab and links out to it in a new browser tab.
- Shows live checks on the viewer server (reachable? HTTP status), the `tk-map` repo on disk, and the map bundle in `~/.local/share/tk-master/maps/3k_dlc07_main_map` (title, build date, size, 3D terrain meshes/tris, terrain texture layers, material-map layers, seasonal snow masks, detail tile, starting factions / owned regions, historical characters, buildings / region traits, vegetation scatter instances/types/tris + seasonal atlases, 3D settlement models/parts/instances/tris, district buildings placed on layout slot anchors, empty-slot filler props placed on unoccupied anchors, illustrated raster).
- Configurable viewer URL (`tkMapUrl`, default `http://127.0.0.1:5173/`); start the viewer with `cd ~/Projects/JavaScript/tk-map && npm run dev` (one-click copy in the tab). When the server is offline the tab shows the command and bundle status instead of a broken frame.

![Map — TK Map](docs/screenshots/map.png)

---

## Requirements

| Requirement | Notes |
|---|---|
| **Linux** (tested on Manjaro, kernel 6.18) | Built around the Feral native port paths. The RPFM/filesystem logic works anywhere RPFM's server does; the Feral discovery is Linux-specific. |
| **.NET 10 SDK** | `dotnet --version` → 10.x. No NuGet packages are required — the backend only uses the shared framework (ASP.NET Core + `ClientWebSocket`). |
| **RPFM 5.3.4 Flatpak** | The app starts `flatpak run --command=rpfm_server io.github.frodo45127.rpfm` on demand and talks JSON-RPC over `ws://127.0.0.1:45127/ws`. |
| **Total War: THREE KINGDOMS** | Feral Linux port, detected through RPFM's settings or Steam library folders. |

> **Why the Flatpak and not the official Linux tarball?** The 5.3.4 `x86_64-unknown-linux-gnu.tar.zst` release (and AUR `rpfm-bin`, which repackages it) is compiled with host-specific GFNI/AVX-512 instructions and dies with `SIGILL` on CPUs without GFNI (e.g. i9-9900KF, Ryzen 5700X3D). The Flatpak build has 0 GFNI instructions (see [RPFM issue #377](https://github.com/Frodo45127/rpfm/issues/377)). Building RPFM 5.3.4 from source with default flags also works.

Installing RPFM Flatpak if you haven't yet:

```bash
flatpak remote-add --user --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo
flatpak install --user -y flathub org.kde.Platform/x86_64/6.11
curl -LO https://github.com/Frodo45127/rpfm/releases/download/v5.3.4/rpfm-v5.3.4.flatpak
flatpak install --user -y ./rpfm-v5.3.4.flatpak
```

Run the RPFM UI once (or let TK Master connect) so its settings know the 3K path — TK Master itself also auto-detects the install from Steam `libraryfolders.vdf`, filesystem scan and RPFM's settings.

## Quick start

```bash
git clone https://github.com/teefan/tk-master.git
cd tk-master
./scripts/run.sh
```

or directly:

```bash
dotnet run --project src/TkMaster -c Release
```

Then open **http://127.0.0.1:5188** (opened automatically unless `--no-browser`).

```
Usage: tk-master [--port 5188] [--no-browser] [--game-dir "/path/to/Total War THREE KINGDOMS"]
```

On startup TK Master connects (or spawns) `rpfm_server`, selects the `three_kingdoms` game and — if the dependency cache is missing or outdated — generates it (reads the vanilla packs once, ~5 s, cached at `~/.var/app/io.github.frodo45127.rpfm/config/rpfm/dependencies/3k.pak*`). The session stays alive while the app runs; closing the app ends a server it started itself.

### Publish a standalone build (optional)

```bash
dotnet publish src/TkMaster/TkMaster.csproj -c Release -r linux-x64 --self-contained false -o publish
./publish/tk-master --no-browser
```

---

## How it works

```
┌────────────────────────────┐        HTTP + JSON        ┌──────────────────────────────┐
│  Browser SPA (wwwroot/)    │ ◀───────────────────────▶ │  ASP.NET Core minimal API    │
│  index.html · app.css · js │    127.0.0.1:5188         │  (Services/*.cs)             │
└────────────────────────────┘                           └──────────────┬───────────────┘
                                                                        │  JSON-RPC 2.0
                                                                        │  ws://127.0.0.1:45127/ws
                                                                        ▼
                                                          ┌──────────────────────────────┐
                                                          │  rpfm_server 5.3.4 (Flatpak) │
                                                          │  packs · tables · diagnostics│
                                                          └──────────────────────────────┘
```

- **Zero NuGet dependencies.** The backend is pure `net10.0` + the ASP.NET Core shared framework. RPFM is spoken to with `ClientWebSocket` + `System.Text.Json` (snake_case).
- **No Assembly Kit needed** for anything TK Master does — DB/Loc tables and diagnostics come from RPFM's 3K definitions and the generated dependency cache.
- **Flatpak sandbox rule:** work folders (patches, exports, backups, logs) live under the user's home so the Flatpak RPFM server can read/write them. `/tmp` is private to the Flatpak sandbox — TK Master refuses extract destinations outside home or `/run/media` with an explanatory error.

### Project layout

```
src/TkMaster/
  Program.cs                 minimal API endpoints + startup
  Models/ApiModels.cs        RPFM DTOs (snake_case) + REST request models
  Services/
    AppPaths.cs              XDG paths, config.json, file logger
    GameEnvironment.cs       Feral port + Steam + RPFM-settings discovery
    UserScriptService.cs     user.script.txt parser/writer with backups
    RpfmClient.cs            server lifecycle, WebSocket JSON-RPC, jobs, cache generation
    InventoryService.cs      Workshop symlinks, local packs, doctor candidates
    DoctorService.cs         diagnostics run + paginated findings
    LocService.cs            loc search + patch pack creation/accumulation
    ExtractService.cs        list/extract files (TSV option)
  wwwroot/                   index.html, css/app.css, js/app.js
scripts/run.sh               convenience launcher
docs/screenshots/            UI captures used in this README
```

### HTTP API (used by the SPA; handy for scripting)

| Method | Route | Purpose |
|---|---|---|
| GET | `/api/status` | app/env/RPFM status, counts, paths |
| POST | `/api/rpfm/connect` | force reconnect + re-select 3K |
| POST | `/api/rpfm/cache` | regenerate the 3K dependency cache |
| GET | `/api/mods` | inventory (Workshop, local packs, load order) |
| POST | `/api/loadorder` | `{ mods: [...] }` → back up + write `user.script.txt` |
| GET | `/api/doctor/packs` | Doctor candidates with active flags |
| POST | `/api/doctor/run` | `{ packs: [paths] }` → diagnostics summary + findings |
| POST | `/api/loc/search` | `{ query, mode, scope, limit }` → matches |
| POST | `/api/loc/fix` | `{ source, locPath, key, newText, patchName, install }` → patch pack |
| POST | `/api/extract/list` | `{ source, prefix, limit }` → matching files |
| POST | `/api/extract/run` | `{ source, paths, destination, asTsv }` → extracted files |
| GET | `/api/map/status` | TK Map server reachability + map bundle info on disk |
| POST | `/api/map/url` | `{ url }` → validate + save the viewer URL, returns fresh map status |

---

## Configuration & data locations

Config file: `~/.config/tk-master/config.json` (created on first run)

```json
{
  "gameDir": null,                          // override auto-detection
  "rpfmCommand": "flatpak",
  "rpfmArgs": ["run", "--command=rpfm_server", "io.github.frodo45127.rpfm"],
  "rpfmHttpBase": "http://127.0.0.1:45127",
  "rpfmWsUrl": "ws://127.0.0.1:45127/ws",
  "defaultPatchName": "zz_translation_patch.pack",
  "tkMapUrl": "http://127.0.0.1:5173/"       // companion TK Map viewer URL
}
```

| Path | What |
|---|---|
| `~/.local/share/tk-master/patches/` | Patch packs built by Translation Fixer |
| `~/.local/share/tk-master/backups/` | Backups of `user.script.txt` before each save |
| `~/.local/share/tk-master/exports/` | Default extraction destination |
| `~/.local/share/tk-master/maps/` | Map bundles read by TK Map (shown in the Map tab) |
| `~/.local/share/tk-master/tk-master.log` | App log |
| `~/.local/share/tk-master/rpfm_server.log` | Output of the `rpfm_server` process TK Master started |

---

## Safety notes

- **Workshop content and its symlinks are read-only** to TK Master. Packs are opened from their real paths; nothing is written there.
- **Vanilla packs are never saved over.** Patch packs are new `Mod`-type packs; the game's own packs are only read.
- **`user.script.txt` edits are backed up** before every write.
- **Installing a patch** copies it to `<game>/share/data/data/<patch>.pack`, sets `0744` permissions (the Feral port needs an executable bit on packs) and inserts it **first** in `user.script.txt`. Remove the file and the `mod "…";` line to uninstall.
- Translation fixes rely on the engine merging `.loc` entries by key and on the patch sitting above the original mod in the load order. If a key still shows old text in game, check order first.

## Verified on

Manjaro Linux · i9-9900KF · 32 GB RAM · RTX 2080 Ti · RPFM 5.3.4 Flatpak · 33 Workshop mods · 37 vanilla packs (40 GB).

- 3K dependency cache generated in ~5 s (`3k.pak1..3` ≈ 100 MB).
- Loc search: 262 `.loc` files across 33 packs in ~250 ms (`abilities_on_screen_description_assist_army` → vanilla + the Vietnamese localization mod).
- Diagnostics on a 162 MB overhaul pack: 777 findings in 0.57 s.
- Translation fix on a 112 109-row loc file: patch pack saved in ~0.3 s; re-open shows the edited row; two successive fixes accumulate in the same patch.
- UI driven end-to-end with headless Chrome (all tabs, load-order add/save/remove, Doctor run, Translation Fixer modal → save, Extract listing) with zero console errors.
- Map tab (v0.1.7): TK Map v0.9.0 embedded live inside the iframe (hex board, Starting factions, textured Terrain 3D with 3D settlement models + district buildings on slot anchors + generic empty-slot filler props and Settlement models toggle, Chang'an region card with buildings & traits, Trees & rocks overlay, seasonal snow/tree atlases, normal & detail toggles all work inside the frame); `/api/map/status` reports the server online, the bundle (186 MB / 194,555,387 bytes, 3D terrain: 319 meshes · 6,060,175 tris, 32 texture layers, 32 material layers, 6 snow seasons, 512px detail tile, 34 starting factions · 201 regions owned · 86 historical characters · 371 buildings · 128 traits, 112,319 vegetation instances · 51 types · 14.69M tris · 5 seasonal atlases, 200 settlements · 228 models / 366 parts · 62,893 instances · 3,072,149 tris · 19 textures, 176 district buildings placed at slot anchors · 13,958 instances · 627,736 tris · 1 skipped, 884 empty-slot filler props · 9,229 instances · 591,887 tris, illustrated raster) and repo detection; offline URL state and URL restore verified via UI.

## Limitations & roadmap

**v0.1 limitations**
- Load-order management covers `user.script.txt` (local mod packs + listed packs). *Movie*-type packs cannot be reordered by the Feral port this way.
- The Translation Fixer edits one key at a time and writes the complete `.loc` file it was copied from into the patch pack (predictable, but larger than a one-key loc).
- No Assembly Kit: Lua scripts get syntax checks only; no battle-map editor, no AK startpos build.
- Windows-only helpers (TK Mod Manager, script-extender DLL injection) do not apply to the Feral native binary and are out of scope.

**Roadmap**
- [ ] Batch translation editing: export matches to TSV/CSV, edit, re-import as one patch.
- [ ] Translation QA lints: untranslated strings, duplicate keys, mismatched format tokens/tags, missing keys vs vanilla.
- [ ] Fork-a-mod command (copy a Workshop pack to a local mod, edit, install, disable original).
- [ ] Load-order profiles (save/switch sets) and conflict map (which pack overrides which file).
- [ ] DB table viewer/editor on top of RPFM `table.rows` / `table.edit`.
- [ ] CAIME orchestration (campaign map pipeline) and Blender RV2 helper hooks.
- [ ] Pack diff (mod vs vanilla) reports.

## Credits & links

- **[RPFM](https://github.com/Frodo45127/rpfm)** by Frodo45127 — the engine behind every pack, table and diagnostic operation here (MIT).
- **[Campaign Map Toolkit / CAIME](https://github.com/TW-Campaign-Map-Modding-Team/CampaignMapToolkit)** — campaign map editing (not wrapped yet; recommended companion).
- **[rmv2_anim_blender_import_export](https://github.com/robert-d-schultz/rmv2_anim_blender_import_export)** — Blender add-on for 3K models and animations.
- **Native Linux Modding Guide** (Steam Community) — `user.script.txt` path and order rules for the Feral port.
- *Total War: THREE KINGDOMS* is © Creative Assembly / SEGA. This project is unofficial and not affiliated with Creative Assembly, SEGA, Feral Interactive or the RPFM authors.

## License

[MIT](LICENSE)
