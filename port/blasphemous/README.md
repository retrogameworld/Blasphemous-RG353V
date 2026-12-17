# Blasphemous on PortMaster

Blasphemous runs on Unity's 64-bit (arm64) Android player, its own code on Unity's Mono for 64-bit ARM, run natively by
[portmaster-unity](https://github.com/wild1walker/portmaster-unity)'s `ua_host`. No game files come
with this port: you provide your own copy, and the first launch builds the game from it on the
handheld.

## What you need

- **the Linux build of Blasphemous (Unity 2017.4.40f1): its folder, the archive it came in (.zip, .7z, .tar.gz) or GOG's installer (.sh).** The setup checks the Unity version it was built with (this port is made
  for 2017.4.40f1).
- Unity's Android player comes with the port (`donor/`: small games built with Unity for it, whose APKs carry the player); nothing is downloaded, no Wi-Fi.
- About 9 GB free on the card during the setup (the finished port takes 3.2 GB; it takes about an hour and a half on
  an RG353V).
- A 64-bit (aarch64) handheld with GLES 3 (no 32-bit userland needed).

## Setting it up

1. Copy the game (its folder, the archive it came in, or GOG's Linux installer `.sh`) into
   `ports/blasphemous/gamedata/`.
2. Launch Blasphemous from the Ports menu. PortMaster's patcher shows the setup's progress: it finds
   (or unpacks) the game, unpacks Unity's player, converts the game for the handheld's GPU and
   packs it for the player (about an hour and a half on an RG353V). If it is interrupted, launch again: it continues
   where it stopped. The log is `ports/blasphemous/patchlog.txt`.
3. When it is done the game starts. The setup uses up the game's folder in `gamedata/` (its files
   are moved into the converted game), and deletes the archives or installers you put there once
   the game is built (`keep_installers=1` in `ports/blasphemous/setup.txt` keeps them).

Saves and settings: `ports/blasphemous/data/`. PortMaster's exit hotkey quits. The game's options
(pointer mode, keys, ...) are in `ports/blasphemous/port.env`; `log.txt` is the last run's log.

## Controls

The game reads the handheld's pad as a gamepad and keeps its own gamepad controls.

| Button | Action |
|--|--|
| Select + Start | Quit |

## Licences

The port's code is MIT (`licenses/`). The setup's tools and files are removed when the setup is
done (to set the game up again, install the port again first); their licences are in `licenses/`
too. Unity is a trademark of Unity Technologies; this port is not affiliated with Unity
Technologies or the game's makers.
