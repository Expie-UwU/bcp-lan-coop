=====================================================================
  Bridge Constructor Portal - LAN Co-op Mod v1.7.3 (BepInEx 6 Mono)
=====================================================================

Install:
1. Extract the contents of this archive into the game folder:
   ...\SteamLibrary\steamapps\common\Bridge Constructor Portal\
   (alongside Bridge_Constructor_Portal.exe)

2. Launch the game. Press F8 at any time to open the LAN Co-op menu
   (drag the top title bar of the window to move it).

How to play via LAN / Radmin VPN / ZeroTier:
- Host: enter Nick, leave Port 27055 (default), click "Host LAN".
  Share your displayed LAN/VPN IP with your friend (use "Copy" button).
- Friend (Client): enter the Host's IP and port 27055, click "Join".
  - Progress and levels opened by Host mirror automatically on Client.
  - By default Client's local campaign save is protected
    (toggle "Save progress to my local profile" in F8 if desired).
  - Portal / Test / Drive modes, simulation speed (1x/2x/3x/5x),
    bridge parts, live cursor & preview links sync in real time.

Controls & Features (v1.7.3):
- Hotkeys 1 / 2 / 3 in Build mode:
    1 = Construction (Steel without road)
    2 = Road (Steel with deck/track)
    3 = Cable
  (Does not block Tab, Ctrl, Esc, Space, or text fields.)
- Ctrl + Click when placing Steel beams:
    Automatically builds nearest non-crossing dashed struts in range.
- Custom Cursor:
    Place cursor.ani / cursor.cur / cursor.png in BepInEx\plugins\, or
    load any PNG/JPG/CUR/ICO/ANI path in F8 and share it with your friend.
    Sizes: 24 / 32 / 48 px, optional "Center click" toggle.
- Simulation Speed HUD button next to Pause (1x / 2x / 3x / 5x), synced over LAN.
- Alt+Tab does not auto-pause the game (configurable in BepInEx config).
