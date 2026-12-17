# Blasphemous for the RG353V (PortMaster port)

**Blasphemous** (The Game Kitchen), the dark action platformer, on the **Anbernic RG353V** and other 64-bit ARM Linux
handhelds, as a **PortMaster port**. It runs the game's own code on Unity's 64-bit Android player, in a 4:3 picture
that fills the handheld's screen, at a steady 60 fps, with a cheats menu.

![Blasphemous on the RG353V](images/preview.png)

**No game files are or will be included.** You need your own copy of **Blasphemous for Linux** (Steam or GOG). On the
first start the port sets the game up on the handheld from your copy (about an hour and a half, once). Please support the
developers: buy the game.

## What's new in v1.0.1 (2026-12-17)
- No PC-only settings left: the Video page's Window Mode and Resolution rows are gone.

v1.0.0 (2026-12-17): the first release, tested on the RG353V (ArkOS 2.0, PortMaster 2026.11).

## What the port changes

| | The PC game | This port |
|---|---|---|
| Picture | 16:9 | **4:3 filling the screen**: the world shows more above and below, the HUD sits at the screen's edges, and the inventory, map, options and dialogs fill the whole screen (the options screens centred; the Prie Dieu's teleport map on black, the game no longer showing around it) |
| Speed | | a **steady 60 fps** in play: GPU and memory at full clock with the CPU on demand (it stays cool), the game's garbage collection moved into room changes (behind the black fade), and motion paced to the display |
| Cheats | (the game's hidden developer console) | a **Cheats** row in the pause menu's options (**Select**, then **Y** Game Options, then **Cheats**) opens a cheats menu: God mode, Endless Fervour, refill health and Bile Flasks, teleport to any Prie Dieu, open every Prie Dieu, kill all enemies here, max Tears of Atonement, all skills, all items |
| FPS counter | | off by default; **Settings > Video > FPS Counter** (the game's VSync entry) shows a small counter in the bottom right |
| Sound | FMOD | the game's FMOD banks converted on the handheld and played by the port's own FMOD player |
| Videos | 1080p | the intro and cutscenes converted to 960x540 (the full-size ones were too heavy to play) |
| Quit | | **Select + Start** |

The game itself is unchanged: its levels, saves, music and sounds. Every change to its code is in
`tools/patch/Program.cs` (the 4:3 patch, one comment per step); the cheats are the game's own console commands
(`tools/cheats.txt`), run by the port's host (`tools/portmaster-unity/cheatmenu.c`).

## Requirements
- **Blasphemous for Linux**, the current version (Unity 2017.4.40f1; the setup checks it): Steam or GOG.
- **A 64-bit ARM handheld with PortMaster** and GLES 3 (RK3566 and newer).
- About **9 GB free** on the card with the ports folder while the setup runs (the game is about 840 MB; the
  finished port takes 3.2 GB and the rest is given back).

| | |
|---|---|
| **Tested** | Anbernic **RG353V**: ArkOS 2.0, PortMaster 2026.11 (a fresh install: setup 95 minutes, then the game at 60 fps) |
| **Should work** | other RK3566 devices (RG353P/M/VS, RG503) and 64-bit ARM PortMaster systems with GLES 3 |

## Getting the game files
The port needs the game's **Linux** build: the folder with `Blasphemous.x86_64` and `Blasphemous_Data/`.
- **GOG:** download the Linux installer (`blasphemous_*.sh`) and copy that one file; the setup unpacks it.
- **Steam on Linux or a Steam Deck:** install the game (Steam installs the Linux version there), then **Library >
  Blasphemous > right click > Manage > Browse local files**, and copy that folder (`steamapps/common/Blasphemous`).
- An archive of the folder (`.zip`, `.7z`, `.tar.gz`) works too.

## Installing
1. **Download** `Blasphemous-RG353V-<version>.zip` from [Releases](../../releases).
2. **Unzip it into your ports folder** (on ArkOS `roms/ports/` or `roms2/ports/`): you get `Blasphemous.sh`, the
   `blasphemous` folder, and `images/Blasphemous.png` for the Ports menu.
3. **Copy your game files** (see above) into **`ports/blasphemous/gamedata/`**.
4. **Start Blasphemous** from Ports. The first start shows the setup on screen: it unpacks Unity's player (it comes
   with the port: nothing is downloaded), converts the game's pictures, sounds and videos for the handheld and packs
   the game for the player (about an hour and a half on the RG353V; leave it plugged in). If it is interrupted, start it again: it continues
   where it stopped. Then the game starts; later starts go straight into it.

The setup's log is `ports/blasphemous/patchlog.txt`. Saves and settings are in `ports/blasphemous/data/`. The setup
moves the game's files into the converted game and deletes installers and archives when it is done
(`keep_installers=1` in `ports/blasphemous/setup.txt` keeps them).

## Playing
| | |
|---|---|
| Play | the game's own gamepad controls (remap in the game's Settings) |
| Inventory | **Start** |
| Map / pause | **Select** |
| Cheats | **Select** (pause/map), **Y** (Game Options), **Cheats**: d-pad, **A** choose, **B** back or close |
| Quit | **Select + Start** |

