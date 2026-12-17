# Changelog

## v1.0.1 (2026-12-17)
- No PC-only settings: the Video page's Window Mode and Resolution rows are gone (the handheld's screen is one size,
  always full screen); FPS Counter and Rendering effects remain, the d-pad loops over them.

## v1.0.0 (2026-12-17)
- First release: Blasphemous (Linux version) on the RG353V (ArkOS 2.0, PortMaster 2026.11), set up on the handheld
  from the player's own copy on Unity's 64-bit Android player (portmaster-unity's ua_host).
- 4:3 picture filling the screen: the world, the HUD and the menus (inventory, map, options, dialogs).
- A steady 60 fps in play: clock profile, garbage collection in room changes, display-paced motion.
- Cheats menu, from a Cheats row in the pause menu's options: God mode, Endless Fervour, refill, teleport to any Prie
  Dieu, open every Prie Dieu, kill all enemies, max Tears, all skills, all items.
- The options screens centred; the Prie Dieu's teleport map on black.
- FPS counter in Settings > Video (the VSync entry), off by default; Select + Start quits.
- Sound: the setup's FMOD conversion fixed (the Vorbis setup headers joined from FMOD's two parts and checked by CRC32).
