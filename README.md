# GCPad

Windows companion app for the **Nintendo Switch Online GameCube controller** over
Bluetooth. Pair once, and after that the controller reconnects by itself, keeps its
calibration, and shows up in Steam automatically as an Xbox 360 pad.

Built because the existing tools forgot the Bluetooth pairing and calibration on
every launch. GCPad's whole design goal is: **set it up once, never think about it again.**

> A C# reimplementation inspired by, and porting the BLE protocol work from,
> [RyanCopley/NSO-GameCube-Controller-Pairing-App](https://github.com/RyanCopley/NSO-GameCube-Controller-Pairing-App).
> Full attribution in [Credits & license](#credits--license).

## Features

- **Remembers the Bluetooth connection.** Pair once — hold SYNC, pick the controller
  in the wizard, done. GCPad saves the controller's Bluetooth address and from then on
  a background scanner reconnects it automatically the moment you wake it. You never
  hold SYNC or re-pair again; just pick up the controller and play.
- **Bluetooth noise filter** — before your first pairing, the wizard offers a baseline
  scan: it lists every Bluetooth device already advertising around you (earbuds, TVs,
  beacons…) and ignores them all with one click. The ignore list is saved, so when you
  then put the controller in SYNC mode it's practically the only thing on the list.
  Nintendo devices are never auto-ignored, and you can re-filter or show ignored
  devices anytime from the wizard.
- **Persistent calibration** — stick sweep + 5-step trigger wizard (base / bump / full),
  saved per controller in `%APPDATA%\GCPad\config.json` and reapplied on every connect.
- **Renameable controllers** — nicknames stored per controller, shown everywhere.
- **Steam-ready** — emulates an Xbox 360 pad via ViGEmBus; rumble passes back through.
- **Up to 4 controllers**, each with its own player LED, nickname, and calibration.
- **Tray app** — close to tray, optional start-with-Windows (launches minimized).
- **In-app updater** — check for and install the latest Windows release from Settings.

## Download

Grab the latest `GCPad-win-x64.zip` from the
[**Releases**](https://github.com/Ceruin/GCPad/releases/latest) page, unzip, and run
`GCPad.exe`. The runtime is bundled — no .NET install needed. (Windows SmartScreen may
warn on the unsigned exe: **More info → Run anyway**.)

After launch, open **Settings → Updates** to check for newer releases and install them
without manually downloading and replacing the app folder.

## Requirements

- Windows 10 19041+ (Windows 11 gets lower-latency Bluetooth automatically)
- [ViGEmBus driver](https://github.com/nefarius/ViGEmBus/releases) (`ViGEmBus_Setup_x64.msi`) — install and reboot
- Bluetooth adapter
- [WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/) — powers the UI (Blazor
  Hybrid). Already installed on virtually every Windows 10/11 machine since Edge ships it; Windows
  will prompt for the small Evergreen installer on the rare PC that's missing it.

## Build

```
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

## Button mapping (Xbox 360 profile)

| GameCube | X360 | | GameCube | X360 |
|---|---|---|---|---|
| A / B / X / Y | A / B / X / Y | | Start | Start |
| Z | RB | | Home | L3 |
| ZL | LB | | Capture | Back |
| L / R (analog) | LT / RT | | C (Chat) | R3 |
| D-pad | D-pad | | GL / GR | *unmapped* |

## Credits & license

GPLv3 — see [LICENSE](LICENSE).

The Switch 2 BLE protocol (handshake, init sequence, report layouts, commands) is
ported from [RyanCopley/NSO-GameCube-Controller-Pairing-App](https://github.com/RyanCopley/NSO-GameCube-Controller-Pairing-App)
(GPLv3), which in turn builds on [BlueRetro](https://github.com/darthcloud/BlueRetro)
by darthcloud and ndeadly's switch2 controller research. Xbox 360 emulation via
[ViGEmBus](https://github.com/nefarius/ViGEmBus) / Nefarius.ViGEm.Client.