**Cheats:** God mode and Endless Fervour are switches (ON/OFF shown, back to OFF when the game restarts). Teleport to
a Prie Dieu lists them all and closes the menus before it goes. The item, skill and Prie Dieu cheats change your save
for good, like any cheat.

**Options** are in `ports/blasphemous/port.env` (e.g. `UA_FPS_OSD`, the counter's corner); the cheats menu's entries
are in `ports/blasphemous/cheats.txt` (the game's console commands, one line each).

## How it works
Blasphemous is a Unity 2017.4 game (Mono). The port runs it on **Unity's 64-bit Android player** through
[portmaster-unity](https://github.com/wild1walker/portmaster-unity)'s `ua_host`:
- **Unity's player** comes from small games of our own built with the game's Unity version (`blasphemous/donor/`); the
  setup unpacks it on the handheld. Nothing is downloaded.
- **The setup** (`blasphemous/setup/`, portmaster-unity's `pmu`) converts your copy: the 4:3 patch on the game's
  `Assembly-CSharp.dll` (`tools/patch`), the textures and shaders for the handheld's GPU, the FMOD sound banks to
  standard Ogg Vorbis, and the videos.
- **ua_host** runs the player natively, with the port's runtime options (`port.env`): the frame pacing, the garbage
  collection in room changes, the FPS counter and the cheats menu.
- **Changes to portmaster-unity** (in `tools/portmaster-unity/`): the cheats menu (`cheatmenu.c`, `cheats-hooks.patch`),
  a fix to its FMOD converter (`fmod-setup-header-fix.patch`: the Vorbis setup headers it reads from the game's own
  FMOD library came out wrong for this game, which played every sound as noise; it now joins FMOD's two-part headers
  and checks each against its id, the header's CRC32), and the earlier runtime changes this port uses
  (`host-before-cheats.patch`: the FPS counter's options, the GC and pacing options; `fpsosd-getter.patch`: the counter
  off until the game's setting turns it on), against the upstream commit in
  `upstream.txt`.

## Building from source
`tools/port.toml` is the port's portmaster-unity settings: with a portmaster-unity checkout (the patches above applied)
`pmu port new blasphemous --data <game folder>` makes the port folder and `pmu port package` the zip (see
portmaster-unity's docs/porting.md). `tools/patch` is the 4:3 patcher (.NET 8, Mono.Cecil), `tools/hooks/clocks.sh`
the clock profile the setup puts into the launcher.

## Credits
- **Blasphemous** by **The Game Kitchen**, published by **Team17**: the game.
- **portmaster-unity** by wild1walker (MIT) and the parts it ships (Mono, libhybris, Unity's player from our donors,
  and the others listed in `blasphemous/licenses/`); **PortMaster**.
- The port: **retrogameworld** (Reddit u/evillurkz).

The port's own files (scripts, patcher, cheats menu, fixes) are MIT (`LICENSE`). The game is The Game Kitchen's; this
port contains none of it. Unity is a trademark of Unity Technologies; this port is not affiliated with Unity
Technologies or the game's makers.
