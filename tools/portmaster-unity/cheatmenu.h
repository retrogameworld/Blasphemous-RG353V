#pragma once
// UA_CHEATS=<file>: a cheats menu over the game that runs its own commands through Mono (cheatmenu.c)
void cheat_init(int width, int height);   // input_init: reads the file
int  cheat_active(void);                  // the menu is open and has the pad
int  cheat_key(int keycode, int down);    // a pad button (Android keycode): 1 if the menu took it
void cheat_axes(int slot, float *v);      // a pad's axes (input.c's order): the menu's d-pad; centred for the game while open
int  cheat_tick(void);                    // UI thread, every poll: held d-pad repeats
void cheat_frame(void);                   // UnityMain, every frame: the game's flags, the commands
void cheat_draw(void);                    // render thread, right before the swap
