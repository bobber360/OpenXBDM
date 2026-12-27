# Changelog

Changes of this fork, compared to [rovyn-win/OpenXBDM](https://github.com/rovyn-win/OpenXBDM) of 20 December 2026.

## v1.1 - 2026-12-27

Only OpenXBDM Monitor changed. `xbdm.xex` is the same as in v1.0.1, there is no need to replace it.

- **Phone page:** the Monitor in your phone's browser, with load, threads, temperatures, graph, modules, FPS log, patches, screenshots, back to dashboard and cold restart. Off by default, protected with a PIN, only for your home network. It comes from the PC, the console has nothing more to run.
- **Patches page**, if XPatch360 is on the console: turns patches on and off for your installed games, with descriptions and a warning for the ones that conflict. Every file is copied to the PC before it is changed, and checked after.
- **Settings of XPatch360:** notifications, log, log size, early patching, debug mode, code dump of the next game.
- The graph is on the Console info page now: click its title to change between the gauges and the graph. The lines can be turned on and off, and memory is a new one.
- If the connection is lost, the program says so in plain words instead of a long Windows error.

Known limits:
- Tested on one console, one PC and an iPhone 17. Not tried on a real Android phone.
- The list of installed games needs Aurora's FTP server with its usual login, and Windows 10 or later. Without them it can be older, or have deleted games in it.
- The game stops for 1-3 seconds when you take a screenshot.

## v1.0.1 - 2026-12-25

- FPS log on the new Extras page: average, 1% low and maximum every 20 seconds, with the load of the GPU and the busiest CPU thread, for any game, with a graph, your own note for the lines, copy and save as CSV. New command for this: `frames`. Nothing in the game is hooked.
- The monitor shows the game's own name, also for games that aren't extracted (it showed `Package_...`). New command for this: `titleinfo`.
- The monitor shows its version number.
- The picture size is the drawn size, not the one rounded up to 32 pixels, and screenshots no longer have a strip of garbage on the right in such cases.

## v1.0 - 2026-12-24

**Plugin (`xbdm.xex`)**
- Load on hardware thread 2 down from about 90% to 1-5% in Aurora, and about 10% in GTA IV while the Modules page is open. Copying and listing still run at full speed.
- New commands: `perfinfo` (load of the six hardware threads and the GPU, memory, temperatures, picture size), `perfthreads` (load by thread) and `dashboard` (back to the Default of `launch.ini`).
- Boot guard: after two boots in a row that ended within a minute, XBDM stays off for one boot.
- Errors go to `Hdd:\xbdm.log` instead of stopping the whole console. This includes a network port that can't be opened, and a PC program asking for the `F:` or `SMB:` drive.
- `modules` skips a module that is just being loaded or unloaded. Reading it could crash the console while a game started.
- `screenshot` really gives up after 5 seconds if the GPU doesn't stop.
- Not compatible with JRPC2: code, variables and tables are not at the addresses of the 2012 build.

**OpenXBDM Monitor (Windows)**
- Console info, CPU/GPU graph, threads and modules with their CPU load, screenshots (PNG or clipboard), back to dashboard, cold restart.
- Finds the console by itself, also over a direct cable. English and Hungarian.
