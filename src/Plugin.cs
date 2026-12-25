using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using BepInEx.Unity.Mono;
using HarmonyLib;
using UnityEngine;

namespace BcpLanCoop
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.antigravity.bcplancoop";
        public const string PluginName = "BCP LAN Co-op";
        public const string PluginVersion = "1.8.1";

        public static ManualLogSource Log;

        public static ConfigEntry<string> CfgPlayerName;
        public static ConfigEntry<string> CfgLastHostIp;
        public static ConfigEntry<int> CfgPort;
        public static ConfigEntry<bool> CfgSaveClientProgress;
        public static ConfigEntry<KeyCode> CfgToggleKey;
        public static ConfigEntry<string> CfgCursorIconPath;
        public static ConfigEntry<int> CfgCursorSize;
        public static ConfigEntry<bool> CfgCursorCenterHotspot;
        public static ConfigEntry<bool> CfgMaterialHotkeys;
        public static ConfigEntry<bool> CfgNoPauseOnAltTab;
        public static ConfigEntry<bool> CfgCtrlSmartAutoStrut;
        public static ConfigEntry<bool> CfgShowCoopHud;
        public static ConfigEntry<KeyCode> CfgPingKey;
        public static ConfigEntry<bool> CfgAutoReconnect;
        public static ConfigEntry<bool> CfgLanDiscovery;
        public static ConfigEntry<KeyCode> CfgJumpToPartnerKey;
        public static ConfigEntry<bool> CfgCoopAudioCues;

        private Harmony _harmony;
        private CoopSession _session;

        private void Awake()
        {
            Log = Logger;

            CfgPlayerName = Config.Bind("General", "PlayerName", "Player", "Display name shown on your co-op cursor");
            CfgLastHostIp = Config.Bind("Network", "LastHostIp", "127.0.0.1", "Last host IP address used when joining");
            CfgPort = Config.Bind("Network", "Port", 27055, "TCP port for LAN hosting/joining");
            CfgSaveClientProgress = Config.Bind("Coop", "SaveClientProgress", false, "If false, joining a friend's levels does not overwrite your local campaign save");
            CfgToggleKey = Config.Bind("UI", "ToggleOverlayKey", KeyCode.F8, "Key to show/hide the LAN Co-op window");
            CfgCursorIconPath = Config.Bind("Cursor", "IconPath", string.Empty, "Path to PNG/JPG/CUR/ICO/ANI cursor file (or place cursor.ani / cursor.cur / cursor.png in BepInEx/plugins)");
            CfgCursorSize = Config.Bind("Cursor", "IconSize", 32, "Cursor icon size in pixels (16-64)");
            CfgCursorCenterHotspot = Config.Bind("Cursor", "CenterHotspot", true, "If true, click point is center of icon; if false, top-left (or embedded .cur/.ani hotspot)");
            CfgMaterialHotkeys = Config.Bind("Controls", "NumberKeysSwitchMaterial", true, "Use 1/2/3 keys to switch Construction/Road/Cable instead of Build/Test modes");
            CfgNoPauseOnAltTab = Config.Bind("General", "DisablePauseOnAltTab", true, "Keep game running in background and disable auto-pause on Alt+Tab");
            CfgCtrlSmartAutoStrut = Config.Bind("Controls", "CtrlSmartAutoStrut", true, "When holding Ctrl while building, auto-build nearest non-crossing dashed struts");
            CfgShowCoopHud = Config.Bind("UI", "ShowCoopHud", true, "Show compact co-op status pill and event toasts when the F8 menu is closed");
            CfgPingKey = Config.Bind("Controls", "PingKey", KeyCode.Mouse2, "Key or mouse button to send a world ping marker at your cursor position (default: Mouse2 / middle-click)");
            CfgAutoReconnect = Config.Bind("Network", "AutoReconnect", true, "Automatically attempt to reconnect to the host after unexpected disconnects");
            CfgLanDiscovery = Config.Bind("Network", "LanDiscovery", true, "Broadcast and discover LAN co-op hosts automatically on the local network");
            CfgJumpToPartnerKey = Config.Bind("Controls", "JumpToPartnerKey", KeyCode.G, "Key to move camera to your partner or latest ping");
            CfgCoopAudioCues = Config.Bind("Audio", "CoopAudioCues", true, "Play subtle procedural audio cues on world ping, connect, and disconnect");

            _session = new CoopSession();

            _harmony = new Harmony(PluginGuid);
            try
            {
                _harmony.PatchAll();
            }
            catch (Exception ex)
            {
                Log.LogError("Harmony PatchAll failed: " + ex);
            }

            Log.LogInfo(PluginName + " v" + PluginVersion + " loaded! Press " + CfgToggleKey.Value + " in-game to open Co-op menu.");
        }

        private void Update()
        {
            if (_session != null)
            {
                _session.Update();
            }
        }

        private void OnGUI()
        {
            if (_session != null)
            {
                _session.OnGUI();
            }
        }

        private void OnDestroy()
        {
            if (_session != null)
            {
                _session.OnDestroy();
                _session = null;
            }
            if (_harmony != null)
            {
                _harmony.UnpatchSelf();
                _harmony = null;
            }
        }
    }
}
