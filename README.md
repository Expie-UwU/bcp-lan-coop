# Bridge Constructor Portal — LAN Co-op Mod (v1.8.1)

A BepInEx 6 (Mono) 2-player real-time LAN / VPN co-op mod for **Bridge Constructor Portal**, enabling shared bridge building, live friend cursors & build previews, world pings, campaign progression mirroring, synchronized simulation/drive/pause states, and quality-of-life building tools.

## Features

- **Real-time 2-player LAN Co-op** (Protocol v6, wire-compatible with `v1.8.0`; works over LAN, Radmin VPN, ZeroTier, Hamachi, or port forwarding on TCP port `27055` by default):
  - **Multi-NIC LAN Auto-Discovery**: Automatically discovers local LAN hosts across subnets in the `F8` menu for one-click joining (with self-beacon filtering).
  - **Per-IP Copy, F8 Click-Through Protection & Live RTT Diagnostics**: Individual **Copy** buttons for each detected LAN/VPN adapter IP, scroll-safe 720p layout, full click-through blocking to the bridge editor, and live RTT/sync diagnostics in `F8`.
  - **Client Auto-Reconnect & Rejoin Recovery**: Automatically retries connecting after unexpected drops (`AutoReconnect`), plus a **Rejoin Host Level** button in `F8` if the Client manually exited to the menu.
- **Host Progress Mirroring & Save Protection**:
  - Levels and packages unlocked on the Host are mirrored for the Client.
  - Client's local campaign profile is protected by default (`SaveClientProgress = false`), with an optional toggle in the `F8` menu.
- **Live Bridge, Portal & Pause Sync**:
  - Incremental bridge link deltas (`BridgeDelta`) with improved simultaneous build sync & self-healing reconciliation, full snapshots (`BridgeSnapshot`), editor/portal objects (`EditorObjectsSnapshot`), and Build / Simulate / Drive / Pause & Unpause state transitions.
  - Automatic resync on reconnect or level transitions, plus a manual **Sync Bridge Now** button.
- **Live Friend Cursor, World Pings, Camera Jump & Build Preview**:
  - Smoothly interpolated friend cursor with player nameplate, off-screen partner edge arrow, live ghost preview of beams/cables they are placing, and brief visual highlight flashes on beams added/removed by your partner.
  - **World Ping (`MMB` / Middle-Click) & Jump-to-Partner Camera (`G`)**: Quick middle-click (drag still pans the camera) to drop a visible timed ping ring at your cursor (`PingKey = Mouse2`), jump the camera straight to your partner or latest ping (`JumpToPartnerKey`), and hear subtle toggleable procedural audio cues on ping, connect, and disconnect (`CoopAudioCues`).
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

## Controls & Hotkeys

| Key / Action | Effect |
| --- | --- |
| `F8` | Show / hide the LAN Co-op overlay (`ToggleOverlayKey`) |
| `1` / `2` / `3` | Switch material in Build mode: **Construction (Steel)** / **Road (Steel)** / **Cable** |
| `Ctrl + Click` | Auto-build nearest non-crossing dashed struts when placing Steel beams |
| `[` / `]` | Step simulation speed down / up (`1x / 2x / 3x / 5x`), synced over LAN |
| `MMB` (Middle-Click) | Quick click drops a World Ping at cursor; hold & drag still pans the camera (`PingKey`) |
| `G` | Smoothly jump camera to your partner or latest remote ping (`JumpToPartnerKey`) |

## Building from Source

Requires Windows (.NET Framework 4.x `csc.exe`) and a local installation of **Bridge Constructor Portal** with BepInEx 6 Mono installed in the game directory.

```powershell
# Compile BcpLanCoop.dll into bin/
.\build.ps1

# Run automated protocol, transport & discovery tests
.\build.ps1 -Test

# Or specify custom game path and build a distributable release zip in dist/
.\build.ps1 -GameDir "D:\SteamLibrary\steamapps\common\Bridge Constructor Portal" -Package
```

## Project Structure

- `src/Plugin.cs` — BepInEx plugin entry point and configuration bindings.
- `src/CoopSession.cs` — Co-op session state machine, bridge/state/pause sync, auto-reconnect, IMGUI overlay, cursor & ping rendering, procedural audio cues, and smart auto-strut logic.
- `src/Patches/CoopPatches.cs` — Harmony patches for level/profile/bridge/pause/input hooks (including F8 click-through blocking).
- `src/Net/LanTransport.cs` — Non-blocking TCP host/client transport with monotonic heartbeat/RTT, coalesced receive slots, zombie-peer eviction, and main-thread dispatch queue.
- `src/Net/LanDiscovery.cs` — UDP `27056` multi-NIC LAN host beacon and discovery listener with self-beacon filtering.
- `src/Net/PacketCodec.cs` — Binary Protocol v6 packet serialization and bounds validation.
- `src/CursorDecoder.cs` — Decoder for `PNG`, `JPG`, `ICO`, `CUR`, and animated RIFF `ANI` cursors.
- `src/SpeedControlHud.cs` — In-game Unity UI simulation speed selector attached next to Pause.
- `tests/BcpLanCoop.Tests.cs` — Headless automated tests for codec, transport, discovery, hash, and geometry helpers (`build.ps1 -Test`).
