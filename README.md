# Bridge Constructor Portal — LAN Co-op Mod (v1.8.0)

A BepInEx 6 (Mono) 2-player real-time LAN / VPN co-op mod for **Bridge Constructor Portal**, enabling shared bridge building, live friend cursors & build previews, world pings, campaign progression mirroring, synchronized simulation/drive/pause states, and quality-of-life building tools.

## Features

- **Real-time 2-player LAN Co-op** (works over LAN, Radmin VPN, ZeroTier, Hamachi, or port forwarding on TCP port `27055` by default):
  - **LAN Auto-Discovery**: Automatically discovers local LAN hosts in the `F8` menu for one-click joining.
  - **Per-IP Copy & Live RTT Diagnostics**: Individual **Copy** buttons for each detected LAN/VPN adapter IP, plus live RTT/sync diagnostics in `F8`.
  - **Client Auto-Reconnect**: Automatically retries connecting after unexpected drops (configurable via `AutoReconnect`).
- **Host Progress Mirroring & Save Protection**:
  - Levels and packages unlocked on the Host are mirrored for the Client.
  - Client's local campaign profile is protected by default (`SaveClientProgress = false`), with an optional toggle in the `F8` menu.
- **Live Bridge, Portal & Pause Sync**:
  - Incremental bridge link deltas (`BridgeDelta`), full snapshots (`BridgeSnapshot`), editor/portal objects (`EditorObjectsSnapshot`), and Build / Simulate / Drive / Pause & Unpause state transitions.
  - Automatic resync on reconnect or level transitions, plus a manual **Sync Bridge Now** button.
- **Live Friend Cursor, World Pings & Build Preview**:
  - Smoothly interpolated friend cursor with player nameplate, off-screen partner edge arrow, and live ghost preview of beams/cables they are placing.
  - **World Ping (`P`)**: Drops a visible timed ping ring at your cursor position for your partner (rebindable via `PingKey`).
  - **Compact Co-op Status HUD & Toasts**: Persistent minimal status pill and event toasts when the `F8` menu is closed (toggleable via `ShowCoopHud`).
  - Custom cursor support (`PNG`, `JPG`, `CUR`, `ICO`, and animated `ANI` cursors) with hotspot detection, in-menu preset cycler & live hotspot preview, `24`/`32`/`48 px` sizing, and automatic network sync to your friend.
- **Simulation Speed HUD & Hotkeys**:
  - In-game `1x / 2x / 3x / 5x` speed selector next to the Pause button and `[` / `]` keyboard hotkeys, synchronized across both players.
- **Building QoL**:
  - `1` / `2` / `3` hotkeys in Build mode for **Construction (Steel)** / **Road (Steel)** / **Cable**.
  - `Ctrl + Click` when placing Steel beams auto-builds nearest non-crossing dashed struts in range.
  - Optional background running (`DisablePauseOnAltTab = true`).

## Installation (Players)

1. Download the latest `BCP_LAN_Coop_Mod_v*.zip` archive from [Releases](../../releases).
2. Extract the archive contents directly into your game folder (alongside `Bridge_Constructor_Portal.exe`):
   ```text
   ...\SteamLibrary\steamapps\common\Bridge Constructor Portal\
   ```
3. Launch the game and press **`F8`** at any time to open/hide the LAN Co-op overlay.

## How to Play

1. **Host**: Enter your Nick, keep Port `27055` (or pick another), and click **Host LAN**. Friends on the same LAN will see you via auto-discovery, or use the per-IP **Copy** button to share your LAN/VPN IP.
2. **Client**: Click a discovered LAN host, or enter the Host's IP and Port `27055`, then click **Join**.
3. The Client automatically follows the Host into levels and returns to the menu with the Host.

## Building from Source

Requires Windows (.NET Framework 4.x `csc.exe`) and a local installation of **Bridge Constructor Portal** with BepInEx 6 Mono installed in the game directory.

```powershell
# Compile BcpLanCoop.dll into bin/
.\build.ps1

# Or specify custom game path and build a distributable release zip in dist/
.\build.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Bridge Constructor Portal" -Package
```

## Project Structure

- `src/Plugin.cs` — BepInEx plugin entry point and configuration bindings.
- `src/CoopSession.cs` — Co-op session state machine, bridge/state sync, IMGUI overlay, cursor rendering, and smart auto-strut logic.
- `src/Patches/CoopPatches.cs` — Harmony patches for level/profile/bridge/input hooks.
- `src/Net/LanTransport.cs` — Non-blocking TCP host/client transport with main-thread dispatch queue.
- `src/Net/PacketCodec.cs` — Binary packet serialization and validation.
- `src/CursorDecoder.cs` — Decoder for `PNG`, `JPG`, `ICO`, `CUR`, and animated RIFF `ANI` cursors.
- `src/SpeedControlHud.cs` — In-game Unity UI simulation speed selector attached next to Pause.
