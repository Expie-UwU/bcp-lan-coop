=====================================================================
  Bridge Constructor Portal - LAN Co-op Mod v1.8.1 (BepInEx 6 Mono)
=====================================================================

Install:
1. Extract the contents of this archive into the game folder:
   ...\SteamLibrary\steamapps\common\Bridge Constructor Portal\
   (alongside Bridge_Constructor_Portal.exe)

2. Launch the game. Press F8 at any time to open the LAN Co-op menu
   (drag the top title bar of the window to move it).

How to play via LAN / Radmin VPN / ZeroTier:
- Host: enter Nick, leave Port 27055 (default), click "Host LAN".
  Share your displayed LAN/VPN IP with your friend (each IP has its
  own "Copy" button), or let friends on the same LAN join via
  automatic LAN discovery.
- Friend (Client): click a discovered LAN host, or enter the Host's
  IP and port 27055 and click "Join".
  - Auto-reconnect retries automatically after brief drops (configurable).
  - Protocol v6 (wire-compatible with v1.8.0).
  - Progress and levels opened by Host mirror automatically on Client.
  - If the Client manually exits to the menu, use "Rejoin Host Level"
    in F8 to jump right back into the Host's current chamber.
  - By default Client's local campaign save is protected
    (toggle "Save progress to my local profile" in F8 if desired).
  - Portal / Test / Drive / Pause & Unpause states, simulation speed
    (1x/2x/3x/5x), bridge parts, live cursor & preview links sync
    in real time.

Controls & Features (v1.8.1):
- Hotkeys 1 / 2 / 3 in Build mode:
    1 = Construction (Steel without road)
    2 = Road (Steel with deck/track)
    3 = Cable
  (Does not block Tab, Ctrl, Esc, Space, or text fields.)
- Speed Hotkeys [ / ]:
    Step simulation speed down/up (1x / 2x / 3x / 5x), synced over LAN.
- World Ping (Middle-Click / MMB, configurable) & Jump-to-Partner Camera (G, configurable):
    Click Middle Mouse Button (drag still pans camera) to drop a timed
    ping ring at your cursor (with subtle procedural audio cues on
    ping/connect/disconnect, toggleable).
    Press G to pan the camera directly to your partner or latest ping;
    an off-screen edge arrow points toward your partner's cursor/pings.
- Partner Beam Highlight Flash:
    Beams added or removed by your partner briefly flash in their role
    color (or red for deletions) so simultaneous edits are easy to spot.
- Compact Co-op Status HUD, Toasts & F8 Menu Polish:
    Shows connection status, partner events, and forced Steel mode
    when F8 is closed; F8 blocks click-through to the bridge editor,
    supports scrolling on 720p screens, multi-NIC LAN auto-discovery,
    and live RTT diagnostics.
- Ctrl + Click when placing Steel beams:
    Automatically builds nearest non-crossing dashed struts in range.
- Custom Cursor:
    Place cursor.ani / cursor.cur / cursor.png in BepInEx\plugins\
    (or plugins\cursors\), cycle presets in F8 with live hotspot
    preview, or load any PNG/JPG/CUR/ICO/ANI path and share it with
    your friend. Sizes: 24 / 32 / 48 px, optional "Center click".
- Simulation Speed HUD button next to Pause (1x / 2x / 3x / 5x), synced over LAN.
- Alt+Tab does not auto-pause the game (configurable in F8 / BepInEx config).
