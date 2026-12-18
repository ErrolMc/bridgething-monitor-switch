# monitor-switch

A Car Thing app for [BridgeThing](https://bridgething.com) that turns one of your PC's monitors off or back on **in Windows** with one tap. "Off" is the same as Settings → Display → "Disconnect this display": Windows stops using the monitor, and every window moves to your other screen.

It's built for a monitor shared between two computers. Here, that's a Dell Alienware AW2721D on the PC's DisplayPort and a laptop dock's HDMI 1.

**Input switching on the monitor itself is still manual.** The AW2721D rejects the DDC/CI input command (VCP 0x60) and has no Auto Select, so you still switch inputs with the monitor's own buttons. This app handles the Windows half:

- **Laptop:** tap Laptop. The Alienware turns off in Windows and your windows move to the LG. Then switch the monitor to HDMI 1.
- **PC:** switch the monitor to DisplayPort, then tap PC. The Alienware comes back on in Windows, as the main display in its old position.

It has two halves that do the same thing:

- **The Car Thing app** (`src/`, `extension/`), a BridgeThing webapp with a desktop extension.
- **A Windows tray app** (`tray/`), for when the Car Thing isn't there: it's unplugged, the BridgeThing desktop app isn't running, or you've just restarted Windows. See [Tray app](#tray-app).

## The screen

- Two big buttons, **PC** (the monitor on in Windows) and **Laptop** (off in Windows). The highlighted one is what Windows reports right now, not the last button pressed.
- A card for each monitor: name, on or off, main display, resolution.
- The last action's result, or any problem, in plain words.
- **Restore all screens**, at the bottom right, applies Windows' own "Extend" layout, the same as Win+P → Extend. Use it if a screen is ever left off.
- If the PC half isn't running, the screen says "Open BridgeThing on your PC to control the monitor" instead of showing buttons.

| Control | What it does |
| --- | --- |
| Press the wheel | Switches: PC → Laptop, or Laptop → PC |
| Preset 1 | PC (monitor on) |
| Preset 2 | Laptop (monitor off) |
| Tap a button | Does what it says |

## Tray app

`tray/MonitorSwitchTray.exe` is a small tray icon with the same switch. It doesn't need the Car Thing or the BridgeThing desktop app. It's built from [`tray/Tray.cs`](tray/Tray.cs) plus the same [`extension/DisplayHost.cs`](extension/DisplayHost.cs) the extension uses, so both share one copy of the display code.

- **The icon** is a blue monitor when the Alienware is on (PC), grey with a slash when it's off in Windows (Laptop), and amber if it can't read the monitors. Hover over it for the state.
- **The menu** (left or right click): PC, Laptop, Restore all screens, "Put Laptop mode back at login", Edit settings, and Exit. Nothing switches until you pick a menu item.
- **It remembers the last mode** in `%APPDATA%\monitor-switch\tray.ini`. It follows the real state, whoever changed it: the tray menu, the Car Thing, or Windows Settings.
- **At login**, if the last mode was Laptop and Windows has turned the Alienware back on, it turns it off again and shows a notification. It keeps checking for up to 90 seconds after it starts, while Windows brings the monitors up.

**Heads-up:** at login it can't tell which input the monitor is showing. If you left it in Laptop mode, then switch the monitor to DisplayPort before you start the PC, the tray app still turns it off. Choose **PC** from the tray menu to turn it back on, or untick "Put Laptop mode back at login".

`tray.ini` has three settings: `monitor` (default `AW2721D`, the same matching as the Car Thing setting), `mode` (written by the tray app), and `restoreAtLogin` (`true` or `false`). Edit settings opens it in Notepad; the tray app picks up the changes within 2 seconds.

The Car Thing and the tray app each remember the layout from before *their own* "off". If one turns the monitor off and the other turns it on, "on" uses Windows' Extend layout instead, which puts the same two-screen layout back.

### Install the tray app

```powershell
powershell -NoProfile -File tray\build.ps1     # builds tray\bin\MonitorSwitchTray.exe
powershell -NoProfile -File tray\startup.ps1   # adds a shortcut to your Startup folder
Start-Process tray\bin\MonitorSwitchTray.exe   # start it now
```

`build.ps1` uses the C# compiler that ships with Windows' .NET Framework 4, so there's nothing to install. `startup.ps1 -Remove` takes the shortcut away. The shortcut points at `tray\bin`, so rebuild in place rather than moving the folder.

From a script, the exe also does one thing and exits: `MonitorSwitchTray.exe status | pc | laptop | restore`. Because that's a separate process, `pc` always uses Windows' Extend layout.

The tray app opens no network connections and changes nothing in the registry. The only file it writes is `tray.ini`, and the only process it starts is Notepad, for Edit settings.

## Car Thing settings

**Monitor name** (default `AW2721D`) is part of the name Windows shows for the monitor to switch, in Settings → Display → Advanced display. Matching ignores case. Change it in this app's settings in the BridgeThing desktop app.

## Install the Car Thing app

1. Build the zip:
   ```bash
   bun install
   bun run build
   bun run share
   ```
   This writes `monitor-switch-0.1.0.zip`.
2. If you pushed the app to the Car Thing with `bun run push` or the dev loop, uninstall that copy first in the desktop app (Apps → monitor-switch → uninstall).
3. In the BridgeThing desktop app, open the Store, choose **install from a file**, and pick the zip.
4. Accept the `run:powershell.exe` permission.
5. Open monitor-switch on the Car Thing.

`bun run push` alone installs only the Car Thing screen. Nothing runs the PC half once the dev server stops, so use the desktop app for a lasting install.

## Permissions

The extension asks for one permission, `run:powershell.exe`. Anything that can run PowerShell can do whatever your Windows account can, so check what it runs before you install it.

It runs one command, which you can see in Task Manager (Details tab, add the Command line column):

```
powershell.exe -NoProfile -NonInteractive -Command "$ProgressPreference = 'SilentlyContinue'; $ErrorActionPreference = 'Stop'; Add-Type -Path '<install folder>\extension\DisplayHost.cs'; [MonitorSwitch.Host]::Run()"
```

That compiles [`extension/DisplayHost.cs`](extension/DisplayHost.cs), which ships in the zip as a plain file, and runs it. Nothing is encoded or downloaded, and the execution policy isn't bypassed.

`DisplayHost.cs` uses the Windows display configuration API (`QueryDisplayConfig` and `SetDisplayConfig`) to list monitors and to turn one off or on. It opens no network connections, writes no files, changes nothing in the registry and starts no processes.

## How it works

- `extension/` is a Deno program the desktop app runs on your PC. It keeps one `powershell.exe` alive with `DisplayHost.cs` compiled (about half a second, once), and sends it one-line commands: `status`, `off <name>`, `on` and `extend`. Each gets one JSON line back.
- While the app is open on a Car Thing, the extension asks for `status` every 2 seconds and after each action, and sends the state to the Car Thing whenever it changes.
- The Car Thing sends `{ "action": "off" | "on" | "toggle" | "extend" }`. The extension runs one action at a time and replies with the result text. It decides success from what Windows reports afterwards.
- **Off** removes the monitor's path from the active layout and keeps everything else. If no remaining screen is at 0,0, it shifts the desktop so one is, which makes it the main display. It refuses to turn off the only active display. It never saves to Windows' display database, so Windows' remembered "Extend" layout stays the normal two-screen one.
- **On** re-applies the exact layout from before "off". If there isn't one, it applies Windows' "Extend" layout. That happens after the extension restarts, or if the monitor was turned off some other way, for example in Windows Settings. "On" while the monitor is already on does nothing.
- If Windows can't see the monitor (it's showing another input), "On" says to switch it to DisplayPort first.
- Windows reports a rotated monitor's size before rotation, so the helper swaps width and height for a portrait monitor.

Keep `DisplayCtl`'s off and on logic in `DisplayHost.cs` as it is. It was tested on this PC, and the details above are deliberate. If you edit the file, keep it to C# 5, which is all `Add-Type` in Windows PowerShell 5.1 compiles (no `$""`, `?.` or `out var`).

### Tested

Tested on 2026-12-18 on Windows 11 with the AW2721D (main, 0,0) and an LG 27GL850 (portrait, 2560,0):

- Laptop from the Car Thing: the Alienware went off and the LG became the main display at 0,0. PC: the Alienware came back as main at 0,0, with the LG at 2560,0.
- Fallback: turn off, restart the extension, then PC. Windows' Extend layout brought the Alienware back as main at 0,0, with the LG at 2560,0.
- Preset 1 while already on, and the screen with no extension attached.
- Tray app: with `mode=laptop` saved, starting it turned the Alienware off by itself. It then followed the monitor back on and saved `mode=pc`. The tray menu clicks themselves haven't been tested yet.

## Development

```bash
bun install
bun run dev          # page in your browser, extension under Deno, both linked to the connected Car Thing
bun run dev:device   # the same, with the page on the Car Thing's screen
bun run typecheck
bun run build        # webapp, settings page and dist/extension/ (desktop.mjs plus DisplayHost.cs)
bun run share        # zips dist/ into monitor-switch-<version>.zip
bun run push         # copies the webapp to the Car Thing, without the extension
```

- If the desktop app also has this app installed, disable its extension there while you develop, or the page hears both copies.
- `vite.config.ts` copies `DisplayHost.cs` next to the extension's bundle. An edit to it takes effect when the extension restarts, so save a file in `extension/`.
- If the Car Thing can't load the dev server's page on port 5173 (for example, the Windows firewall blocks it), `dev:device` ends up showing the build it pushed on its first run. Run `bun run push` after changing `src/`; the extension still runs under the dev loop.

| Path | What's there |
| --- | --- |
| `src/App.tsx` | The screen and the Car Thing controls |
| `src/monitor.ts` | The hook that talks to the extension |
| `extension/main.ts` | Polling, actions, and messages to and from the Car Thing |
| `extension/display.ts` | Starts and talks to the PowerShell helper |
| `extension/DisplayHost.cs` | The display helper |
| `public/` | `manifest.json` and the app icon |
| `tray/Tray.cs` | The Windows tray app |
| `tray/build.ps1` | Builds `tray/bin/MonitorSwitchTray.exe` |
| `tray/startup.ps1` | Adds or removes the Startup folder shortcut |

## Credits

The Inter and Outfit fonts in `src/fonts/` are under the SIL Open Font License.
