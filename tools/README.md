# tools

- `port.toml` - the port's portmaster-unity settings (`pmu port new` / `pmu port package`): the route, the setup's
  conversions, the runtime options written to `port.env`, the 4:3 patch, the clock hook, the cheats file.
- `patch/` - `blas43`, the 4:3 patcher (Mono.Cecil): the setup runs it on the game's own `Assembly-CSharp.dll`: the 4:3
  picture and menus, the options screens centred, the teleport map's black backing, the VSync entry shown as "FPS
  Counter", the pause menu's Cheats row, and no PC-only settings (the Video page's Window Mode and Resolution rows).
  `build.sh` builds it as a self-contained linux-arm64 file (.NET 8 SDK).
- `hooks/clocks.sh` - put into the launcher by the setup: GPU and memory at full clock, the CPU on demand, all put back
  when the game ends.
- `cheats.txt` - the cheats menu's entries (the game's own developer console commands); the same file as
  `port/blasphemous/cheats.txt`.
- `portmaster-unity/` - the port's changes to portmaster-unity (upstream commit in `upstream.txt`):
  - `cheatmenu.c`, `cheatmenu.h`, `cheats-hooks.patch`: ua_host's cheats menu (`UA_CHEATS`), hooked into the input,
    the frame and the drawing;
  - `fmod-setup-header-fix.patch`: the FMOD converter's Vorbis setup headers, joined from FMOD's two parts and
    checked by their CRC32;
  - `host-before-cheats.patch`: the earlier runtime changes this port uses (FPS counter options, GC and pacing);
  - `fpsosd-getter.patch`: the FPS counter off until the game's own setting turns it on.
  Apply them to a portmaster-unity checkout, then build its runtime (`runtime/build.sh`) and pmu
  (`setup-rs/tools/build_pmu.sh`).
