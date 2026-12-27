<h1 align="center"><strong>OpenXBDM + OpenXBDM Monitor</strong></h1>

XBDM (Xbox Debug Monitor) for RGH / JTAG Xbox 360 consoles, with a Windows program that shows what the console is doing: load of every CPU thread and the GPU, memory, temperatures, and which game or plugin uses the CPU. It can also show all this on your phone, and switch the patches of [XPatch360](https://github.com/bobber360/XPatch360).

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

**Updating from v1.0.1:** only replace `OpenXBDM-Monitor.exe`. `xbdm.xex` hasn't changed since v1.0.1.

Windows may show "Windows protected your PC", because the program isn't signed: **More info > Run anyway**. If you'd rather not, build it yourself, see below.

XBDM has no password: anyone on your network can read and write the console's files and memory. Never open port 730 on your router, nor 8360, the port of the phone page.

Tested on a Corona Slim with RGH, dashboard 17559 and Aurora, and the phone page on an iPhone 17.

## OpenXBDM Monitor

- **Console info:** running program, real picture size before it is scaled to the TV, CPU, GPU, memory, the six CPU threads, temperatures
- **Graph:** CPU, GPU and memory in about the last 5 minutes; click the title of the Console info page to change between the gauges and the graph
- **Threads, Modules:** with their CPU load; click a header to sort. 100% is one hardware thread. What a plugin does in a hook, on the game's thread, counts as the game's.
- **Screenshot:** save as PNG or copy
- **Extras:** FPS log with the average, 1% low and maximum (the best second) of every 20 seconds, with the load of the GPU and the busiest CPU thread to see what holds the game back, a graph, and your own note for the lines to compare settings; copy or save as CSV
- **Patches:** the patches and settings of XPatch360, see below
- **Phone:** the same in your phone's browser, see below
- **Back to dashboard** (the Default of `launch.ini`) and **Cold restart**
- English and Hungarian

The console only measures while the program is connected.

### Phone page

| Console | FPS | Patches | Picture |
|---|---|---|---|
| ![Console page on a phone](images/phone-console.png) | ![FPS log on a phone](images/phone-fps.png) | ![Patches on a phone](images/phone-patches.png) | ![Screenshot on a phone](images/phone-picture.png) |

Your phone gets a web page from the PC, there is nothing to install on it. Having it open is no extra load for the console, the page shows what the Monitor already knows (only measuring the modules, taking pictures and reading patches ask the console for more). So the PC must be on with the Monitor running and connected.

1. Click **Phone: off** at the bottom left, then **Start the phone page**. If the Windows firewall asks, allow it on private networks.
2. Open the address it shows in the phone's browser, for example `http://192.168.1.20:8360`. The phone must be on the same network as the PC; the console can stay on a direct cable.
3. Type in the 6-digit PIN that is on the same page. Every PC has its own, and the phone remembers it.

For an icon on iPhone: in Safari, **Share > Add to Home Screen**, and leave **Open as Web App** turned on. Then it opens full screen, like an app; without it you only get a bookmark that opens in Safari. On Android it hasn't been tried on a real phone; Chrome's **Add to Home screen** should give an icon too, but it may open as a normal tab.

- **Console:** load, memory, CPU threads, temperatures, graph, load of the modules, back to dashboard, cold restart
- **FPS:** starts and stops the same FPS log as on the PC; it goes on when you close the phone
- **Patches:** the same as on the PC
- **Picture:** takes a screenshot; hold your finger on it to save it. The game stops for 1-3 seconds while the picture is sent, also when you take it on the PC.

> [!WARNING]
> **Only for your home network.** The page is off until you start it. The connection isn't encrypted, and whoever has the PIN can restart the console and change patches. Never open port 8360 to the internet, and don't use it on public Wi-Fi.

### Patches (XPatch360)

![Patches](images/patches.png)

This page only appears if [XPatch360](https://github.com/bobber360/XPatch360) is on the console, more exactly if `Hdd:\Patches\XPatch360\XPatch360.ini` exists. XPatch360 makes it when it first starts.

- Lists your installed games that have patch files, with region and title update (TU0 is the base game), the running game first. The search box finds every other patch file too.
- Turns patches on and off, shows their descriptions, and marks the ones that write the same place. **It takes effect the next time the game starts.**
- Settings of XPatch360: notifications, log and its size, early patching, debug mode, dumping the code of the next game.

**The list of installed games** comes from Aurora's own database, over Aurora's FTP server, so turn on FTP in Aurora. It works with the usual logins (`xboxftp` / `xboxftp` and `xbox` / `xbox`) and needs Windows 10 or later. While a game runs, or FTP is off, you see the list saved last time. After adding a game, press **Refresh** while Aurora is running. Without any list it shows the games from Aurora's cover folders, where deleted games may be left too.

**What it writes on the console:** only the `is_enabled` lines of patch files, the values in `XPatch360.ini`, and the dump request (`XPatch360.dump`). Before every change it keeps the file as it was in `%APPDATA%\OpenXBDM-Monitor-backup` on the PC (only the last one of each file), then reads the new one back from the console, and restores the old one if they differ. If the connection is lost while saving, it tells you where the copy is.

### Files on the PC

All in `%APPDATA%`; delete them to start clean.

| File | What it is |
|---|---|
| `OpenXBDM-Monitor.txt` | language, console address, phone page on or off, PIN, lines of the graph |
| `OpenXBDM-Monitor-games.txt` | the last list of installed games |
| `OpenXBDM-Monitor-backup` | copies of the changed patch and settings files |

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
