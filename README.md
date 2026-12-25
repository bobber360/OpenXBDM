<h1 align="center"><strong>OpenXBDM + OpenXBDM Monitor</strong></h1>

XBDM (Xbox Debug Monitor) for RGH / JTAG Xbox 360 consoles, with a Windows program that shows what the console is doing: load of every CPU thread and the GPU, memory, temperatures, and which game or plugin uses the CPU.

A replacement for `xbdm.xex`. Xbox 360 Neighborhood works with it.

![Console info](images/console-info.png)

![FPS log](images/extras.png)

| Threads | Modules |
|---|---|
| ![Threads](images/threads.png) | ![Modules](images/modules.png) |

> [!WARNING]
> **Not for JRPC2.** This fork's code, variables and tables are not where they are in the 2012 build of XBDM, and JRPC2 (like other plugins that patch XBDM at fixed addresses) expects them there. If you use one, take the [original OpenXBDM](https://github.com/rovyn-win/OpenXBDM). Xbox 360 Neighborhood works.

## Install

Download `xbdm.xex` and `OpenXBDM-Monitor.exe` from [Releases](../../releases).

1. Copy `xbdm.xex` to a USB stick first, not to the hard disk. If anything goes wrong, pull the stick out and the console boots without it.
2. In DashLaunch's `launch.ini`, point the plugin line to it, for example `plugin1 = Usb:\xbdm.xex`. If an `xbdm.xex` is already loaded, change that line, don't add a second one.
3. Restart the console. If it is stable for a few days, move the file to the hard disk.
4. Start `OpenXBDM-Monitor.exe` on the PC and press **Connect**. It finds the console on the network, also over a direct cable. Otherwise type in its IP address.

Windows may show "Windows protected your PC", because the program isn't signed: **More info > Run anyway**. If you'd rather not, build it yourself, see below.

XBDM has no password: anyone on your network can read and write the console's files and memory. Never open port 730 on your router.

Tested on a Corona Slim with RGH, dashboard 17559 and Aurora.

## OpenXBDM Monitor

- **Console info:** running program, real picture size before it is scaled to the TV, CPU, GPU, memory, the six CPU threads, temperatures
- **Graph:** CPU and GPU in about the last 5 minutes
- **Threads, Modules:** with their CPU load; click a header to sort. 100% is one hardware thread. What a plugin does in a hook, on the game's thread, counts as the game's.
- **Screenshot:** save as PNG or copy
- **Extras:** FPS log with the average, 1% low and maximum (the best second) of every 20 seconds, with the load of the GPU and the busiest CPU thread to see what holds the game back, a graph, and your own note for the lines to compare settings; copy or save as CSV
- **Back to dashboard** (the Default of `launch.ini`) and **Cold restart**
- English and Hungarian

The console only measures while the program is connected.

## Changes to the plugin

Compared to [rovyn-win/OpenXBDM](https://github.com/rovyn-win/OpenXBDM):

- The server thread rests while it has nothing to send. It kept hardware thread 2 about 90% busy all the time; now it is about 1-5% in Aurora, and about 10% in GTA IV with the Modules page open. Listing and copying still run at full speed.
- Errors no longer stop the whole console: XBDM gives up alone and writes the reason to `Hdd:\xbdm.log`.
- **Boot guard:** if the console doesn't stay up for a minute twice in a row, XBDM doesn't even try to start at the next boot, and writes this to `Hdd:\xbdm.log`. At the boot after that it tries again. Restarting the console yourself within a minute counts too. (`Hdd:\xbdm.boot` holds the count; without a hard disk there is no guard and no log.)
- Listing the modules while a game starts could crash the console. Fixed.
- `screenshot` really gives up after 5 seconds if the GPU doesn't stop.

New commands, for your own tools (text over TCP port 730):

| Command | Answer |
|---|---|
| `perfinfo` | load of the six hardware threads and the GPU in percent, memory in KB, temperatures in tenths of a degree, picture size |
| `perfthreads` | `id samples` lines: the threads that ran since the last request; id 0 is the number of all samples |
| `frames` | how long the frames since the last request were on the screen, in ms, as hex numbers |
| `titleinfo` | title ID, and the address and size of the game's own data (XDBF: name, achievements) |
| `dashboard` | leaves the game for the Default of `launch.ini` |

## Build

- **Plugin:** Visual Studio 2010 and the Xbox 360 SDK (neither is included). Open `xbdm.sln` and build **Release_LTCG | Xbox 360**. Don't use Debug, it stops a retail console on purpose.
- **Monitor:** run `monitor/build.bat`. It uses the compiler that comes with Windows.

## Credits

- Nathan LeRoux: original XBDM source
- [rovyn-win](https://github.com/rovyn-win/OpenXBDM): OpenXBDM
- bobber360 & Claude: this fork and OpenXBDM Monitor

Licensed under the [MIT License](LICENSE).
