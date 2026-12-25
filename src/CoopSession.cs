using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using BcpLanCoop.Net;
using ClockStone;
using HarmonyLib;
using ProtoBuf;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace BcpLanCoop
{
    public sealed class CoopSession
    {
        public static CoopSession Instance { get; private set; }

        public static BuildTrackMode ForcedSteelTrackMode = BuildTrackMode.Auto;
        public static bool IsApplyingMaterialHotkey;
        public static bool IsApplyingAutoStrut;

        private static readonly FieldInfo FieldJointMoverControlOverride =
            AccessTools.Field(typeof(BridgeController), "_jointMoverControlOverride");
        private static readonly FieldInfo FieldJointMover =
            AccessTools.Field(typeof(BridgeController), "_jointMover");
        private static readonly FieldInfo FieldAllBuiltInTargets =
            AccessTools.Field(typeof(LevelPackageHandler), "allBuiltInTargets");

        private static readonly MethodInfo MethodIsPlacingElement =
            AccessTools.Method(typeof(BridgeBuilder), "IsPlacingElementInBuildMode");
        private static readonly MethodInfo MethodUpdateBuildingElement =
            AccessTools.Method(typeof(BridgeBuilder), "_UpdateBuildingElement");

        private static JointMoverControlOverride GetJointMoverControlOverride(BridgeController bc)
        {
            return (bc != null && FieldJointMoverControlOverride != null)
                ? FieldJointMoverControlOverride.GetValue(bc) as JointMoverControlOverride
                : null;
        }

        private static JointMover GetJointMover(BridgeController bc)
        {
            return (bc != null && FieldJointMover != null)
                ? FieldJointMover.GetValue(bc) as JointMover
                : null;
        }

        private static List<ATargetInfo> GetAllBuiltInTargets(LevelPackageHandler lph)
        {
            return (lph != null && FieldAllBuiltInTargets != null)
                ? FieldAllBuiltInTargets.GetValue(lph) as List<ATargetInfo>
                : null;
        }

        public struct WorldPingMarker
        {
            public Vector2 WorldPos;
            public float CreatedTime;
            public string SenderName;
            public bool IsLocal;
        }

        public struct RemoteEditFlash
        {
            public Vector2 From;
            public Vector2 To;
            public bool IsAdded;
            public float CreatedTime;
        }

        private static readonly BridgeConstructorSerializer SharedEditorSerializer = new BridgeConstructorSerializer();

        public readonly LanTransport Transport = new LanTransport();
        private readonly LanDiscovery _lanDiscovery = new LanDiscovery();
        private readonly List<WorldPingMarker> _activeWorldPings = new List<WorldPingMarker>();
        private readonly List<RemoteEditFlash> _remoteEditFlashes = new List<RemoteEditFlash>(32);
        private List<DiscoveredHost> _cachedDiscoveredHosts = new List<DiscoveredHost>();
        private float _lastDiscoveryPollTime = -10f;

        public int AutoResyncCount { get; private set; }
        private float _lastAutoResyncTime = -10f;
        private float _lastLocalDeltaTime = -10f;
        private float _lastRemoteDeltaTime = -10f;
        private bool _hasPendingHashCheck;
        private int _expectedRemoteLinkCount;
        private uint _expectedRemoteStateHash;
        private bool _hostWasInPlayableLevel;
        private bool _appliedRunInBackground;
        private float _lastBeaconUpdateTime;
        private string _lastHostLevelName = string.Empty;
        private bool _pendingJoinPaused;

        private bool _autoReconnectActive;
        private int _autoReconnectAttempt;
        private float _autoReconnectNextTime;
        private string _autoReconnectIp = string.Empty;
        private int _autoReconnectPort = 27055;
        private bool _manualDisconnectOrMismatch;
        private const int MaxAutoReconnectAttempts = 5;

        private readonly HashSet<string> _hostUnlockedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _hostUnlockedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IsApplyingRemoteBridge { get; private set; }
        public bool IsApplyingRemoteEditorObjects { get; private set; }
        public bool IsApplyingRemoteState { get; private set; }
        public bool IsSuppressingStateSync { get; set; }
        public bool IsApplyingRemoteNavigation { get; private set; }
        public bool IsRestoringBridge { get; private set; }
        public int CurrentSimulationSpeed { get; private set; }
        public int LastSyncedDriveDifficulty { get; private set; }

        private readonly SpeedControlHud _speedHud = new SpeedControlHud();
        private readonly Action<int> _onSpeedSelected;

        private ViewCamera _cachedViewCamera;
        private BridgeBuilder _cachedBridgeBuilder;

        private bool _bridgeDirty;
        private float _bridgeDirtyTimer;
        private bool _editorObjectsDirty;
        private float _editorObjectsDirtyTimer;
        private int _txSeq;

        private byte[] _lastBridgeBytes;
        private byte[] _lastEditorBytes;
        private List<LinkRecord> _knownLinks = new List<LinkRecord>();

        private string _pendingEnterLevelName;
        private bool _pendingExitToMenu;
        private bool _awaitingInitialLevelSync;
        private float _awaitingSyncTimer;
        private int _awaitingSyncRetries;
        private bool _isLoadingRemoteLevel;
        private bool _pendingSendLevelEnter;
        private int _pendingInitialLevelState = -1;
        private int _pendingInitialDifficulty;

        private bool _remoteCursorVisible;
        private Vector2 _remoteCursorWorld;
        private Vector2 _remoteCursorDisplayWorld;
        private string _remotePlayerName = "Friend";
        private float _remoteCursorLastSeenTime;
        private float _lastCursorSendTime;
        private float _lastCursorKeepaliveTime;
        private Vector2 _lastSentCursorWorld = Vector2.negativeInfinity;
        private bool _lastSentCursorHidden;

        private Texture2D[] _remoteCursorFrames;
        private int[] _remoteCursorSeq;
        private float[] _remoteCursorDurations;
        private int _remoteCursorStep;
        private float _remoteCursorTimer;
        private int _remoteCursorSize = 32;
        private float _remoteHotspotX;
        private float _remoteHotspotY;

        private List<GhostLinkRecord> _lastSentGhosts = new List<GhostLinkRecord>();
        private List<GhostLinkRecord> _previewScratch = new List<GhostLinkRecord>();
        private bool _lastSentGhostsEmpty = true;
        private List<GhostLinkRecord> _remoteGhosts = new List<GhostLinkRecord>();
        private float _remoteGhostsLastSeenTime;
        private float _lastGhostsKeepaliveTime;

        private string _cursorPathInput = string.Empty;
        private string _loadedCursorPath = string.Empty;
        private Texture2D[] _localCursorFrames;
        private byte[][] _localCursorPngFrames;
        private int[] _localCursorSeq;
        private float[] _localCursorDurations;
        private int _localCursorStep;
        private float _localCursorTimer;
        private float _localHotspotX;
        private float _localHotspotY;
        private bool _localHasEmbeddedHotspot;
        private float _localEmbeddedHotspotX;
        private float _localEmbeddedHotspotY;

        public bool ShowWindow { get; private set; }
        private Rect _windowRect = new Rect(20f, 20f, 404f, WindowMinHeight);
        private const float WindowMinHeight = 360f;
        private bool _isDraggingWindow;
        private Vector2 _dragOffset;

        private string _ipInput;
        private string _portInput;
        private string _nameInput;
        private bool _nameDirty;
        private float _nameDirtyTimer;
        private string _lastError = string.Empty;
        private List<string> _cachedLanIps = new List<string>();

        private Texture2D _cursorTex;
        private Texture2D _defaultArrowTex;
        private Texture2D _windowBgTex;
        private Texture2D _pingRingTex;

        private static readonly Color HostColor = new Color(0.22f, 0.72f, 1f, 1f);
        private static readonly Color ClientColor = new Color(1f, 0.56f, 0.14f, 1f);
        private static readonly int[] SpeedSteps = new int[] { 1, 2, 3, 5 };
        private static readonly string[] SpeedLabelsNormal = new string[] { "1x", "2x", "3x", "5x" };
        private static readonly string[] SpeedLabelsActive = new string[] { "[1x]", "[2x]", "[3x]", "[5x]" };
        private static readonly int[] SizeSteps = new int[] { 24, 32, 48 };
        private static readonly string[] SizeLabelsNormal = new string[] { "24", "32", "48" };
        private static readonly string[] SizeLabelsActive = new string[] { "[24]", "[32]", "[48]" };

        private float _lastPingSendTime = -10f;
        private bool _pingMouseDownPending;
        private Vector3 _pingMouseDownPos;
        private float _pingMouseDownTime;
        private string _toastText = string.Empty;
        private float _toastExpireTime;
        private Color _toastAccent = new Color(0.22f, 0.72f, 1f, 1f);

        private GUIStyle _wrappedLabelStyle;
        private GUIStyle _headerLabelStyle;
        private GUIStyle _smallLabelStyle;
        private readonly GUIContent _measureContent = new GUIContent();

        private int _copiedIpIndex = -1;
        private float _copiedToastUntil;
        private float _syncedToastUntil;
        private bool _showOptionsFoldout;
        private readonly List<string> _availableCursorPresets = new List<string>();
        private int _cursorPresetIndex = -1;

        private string _cachedWindowTitle;
        private KeyCode _cachedToggleKeyForTitle = KeyCode.None;
        private string _cachedToggleHint;
        private KeyCode _cachedToggleKeyForHint = KeyCode.None;
        private KeyCode _cachedPingKeyForHint = KeyCode.None;
        private KeyCode _cachedJumpKeyForHint = KeyCode.None;
        private string[] _cachedIpRowLabels;
        private int _cachedIpPort = -1;
        private int _lastDiagRtt = int.MinValue;
        private int _lastDiagQueue = int.MinValue;
        private int _lastDiagResyncs = int.MinValue;
        private string _cachedDiagText = string.Empty;
        private string _cachedHudName = string.Empty;
        private int _cachedHudRtt = int.MinValue;
        private string _cachedHudConnectedText = string.Empty;
        private string _cachedStatusSource;
        private string _cachedStatusLabel = "Status: Offline";
        private string _cachedLevelSource;
        private string _cachedLevelLabel = "Level: Main Menu";
        private int _cachedReconAttempt = -1;
        private int _cachedReconRemainSec = -1;
        private string _cachedReconText = string.Empty;
        private int _cachedHudReconAttempt = -1;
        private string _cachedHudReconText = string.Empty;
        private string[] _cachedDiscoveredHostLabels = new string[0];

        private Vector2 _windowScrollPos;
        private float _lastWindowContentHeight = WindowMinHeight - 28f;

        private bool _cameraLerpActive;
        private Vector2 _cameraLerpStart;
        private Vector2 _cameraLerpTarget;
        private float _cameraLerpElapsed;
        private const float CameraLerpDuration = 0.25f;

        private bool _wasPeerConnected;
        private GCHandle _pingWavHandle;
        private GCHandle _connectWavHandle;
        private GCHandle _disconnectWavHandle;
        private bool _audioInitialized;

        private const uint SndAsync = 0x0001u;
        private const uint SndNoDefault = 0x0002u;
        private const uint SndMemory = 0x0004u;

        [DllImport("winmm.dll", SetLastError = false)]
        private static extern bool PlaySound(IntPtr pszSound, IntPtr hmod, uint fdwSound);

        public CoopSession()
        {
            Instance = this;
            CurrentSimulationSpeed = 1;
            _onSpeedSelected = delegate(int spd) { SetSimulationSpeed(spd, true); };

            _ipInput = Plugin.CfgLastHostIp != null ? Plugin.CfgLastHostIp.Value : "127.0.0.1";
            _portInput = Plugin.CfgPort != null ? Plugin.CfgPort.Value.ToString() : "27055";
            _nameInput = Plugin.CfgPlayerName != null ? Plugin.CfgPlayerName.Value : "Player";
            _cursorPathInput = Plugin.CfgCursorIconPath != null ? Plugin.CfgCursorIconPath.Value : string.Empty;

            _cachedLanIps = LanTransport.GetLocalLanIPv4s();
            RebuildCachedIpLabels();
            ScanCursorPresets();

            Transport.OnPeerConnected += HandlePeerConnected;
            Transport.OnPeerDisconnected += HandlePeerDisconnected;
            Transport.OnPacketReceived += HandlePacketReceived;
            SceneManager.sceneLoaded += OnSceneLoaded;

            if (!string.IsNullOrWhiteSpace(_cursorPathInput))
            {
                LoadLocalCursorIcon(_cursorPathInput, false, false);
            }
            else
            {
                string pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
                string[] autoNames = new string[] { "cursor.ani", "cursor.cur", "cursor.png" };
                for (int i = 0; i < autoNames.Length; i++)
                {
                    string candidate = Path.Combine(pluginDir, autoNames[i]);
                    if (File.Exists(candidate))
                    {
                        LoadLocalCursorIcon(candidate, false, false);
                        break;
                    }
                }
            }
        }

        public bool IsConnected
        {
            get { return Transport.IsPeerConnected; }
        }

        public bool IsHost
        {
            get { return Transport.Role == CoopRole.Host; }
        }

        public bool IsClient
        {
            get { return Transport.Role == CoopRole.Client; }
        }

        public bool ShouldProtectLocalSave
        {
            get
            {
                return IsClient && IsConnected
                    && (Plugin.CfgSaveClientProgress == null || !Plugin.CfgSaveClientProgress.Value);
            }
        }

        public bool ShouldSkipClientAutoSaveLoad
        {
            get { return IsClient && IsConnected && _awaitingInitialLevelSync; }
        }

        public static bool IsUiTextFieldFocused()
        {
            if (GUIUtility.keyboardControl != 0)
            {
                return true;
            }
            EventSystem es = EventSystem.current;
            if (es != null && es.currentSelectedGameObject != null)
            {
                GameObject go = es.currentSelectedGameObject;
                if (go.GetComponent<InputField>() != null || go.GetComponent<TMP_InputField>() != null)
                {
                    return true;
                }
            }
            return false;
        }

        public static bool IsOverlayBlockingKeyboard()
        {
            return IsUiTextFieldFocused();
        }

        public static bool IsOverlayTextFieldFocused()
        {
            CoopSession s = Instance;
            return s != null && s.ShowWindow && GUIUtility.keyboardControl != 0;
        }

        public static bool IsPointerOverOverlay()
        {
            CoopSession s = Instance;
            if (s == null || !s.ShowWindow) return false;
            if (s._isDraggingWindow) return true;
            Vector2 mouseGui = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            return s._windowRect.Contains(mouseGui);
        }

        public bool IsTargetUnlockedByHost(ATargetInfo target)
        {
            if (target == null) return false;
            if (string.IsNullOrEmpty(target.name)) return false;
            return _hostUnlockedTargets.Contains(target.name);
        }

        public bool IsPackageUnlockedByHost(PackageInfo package)
        {
            if (package == null) return false;
            if (!string.IsNullOrEmpty(package.name) && _hostUnlockedPackages.Contains(package.name))
            {
                return true;
            }
            if (package.targets != null)
            {
                for (int i = 0; i < package.targets.Count; i++)
                {
                    ATargetInfo t = package.targets[i];
                    if (t != null && !string.IsNullOrEmpty(t.name) && _hostUnlockedTargets.Contains(t.name))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        public void Update()
        {
            bool wantBg = Plugin.CfgNoPauseOnAltTab != null && Plugin.CfgNoPauseOnAltTab.Value;
            if (wantBg && !_appliedRunInBackground)
            {
                Application.runInBackground = true;
                _appliedRunInBackground = true;
            }
            else if (!wantBg)
            {
                _appliedRunInBackground = false;
            }

            Transport.PumpMainThread();

            UpdateLanDiscoveryAndReconnect();
            PruneExpiredWorldPings();
            PruneExpiredRemoteEditFlashes();
            UpdateDeferredBridgeHashCheck();

            KeyCode toggleKey = Plugin.CfgToggleKey != null ? Plugin.CfgToggleKey.Value : KeyCode.F8;
            if (Input.GetKeyDown(toggleKey))
            {
                ShowWindow = !ShowWindow;
                if (ShowWindow)
                {
                    _cachedLanIps = LanTransport.GetLocalLanIPv4s();
                    RebuildCachedIpLabels();
                    ScanCursorPresets();
                }
                else
                {
                    GUIUtility.keyboardControl = 0;
                    _isDraggingWindow = false;
                }
            }

            if (IsInPlayableLevel())
            {
                int speedDelta = 0;
                if (Input.GetKeyDown(KeyCode.LeftBracket))
                {
                    speedDelta = -1;
                }
                else if (Input.GetKeyDown(KeyCode.RightBracket))
                {
                    speedDelta = 1;
                }

                if (speedDelta != 0 && !IsUiTextFieldFocused())
                {
                    StepSimulationSpeed(speedDelta);
                }

                KeyCode pingKey = Plugin.CfgPingKey != null ? Plugin.CfgPingKey.Value : KeyCode.Mouse2;
                if (pingKey >= KeyCode.Mouse0 && pingKey <= KeyCode.Mouse6)
                {
                    if (!IsConnected || IsUiTextFieldFocused())
                    {
                        _pingMouseDownPending = false;
                    }
                    else
                    {
                        if (Input.GetKeyDown(pingKey))
                        {
                            if (!IsPointerOverOverlay())
                            {
                                _pingMouseDownPending = true;
                                _pingMouseDownPos = Input.mousePosition;
                                _pingMouseDownTime = Time.unscaledTime;
                            }
                            else
                            {
                                _pingMouseDownPending = false;
                            }
                        }

                        if (_pingMouseDownPending && Input.GetKeyUp(pingKey))
                        {
                            _pingMouseDownPending = false;
                            Vector3 d = Input.mousePosition - _pingMouseDownPos;
                            if (d.x * d.x + d.y * d.y <= 36f
                                && Time.unscaledTime - _pingMouseDownTime <= 0.35f
                                && Time.unscaledTime - _lastPingSendTime >= 0.35f
                                && !IsPointerOverOverlay()
                                && SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
                            {
                                Vector2 world2 = SingletonInitializationBehaviour<BridgeController>.instance.ScreenToPlane(Input.mousePosition);
                                if (!float.IsNaN(world2.x) && !float.IsNaN(world2.y) && !float.IsInfinity(world2.x) && !float.IsInfinity(world2.y))
                                {
                                    _lastPingSendTime = Time.unscaledTime;
                                    SendWorldPing(world2);
                                }
                            }
                        }
                    }
                }
                else
                {
                    _pingMouseDownPending = false;
                    if (IsConnected
                        && pingKey != KeyCode.None
                        && Input.GetKeyDown(pingKey)
                        && Time.unscaledTime - _lastPingSendTime >= 0.35f
                        && !IsUiTextFieldFocused()
                        && SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
                    {
                        Vector2 world2 = SingletonInitializationBehaviour<BridgeController>.instance.ScreenToPlane(Input.mousePosition);
                        if (!float.IsNaN(world2.x) && !float.IsNaN(world2.y) && !float.IsInfinity(world2.x) && !float.IsInfinity(world2.y))
                        {
                            _lastPingSendTime = Time.unscaledTime;
                            SendWorldPing(world2);
                        }
                    }
                }

                KeyCode jumpKey = Plugin.CfgJumpToPartnerKey != null ? Plugin.CfgJumpToPartnerKey.Value : KeyCode.G;
                if (IsConnected
                    && jumpKey != KeyCode.None
                    && Input.GetKeyDown(jumpKey)
                    && !IsUiTextFieldFocused())
                {
                    TryJumpCameraToPartner();
                }
            }
            else
            {
                _pingMouseDownPending = false;
            }

            UpdateCameraLerp();

            if (Plugin.CfgMaterialHotkeys != null
                && Plugin.CfgMaterialHotkeys.Value
                && IsInPlayableLevel()
                && IsInBuildState())
            {
                int preset = -1;
                if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1))
                {
                    preset = 0;
                }
                else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2))
                {
                    preset = 1;
                }
                else if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3))
                {
                    preset = 2;
                }

                if (preset >= 0 && !IsUiTextFieldFocused())
                {
                    SelectMaterialPreset(preset);
                }
            }

            if (_pendingExitToMenu && IsClient && IsConnected)
            {
                ClientExitToMenu();
            }

            if (!string.IsNullOrEmpty(_pendingEnterLevelName) && IsClient && IsConnected && !_pendingExitToMenu)
            {
                string lvl = _pendingEnterLevelName;
                if (TryClientEnterLevel(lvl))
                {
                    _pendingEnterLevelName = null;
                }
            }

            if (_awaitingInitialLevelSync && IsClient && IsConnected && string.IsNullOrEmpty(_pendingEnterLevelName)
                && IsInPlayableLevel() && !IsClientTransitioningLevel())
            {
                _awaitingSyncTimer += Time.unscaledDeltaTime;
                if (_awaitingSyncTimer >= 1.5f)
                {
                    _awaitingSyncTimer = 0f;
                    _awaitingSyncRetries++;
                    if (_awaitingSyncRetries > 5)
                    {
                        _awaitingInitialLevelSync = false;
                        if (Plugin.Log != null)
                        {
                            Plugin.Log.LogWarning("Initial level sync timed out after retries; unlocking local sync.");
                        }
                    }
                    else
                    {
                        Transport.Send(PacketCodec.BuildEmpty(PacketType.RequestSync));
                    }
                }
            }

            if (_pendingSendLevelEnter && IsHost && IsConnected && IsInPlayableLevel())
            {
                string lvl = GetCurrentLevelName();
                if (!string.IsNullOrEmpty(lvl))
                {
                    _pendingSendLevelEnter = false;
                    Transport.Send(PacketCodec.BuildEnterLevel(lvl));
                    SendCurrentBridgeAndEditorObjects(true);
                }
            }

            if (_bridgeDirty && IsConnected && IsInBuildState())
            {
                _bridgeDirtyTimer += Time.unscaledDeltaTime;
                bool movingJoint = false;
                if (SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
                {
                    JointMoverControlOverride ov = GetJointMoverControlOverride(SingletonInitializationBehaviour<BridgeController>.instance);
                    movingJoint = ov != null && ov.isJointMoverInControl;
                }

                if (!movingJoint && _bridgeDirtyTimer >= 0.08f)
                {
                    _bridgeDirty = false;
                    _bridgeDirtyTimer = 0f;
                    SendBridgeDelta();
                }
            }

            if (_editorObjectsDirty && IsConnected && IsInBuildState())
            {
                _editorObjectsDirtyTimer += Time.unscaledDeltaTime;
                if (_editorObjectsDirtyTimer >= 0.12f)
                {
                    _editorObjectsDirty = false;
                    _editorObjectsDirtyTimer = 0f;
                    SendCurrentEditorObjectsSnapshot(false);
                }
            }

            if (IsConnected && Time.unscaledTime - _lastCursorSendTime >= 0.03f)
            {
                _lastCursorSendTime = Time.unscaledTime;
                SendLocalCursor();
                SendLocalBuildPreview();
            }

            if (IsConnected && _remoteCursorVisible)
            {
                if (Time.unscaledTime - _remoteCursorLastSeenTime > 1.5f)
                {
                    _remoteCursorVisible = false;
                }
                else
                {
                    float t = 1f - Mathf.Exp(-30f * Time.unscaledDeltaTime);
                    _remoteCursorDisplayWorld = Vector2.Lerp(_remoteCursorDisplayWorld, _remoteCursorWorld, t);
                }
            }

            if (IsConnected && _remoteGhosts.Count > 0 && Time.unscaledTime - _remoteGhostsLastSeenTime > 1.0f)
            {
                _remoteGhosts.Clear();
            }

            if (_nameDirty)
            {
                _nameDirtyTimer += Time.unscaledDeltaTime;
                if (_nameDirtyTimer >= 0.5f)
                {
                    FlushPendingPlayerName();
                }
            }

            UpdateCursorAnimations();

            if (SingletonInitializationBehaviour<PhysicsSynchronizer>.DoesSingletonInstanceExist())
            {
                PhysicsSynchronizer ps = SingletonInitializationBehaviour<PhysicsSynchronizer>.instance;
                if (ps.speed != CurrentSimulationSpeed)
                {
                    ps.speed = CurrentSimulationSpeed;
                }
            }

            _speedHud.Update(CurrentSimulationSpeed, _onSpeedSelected);
        }

        public void SetSimulationSpeed(int speed, bool broadcast)
        {
            if (speed != 1 && speed != 2 && speed != 3 && speed != 5)
            {
                speed = 1;
            }
            int prevSpeed = CurrentSimulationSpeed;
            CurrentSimulationSpeed = speed;

            if (SingletonInitializationBehaviour<PhysicsSynchronizer>.DoesSingletonInstanceExist())
            {
                SingletonInitializationBehaviour<PhysicsSynchronizer>.instance.speed = speed;
            }

            _speedHud.RefreshVisuals(speed);

            if (broadcast && IsConnected)
            {
                Transport.Send(PacketCodec.BuildSimSpeed(speed));
            }
            else if (!broadcast && IsConnected && speed != prevSpeed)
            {
                ShowToast((_remotePlayerName ?? "Friend") + " set speed " + speed + "x", GetRemoteRoleColor(), 2.0f);
            }
        }

        private void StepSimulationSpeed(int delta)
        {
            int curIdx = 0;
            for (int i = 0; i < SpeedSteps.Length; i++)
            {
                if (SpeedSteps[i] == CurrentSimulationSpeed)
                {
                    curIdx = i;
                    break;
                }
            }
            int nextIdx = Mathf.Clamp(curIdx + delta, 0, SpeedSteps.Length - 1);
            if (nextIdx != curIdx)
            {
                SetSimulationSpeed(SpeedSteps[nextIdx], true);
            }
        }

        public void ShowToast(string text, float duration = 2.5f)
        {
            ShowToast(text, GetRemoteRoleColor(), duration);
        }

        public void ShowToast(string text, Color accent, float duration = 2.5f)
        {
            if (string.IsNullOrEmpty(text)) return;
            _toastText = text;
            _toastAccent = accent;
            _toastExpireTime = Time.unscaledTime + Mathf.Max(0.5f, duration);
        }

        private Color GetRemoteRoleColor()
        {
            return IsHost ? ClientColor : HostColor;
        }

        private Color GetLocalRoleColor()
        {
            return IsHost ? HostColor : ClientColor;
        }

        public void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            Transport.OnPeerConnected -= HandlePeerConnected;
            Transport.OnPeerDisconnected -= HandlePeerDisconnected;
            Transport.OnPacketReceived -= HandlePacketReceived;
            _lanDiscovery.StopAll();
            Transport.Stop();

            _speedHud.Destroy();
            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
            DestroyFrames(ref _localCursorFrames);
            DestroyFrames(ref _remoteCursorFrames);
            DestroyTexture(ref _cursorTex);
            DestroyTexture(ref _defaultArrowTex);
            DestroyTexture(ref _windowBgTex);
            DestroyTexture(ref _pingRingTex);
            DestroyAudioResources();

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            if (IsHost && string.Equals(scene.name, "MainMenu", StringComparison.OrdinalIgnoreCase))
            {
                if (_hostWasInPlayableLevel)
                {
                    _hostWasInPlayableLevel = false;
                    NotifyHostExitedLevel();
                }
            }
        }

        private void UpdateLanDiscoveryAndReconnect()
        {
            bool discoveryEnabled = Plugin.CfgLanDiscovery == null || Plugin.CfgLanDiscovery.Value;

            if (IsHost && !IsConnected && discoveryEnabled)
            {
                if (!_lanDiscovery.IsBeaconRunning)
                {
                    int portVal = Plugin.CfgPort != null ? Plugin.CfgPort.Value : 27055;
                    string lvl = IsInPlayableLevel() ? GetCurrentLevelName() : string.Empty;
                    _lanDiscovery.StartHostBeacon(portVal, GetEffectivePlayerName(), lvl);
                    _lastBeaconUpdateTime = Time.unscaledTime;
                }
                else if (Time.unscaledTime - _lastBeaconUpdateTime >= 1.0f)
                {
                    _lastBeaconUpdateTime = Time.unscaledTime;
                    string lvl = IsInPlayableLevel() ? GetCurrentLevelName() : string.Empty;
                    _lanDiscovery.UpdateHostBeaconInfo(GetEffectivePlayerName(), lvl);
                }
            }
            else if (_lanDiscovery.IsBeaconRunning)
            {
                _lanDiscovery.StopHostBeacon();
            }

            if (discoveryEnabled && ShowWindow && Transport.Role == CoopRole.None && !IsConnected)
            {
                if (!_lanDiscovery.IsDiscoveryRunning)
                {
                    _lanDiscovery.StartDiscovery();
                    _lastDiscoveryPollTime = -10f;
                }
                if (Time.unscaledTime - _lastDiscoveryPollTime >= 0.5f)
                {
                    _lastDiscoveryPollTime = Time.unscaledTime;
                    _cachedDiscoveredHosts = _lanDiscovery.GetDiscoveredHosts();
                    RebuildDiscoveredHostLabels();
                }
            }
            else
            {
                if (_lanDiscovery.IsDiscoveryRunning)
                {
                    _lanDiscovery.StopDiscovery();
                }
                if (_cachedDiscoveredHosts.Count > 0)
                {
                    _cachedDiscoveredHosts.Clear();
                    _cachedDiscoveredHostLabels = new string[0];
                }
            }

            if (_autoReconnectActive)
            {
                bool autoEnabled = Plugin.CfgAutoReconnect == null || Plugin.CfgAutoReconnect.Value;
                if (IsConnected || Transport.Role == CoopRole.Host || !autoEnabled)
                {
                    CancelAutoReconnect();
                }
                else if (Transport.Role == CoopRole.None && Time.unscaledTime >= _autoReconnectNextTime)
                {
                    _autoReconnectAttempt++;
                    if (_autoReconnectAttempt > MaxAutoReconnectAttempts)
                    {
                        _autoReconnectActive = false;
                        _lastError = "Auto-reconnect failed after " + MaxAutoReconnectAttempts + " attempts";
                    }
                    else
                    {
                        _manualDisconnectOrMismatch = false;
                        Transport.ConnectToHost(_autoReconnectIp, _autoReconnectPort);
                    }
                }
            }
        }

        public void RejoinHostLevel()
        {
            if (!IsClient || !IsConnected || string.IsNullOrEmpty(_lastHostLevelName))
            {
                return;
            }
            _pendingExitToMenu = false;
            _pendingInitialLevelState = -1;
            _pendingJoinPaused = false;
            _hostUnlockedTargets.Add(_lastHostLevelName);
            if (IsInPlayableLevel() && string.Equals(GetCurrentLevelName(), _lastHostLevelName, StringComparison.OrdinalIgnoreCase))
            {
                _pendingEnterLevelName = null;
                _awaitingInitialLevelSync = true;
                _awaitingSyncTimer = 0f;
                _awaitingSyncRetries = 0;
                Transport.Send(PacketCodec.BuildEmpty(PacketType.RequestSync));
            }
            else
            {
                _pendingEnterLevelName = _lastHostLevelName;
                _awaitingInitialLevelSync = true;
                _awaitingSyncTimer = 0f;
                _awaitingSyncRetries = 0;
            }
        }

        private void RecordRemoteEditFlash(Vector2 from, Vector2 to, bool isAdded)
        {
            if (_remoteEditFlashes.Count >= 32)
            {
                _remoteEditFlashes.RemoveAt(0);
            }
            RemoteEditFlash flash = new RemoteEditFlash();
            flash.From = from;
            flash.To = to;
            flash.IsAdded = isAdded;
            flash.CreatedTime = Time.unscaledTime;
            _remoteEditFlashes.Add(flash);
        }

        private void PruneExpiredRemoteEditFlashes()
        {
            if (_remoteEditFlashes.Count == 0) return;
            float now = Time.unscaledTime;
            for (int i = _remoteEditFlashes.Count - 1; i >= 0; i--)
            {
                if (now - _remoteEditFlashes[i].CreatedTime > 1.2f)
                {
                    _remoteEditFlashes.RemoveAt(i);
                }
            }
        }

        private void UpdateDeferredBridgeHashCheck()
        {
            if (!IsClient || !IsConnected || !_hasPendingHashCheck || _bridgeDirty
                || IsClientTransitioningLevel() || _awaitingInitialLevelSync
                || !IsInPlayableLevel() || !IsInBuildState())
            {
                return;
            }

            float lastActivity = Mathf.Max(_lastLocalDeltaTime, _lastRemoteDeltaTime);
            if (Time.unscaledTime - lastActivity < 0.45f)
            {
                return;
            }

            _hasPendingHashCheck = false;
            if (!SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
            {
                return;
            }

            List<LinkRecord> currentLinks = CaptureCurrentLinks(SingletonInitializationBehaviour<BridgeController>.instance);
            uint localHash = ComputeBridgeStateHash(currentLinks);
            if (currentLinks.Count != _expectedRemoteLinkCount || localHash != _expectedRemoteStateHash)
            {
                if (Time.unscaledTime - _lastAutoResyncTime >= 1.0f)
                {
                    _lastAutoResyncTime = Time.unscaledTime;
                    AutoResyncCount++;
                    Transport.Send(PacketCodec.BuildEmpty(PacketType.RequestSync));
                    ShowToast("Auto-resynced bridge (#" + AutoResyncCount + ")", new Color(1f, 0.8f, 0.25f, 1f), 2.5f);
                    if (Plugin.Log != null)
                    {
                        Plugin.Log.LogInfo(string.Format(
                            "Deferred bridge hash mismatch (count={0}/{1}, hash={2:X8}/{3:X8}); auto-resync #{4}.",
                            currentLinks.Count, _expectedRemoteLinkCount, localHash, _expectedRemoteStateHash, AutoResyncCount));
                    }
                }
            }
        }

        public void CancelAutoReconnect()
        {
            _autoReconnectActive = false;
            _autoReconnectAttempt = 0;
            _autoReconnectNextTime = 0f;
        }

        public void SendWorldPing(Vector2 worldPos)
        {
            if (float.IsNaN(worldPos.x) || float.IsNaN(worldPos.y) || float.IsInfinity(worldPos.x) || float.IsInfinity(worldPos.y))
            {
                return;
            }
            AddWorldPing(worldPos, GetEffectivePlayerName(), true);
            PlayCoopAudioCue(0);
            if (IsConnected)
            {
                Transport.Send(PacketCodec.BuildWorldPing(worldPos.x, worldPos.y));
            }
        }

        private void RebuildDiscoveredHostLabels()
        {
            if (_cachedDiscoveredHosts == null || _cachedDiscoveredHosts.Count == 0)
            {
                _cachedDiscoveredHostLabels = new string[0];
                return;
            }
            int count = Math.Min(_cachedDiscoveredHosts.Count, 4);
            string[] labels = new string[count];
            for (int i = 0; i < count; i++)
            {
                DiscoveredHost h = _cachedDiscoveredHosts[i];
                labels[i] = string.IsNullOrEmpty(h.LevelName)
                    ? ("Join " + h.HostName + " (" + h.Ip + ":" + h.TcpPort + ")")
                    : ("Join " + h.HostName + " (" + h.Ip + ":" + h.TcpPort + ") [" + h.LevelName + "]");
            }
            _cachedDiscoveredHostLabels = labels;
        }

        private void TryJumpCameraToPartner()
        {
            ViewCamera vc = GetViewCamera();
            if (vc == null) return;

            bool hasTarget = false;
            Vector2 target = Vector2.zero;
            float now = Time.unscaledTime;

            if (_activeWorldPings != null && _activeWorldPings.Count > 0)
            {
                for (int i = _activeWorldPings.Count - 1; i >= 0; i--)
                {
                    WorldPingMarker m = _activeWorldPings[i];
                    if (!m.IsLocal && now - m.CreatedTime <= 2.5f)
                    {
                        target = m.WorldPos;
                        hasTarget = true;
                        break;
                    }
                }
            }

            if (!hasTarget && _remoteCursorVisible)
            {
                target = _remoteCursorDisplayWorld;
                hasTarget = true;
            }

            if (!hasTarget)
            {
                ShowToast("Partner cursor not visible", GetRemoteRoleColor(), 1.8f);
                return;
            }

            _cameraLerpStart = vc.GetFocusPoint();
            _cameraLerpTarget = target;
            _cameraLerpElapsed = 0f;
            _cameraLerpActive = true;
            ShowToast("Jumped to " + (_remotePlayerName ?? "Friend"), GetRemoteRoleColor(), 1.8f);
        }

        private void UpdateCameraLerp()
        {
            if (!_cameraLerpActive) return;

            if (!IsInPlayableLevel()
                || Input.GetMouseButton(1)
                || Input.GetMouseButton(2)
                || Input.GetKey(KeyCode.W)
                || Input.GetKey(KeyCode.A)
                || Input.GetKey(KeyCode.S)
                || Input.GetKey(KeyCode.D)
                || Input.GetKey(KeyCode.UpArrow)
                || Input.GetKey(KeyCode.DownArrow)
                || Input.GetKey(KeyCode.LeftArrow)
                || Input.GetKey(KeyCode.RightArrow))
            {
                _cameraLerpActive = false;
                return;
            }

            ViewCamera vc = GetViewCamera();
            if (vc == null)
            {
                _cameraLerpActive = false;
                return;
            }

            _cameraLerpElapsed += Time.unscaledDeltaTime;
            float t = Mathf.Clamp01(_cameraLerpElapsed / CameraLerpDuration);
            float smooth = t * t * (3f - 2f * t);
            vc.SetFocusPoint(Vector2.Lerp(_cameraLerpStart, _cameraLerpTarget, smooth));

            if (t >= 1f)
            {
                _cameraLerpActive = false;
            }
        }

        private void EnsureAudioResources()
        {
            if (_audioInitialized) return;
            _audioInitialized = true;
            try
            {
                byte[] pingWav = CreateTwoToneWavBytes(880f, 1174.66f, 0.045f, 0.065f, 0.18f);
                byte[] connectWav = CreateTwoToneWavBytes(523.25f, 659.25f, 0.075f, 0.095f, 0.18f);
                byte[] disconnectWav = CreateTwoToneWavBytes(440f, 329.63f, 0.075f, 0.095f, 0.18f);
                _pingWavHandle = GCHandle.Alloc(pingWav, GCHandleType.Pinned);
                _connectWavHandle = GCHandle.Alloc(connectWav, GCHandleType.Pinned);
                _disconnectWavHandle = GCHandle.Alloc(disconnectWav, GCHandleType.Pinned);
            }
            catch
            {
            }
        }

        private static byte[] CreateTwoToneWavBytes(float freq1, float freq2, float dur1, float dur2, float volume)
        {
            const int sampleRate = 44100;
            int n1 = Math.Max(1, Mathf.RoundToInt(dur1 * sampleRate));
            int n2 = Math.Max(1, Mathf.RoundToInt(dur2 * sampleRate));
            int total = n1 + n2;
            int dataBytes = total * 2;
            byte[] wav = new byte[44 + dataBytes];

            using (MemoryStream ms = new MemoryStream(wav))
            using (BinaryWriter bw = new BinaryWriter(ms))
            {
                bw.Write((byte)'R'); bw.Write((byte)'I'); bw.Write((byte)'F'); bw.Write((byte)'F');
                bw.Write(36 + dataBytes);
                bw.Write((byte)'W'); bw.Write((byte)'A'); bw.Write((byte)'V'); bw.Write((byte)'E');
                bw.Write((byte)'f'); bw.Write((byte)'m'); bw.Write((byte)'t'); bw.Write((byte)' ');
                bw.Write(16);
                bw.Write((short)1);
                bw.Write((short)1);
                bw.Write(sampleRate);
                bw.Write(sampleRate * 2);
                bw.Write((short)2);
                bw.Write((short)16);
                bw.Write((byte)'d'); bw.Write((byte)'a'); bw.Write((byte)'t'); bw.Write((byte)'a');
                bw.Write(dataBytes);

                float twoPi = 6.2831853f;
                for (int i = 0; i < n1; i++)
                {
                    float t = (float)i / sampleRate;
                    float s = Mathf.Sin(twoPi * freq1 * t) * ComputeEnvelope(i, n1) * volume;
                    bw.Write((short)Mathf.Clamp(Mathf.RoundToInt(s * 32767f), -32767, 32767));
                }
                for (int i = 0; i < n2; i++)
                {
                    float t = (float)i / sampleRate;
                    float s = Mathf.Sin(twoPi * freq2 * t) * ComputeEnvelope(i, n2) * volume;
                    bw.Write((short)Mathf.Clamp(Mathf.RoundToInt(s * 32767f), -32767, 32767));
                }
            }

            return wav;
        }

        private static float ComputeEnvelope(int index, int length)
        {
            if (length <= 1) return 1f;
            float frac = (float)index / (length - 1);
            float attack = Mathf.Clamp01(frac / 0.12f);
            float release = Mathf.Clamp01((1f - frac) / 0.25f);
            return attack * release;
        }

        private void PlayCoopAudioCue(int cueType)
        {
            if (Plugin.CfgCoopAudioCues != null && !Plugin.CfgCoopAudioCues.Value)
            {
                return;
            }
            try
            {
                EnsureAudioResources();
                GCHandle h = cueType == 0 ? _pingWavHandle : (cueType == 1 ? _connectWavHandle : _disconnectWavHandle);
                if (h.IsAllocated)
                {
                    PlaySound(h.AddrOfPinnedObject(), IntPtr.Zero, SndMemory | SndAsync | SndNoDefault);
                }
            }
            catch
            {
            }
        }

        private void DestroyAudioResources()
        {
            try
            {
                if (_audioInitialized)
                {
                    PlaySound(IntPtr.Zero, IntPtr.Zero, 0u);
                }
            }
            catch
            {
            }
            if (_pingWavHandle.IsAllocated) _pingWavHandle.Free();
            if (_connectWavHandle.IsAllocated) _connectWavHandle.Free();
            if (_disconnectWavHandle.IsAllocated) _disconnectWavHandle.Free();
            _audioInitialized = false;
        }

        private void AddWorldPing(Vector2 worldPos, string senderName, bool isLocal)
        {
            if (_activeWorldPings.Count >= 16)
            {
                _activeWorldPings.RemoveAt(0);
            }
            WorldPingMarker marker = new WorldPingMarker();
            marker.WorldPos = worldPos;
            marker.CreatedTime = Time.unscaledTime;
            marker.SenderName = string.IsNullOrEmpty(senderName) ? "Friend" : senderName;
            marker.IsLocal = isLocal;
            _activeWorldPings.Add(marker);
        }

        private void PruneExpiredWorldPings()
        {
            if (_activeWorldPings.Count == 0) return;
            float now = Time.unscaledTime;
            for (int i = _activeWorldPings.Count - 1; i >= 0; i--)
            {
                if (now - _activeWorldPings[i].CreatedTime > 3.0f)
                {
                    _activeWorldPings.RemoveAt(i);
                }
            }
        }

        public void NotifyPauseStateChanged(bool paused, bool reset)
        {
            if (!IsConnected || IsApplyingRemoteState || IsClientTransitioningLevel() || _awaitingInitialLevelSync || !IsInPlayableLevel())
            {
                return;
            }
            Transport.Send(PacketCodec.BuildPauseCommand(paused, reset));
        }

        public void MarkBridgeDirty()
        {
            if (IsApplyingRemoteBridge || !IsConnected || IsClientTransitioningLevel() || _awaitingInitialLevelSync) return;
            _bridgeDirty = true;
            _bridgeDirtyTimer = 0f;
        }

        public void BeginRestoreBridge()
        {
            IsRestoringBridge = true;
        }

        public void EndRestoreBridge()
        {
            IsRestoringBridge = false;
        }

        public void MarkEditorObjectsDirty()
        {
            if (IsApplyingRemoteEditorObjects || !IsConnected || IsClientTransitioningLevel() || _awaitingInitialLevelSync) return;
            _editorObjectsDirty = true;
            _editorObjectsDirtyTimer = 0f;
        }

        public bool IsClientTransitioningLevel()
        {
            return IsClient && (!string.IsNullOrEmpty(_pendingEnterLevelName) || _isLoadingRemoteLevel || _pendingExitToMenu);
        }

        public void NotifyClientManualExit()
        {
            _pendingEnterLevelName = null;
            _pendingExitToMenu = false;
            _awaitingInitialLevelSync = false;
            _awaitingSyncTimer = 0f;
            _awaitingSyncRetries = 0;
            _isLoadingRemoteLevel = false;
            _pendingInitialLevelState = -1;
            _pendingJoinPaused = false;
            _hasPendingHashCheck = false;
            _bridgeDirty = false;
            _bridgeDirtyTimer = 0f;
            _editorObjectsDirty = false;
            _editorObjectsDirtyTimer = 0f;
            _lastBridgeBytes = null;
            _lastEditorBytes = null;
            _knownLinks.Clear();
            _lastSentGhosts.Clear();
            _lastSentGhostsEmpty = true;
            _remoteGhosts.Clear();
            _activeWorldPings.Clear();
            _remoteEditFlashes.Clear();
            ForcedSteelTrackMode = BuildTrackMode.Auto;
            LastSyncedDriveDifficulty = 0;
        }

        public void NotifyLocalBridgeSlotLoaded()
        {
            if (!IsConnected || IsClientTransitioningLevel() || _awaitingInitialLevelSync) return;
            _lastBridgeBytes = null;
            _lastEditorBytes = null;
            _bridgeDirty = false;
            _bridgeDirtyTimer = 0f;
            _editorObjectsDirty = false;
            _editorObjectsDirtyTimer = 0f;
            SendCurrentBridgeAndEditorObjects(true);
        }

        public void NotifyHostEnteredLevel()
        {
            ForcedSteelTrackMode = BuildTrackMode.Auto;
            LastSyncedDriveDifficulty = 0;
            _lastBridgeBytes = null;
            _lastEditorBytes = null;
            _knownLinks.Clear();
            _lastSentGhosts.Clear();
            _lastSentGhostsEmpty = true;
            _activeWorldPings.Clear();
            _remoteEditFlashes.Clear();
            _hasPendingHashCheck = false;
            _pendingJoinPaused = false;
            _hostWasInPlayableLevel = true;

            if (!IsHost || !IsConnected) return;

            string lvl = GetCurrentLevelName();
            if (IsInPlayableLevel() && !string.IsNullOrEmpty(lvl))
            {
                _pendingSendLevelEnter = false;
                Transport.Send(PacketCodec.BuildEnterLevel(lvl));
                SendCurrentBridgeAndEditorObjects(true);
            }
            else
            {
                _pendingSendLevelEnter = true;
            }
        }

        public void NotifyHostExitedLevel()
        {
            ForcedSteelTrackMode = BuildTrackMode.Auto;
            _hostWasInPlayableLevel = false;
            _pendingSendLevelEnter = false;
            _bridgeDirty = false;
            _bridgeDirtyTimer = 0f;
            _editorObjectsDirty = false;
            _editorObjectsDirtyTimer = 0f;
            _lastBridgeBytes = null;
            _lastEditorBytes = null;
            _knownLinks.Clear();
            _lastSentGhosts.Clear();
            _lastSentGhostsEmpty = true;
            _remoteGhosts.Clear();
            _activeWorldPings.Clear();
            _remoteEditFlashes.Clear();
            _hasPendingHashCheck = false;
            _pendingJoinPaused = false;
            LastSyncedDriveDifficulty = 0;

            if (IsHost && IsConnected)
            {
                Transport.Send(PacketCodec.BuildEmpty(PacketType.ExitToMenu));
            }
        }

        public void NotifyClientFinishedLoadingLevel()
        {
            ForcedSteelTrackMode = BuildTrackMode.Auto;
            _isLoadingRemoteLevel = false;
            _lastBridgeBytes = null;
            _lastEditorBytes = null;
            _knownLinks.Clear();
            _lastSentGhosts.Clear();
            _lastSentGhostsEmpty = true;
            _activeWorldPings.Clear();
            _remoteEditFlashes.Clear();
            _hasPendingHashCheck = false;
            _bridgeDirty = false;
            _bridgeDirtyTimer = 0f;
            _editorObjectsDirty = false;
            _editorObjectsDirtyTimer = 0f;

            if (!IsClient || !IsConnected) return;

            if (!string.IsNullOrEmpty(_pendingEnterLevelName))
            {
                string currentLvl = GetCurrentLevelName();
                if (!string.Equals(currentLvl, _pendingEnterLevelName, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                _pendingEnterLevelName = null;
            }

            _awaitingInitialLevelSync = true;
            _awaitingSyncTimer = 0f;
            _awaitingSyncRetries = 0;
            Transport.Send(PacketCodec.BuildEmpty(PacketType.RequestSync));
        }

        public void NotifyLocalLevelStateChange(LevelState targetState, int difficulty, bool reset)
        {
            if (!IsConnected || IsApplyingRemoteState || IsClientTransitioningLevel() || _awaitingInitialLevelSync)
            {
                return;
            }

            if (targetState == LevelState.Drive)
            {
                LastSyncedDriveDifficulty = difficulty;
            }

            if (_bridgeDirty)
            {
                _bridgeDirty = false;
                _bridgeDirtyTimer = 0f;
                SendBridgeDelta();
            }
            if (_editorObjectsDirty)
            {
                _editorObjectsDirty = false;
                _editorObjectsDirtyTimer = 0f;
                SendCurrentEditorObjectsSnapshot(false);
            }

            Transport.Send(PacketCodec.BuildStateCommand((int)targetState, difficulty, reset));
        }

        private void HandlePeerConnected()
        {
            _lastError = string.Empty;
            _wasPeerConnected = true;
            PlayCoopAudioCue(1);
            CancelAutoReconnect();
            _manualDisconnectOrMismatch = false;
            IsSuppressingStateSync = false;
            AutoResyncCount = 0;
            _hasPendingHashCheck = false;
            _pendingJoinPaused = false;
            _lastHostLevelName = string.Empty;
            _remoteCursorStep = 0;
            _remoteCursorTimer = 0f;
            _remoteGhosts.Clear();
            _activeWorldPings.Clear();
            _remoteEditFlashes.Clear();
            _remoteCursorVisible = false;
            _remotePlayerName = "Friend";
            _lastBridgeBytes = null;
            _lastEditorBytes = null;
            _knownLinks.Clear();
            _lastSentGhosts.Clear();
            _lastSentGhostsEmpty = true;
            _lastSentCursorWorld = Vector2.negativeInfinity;
            _lastSentCursorHidden = false;

            List<string> unlockedTargets = null;
            List<string> unlockedPackages = null;
            string currentLevel = string.Empty;
            int lvlState = 0;
            int difficulty = 0;

            if (IsHost)
            {
                unlockedTargets = new List<string>();
                unlockedPackages = new List<string>();

                if (SingletonInitializationBehaviour<LevelPackageHandler>.DoesSingletonInstanceExist()
                    && SingletonInitializationBehaviour<TargetProfile>.DoesSingletonInstanceExist())
                {
                    LevelPackageHandler lph = SingletonInitializationBehaviour<LevelPackageHandler>.instance;
                    TargetProfile tp = SingletonInitializationBehaviour<TargetProfile>.instance;

                    List<ATargetInfo> allTargets = GetAllBuiltInTargets(lph);
                    if (allTargets != null)
                    {
                        for (int i = 0; i < allTargets.Count; i++)
                        {
                            ATargetInfo t = allTargets[i];
                            IProfileUnlockable unlockable = t as IProfileUnlockable;
                            if (t != null && unlockable != null && !string.IsNullOrEmpty(t.name) && tp.IsTargetUnlocked(unlockable))
                            {
                                unlockedTargets.Add(t.name);
                            }
                        }
                    }

                    if (lph.levelPackages != null)
                    {
                        for (int i = 0; i < lph.levelPackages.Count; i++)
                        {
                            PackageInfo pkg = lph.levelPackages[i];
                            if (pkg != null && !string.IsNullOrEmpty(pkg.name) && tp.IsLevelPackageUnlocked(pkg))
                            {
                                unlockedPackages.Add(pkg.name);
                            }
                        }
                    }
                }

                if (IsInPlayableLevel())
                {
                    currentLevel = GetCurrentLevelName();
                    if (SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist())
                    {
                        lvlState = (int)SingletonInitializationBehaviour<LevelStateManager>.instance.state;
                    }
                    if (SingletonInitializationBehaviour<LevelController>.DoesSingletonInstanceExist())
                    {
                        difficulty = (int)SingletonInitializationBehaviour<LevelController>.instance.currentDifficulty;
                    }
                }
            }

            Transport.Send(PacketCodec.BuildHello(
                GetEffectivePlayerName(),
                IsHost,
                unlockedTargets,
                unlockedPackages,
                currentLevel,
                lvlState,
                difficulty));
            Transport.Send(PacketCodec.BuildPlayerName(GetEffectivePlayerName()));

            if (IsHost && !string.IsNullOrEmpty(currentLevel))
            {
                bool needReset = lvlState == (int)LevelState.Simulate || lvlState == (int)LevelState.Drive;
                SendCurrentBridgeAndEditorObjects(true);
                Transport.Send(PacketCodec.BuildStateCommand(lvlState, difficulty, needReset));
                Transport.Send(PacketCodec.BuildSimSpeed(CurrentSimulationSpeed));
            }
            else if (IsHost)
            {
                Transport.Send(PacketCodec.BuildSimSpeed(CurrentSimulationSpeed));
            }

            if (_localCursorPngFrames != null && _localCursorPngFrames.Length > 0)
            {
                SendLocalCursorIcon();
            }
        }

        private void HandlePeerDisconnected(string reason)
        {
            _lastError = reason ?? string.Empty;
            if (_wasPeerConnected || Transport.LastDisconnectWasUnexpected)
            {
                PlayCoopAudioCue(2);
            }
            _wasPeerConnected = false;
            ShowToast(string.IsNullOrEmpty(reason) ? "Disconnected" : reason, new Color(1f, 0.42f, 0.35f, 1f), 3.0f);
            IsSuppressingStateSync = false;
            AutoResyncCount = 0;
            _hasPendingHashCheck = false;
            _pendingJoinPaused = false;
            _lastHostLevelName = string.Empty;
            _remoteCursorStep = 0;
            _remoteCursorTimer = 0f;
            _remoteCursorVisible = false;
            _remotePlayerName = "Friend";
            _remoteGhosts.Clear();
            _activeWorldPings.Clear();
            _remoteEditFlashes.Clear();
            DestroyFrames(ref _remoteCursorFrames);
            _remoteCursorSeq = null;
            _remoteCursorDurations = null;

            _pendingEnterLevelName = null;
            _pendingExitToMenu = false;
            _awaitingInitialLevelSync = false;
            _awaitingSyncTimer = 0f;
            _awaitingSyncRetries = 0;
            _isLoadingRemoteLevel = false;
            _pendingSendLevelEnter = false;
            _pendingInitialLevelState = -1;
            _bridgeDirty = false;
            _bridgeDirtyTimer = 0f;
            _editorObjectsDirty = false;
            _editorObjectsDirtyTimer = 0f;
            _lastBridgeBytes = null;
            _lastEditorBytes = null;
            _knownLinks.Clear();
            _lastSentGhosts.Clear();
            _lastSentGhostsEmpty = true;
            _lastSentCursorWorld = Vector2.negativeInfinity;
            _lastSentCursorHidden = false;
            ForcedSteelTrackMode = BuildTrackMode.Auto;

            if (IsClient || Transport.Role == CoopRole.None)
            {
                _hostUnlockedTargets.Clear();
                _hostUnlockedPackages.Clear();
            }

            bool canAutoReconnect = !_manualDisconnectOrMismatch
                && Transport.LastDisconnectWasUnexpected
                && !IsHost
                && (Plugin.CfgAutoReconnect == null || Plugin.CfgAutoReconnect.Value)
                && !string.IsNullOrEmpty(_autoReconnectIp)
                && _autoReconnectPort >= 1 && _autoReconnectPort <= 65535;

            if (canAutoReconnect)
            {
                if (!_autoReconnectActive)
                {
                    _autoReconnectActive = true;
                    _autoReconnectAttempt = 0;
                    _autoReconnectNextTime = Time.unscaledTime + 1f;
                }
                else if (_autoReconnectAttempt < MaxAutoReconnectAttempts)
                {
                    float delay = (float)(1 << Math.Min(_autoReconnectAttempt, 3));
                    _autoReconnectNextTime = Time.unscaledTime + delay;
                }
                else
                {
                    _autoReconnectActive = false;
                    _lastError = "Auto-reconnect failed after " + MaxAutoReconnectAttempts + " attempts";
                }
            }
            else if (_manualDisconnectOrMismatch)
            {
                CancelAutoReconnect();
            }
            _manualDisconnectOrMismatch = false;
        }

        private void HandlePacketReceived(PacketType type, BinaryReader br)
        {
            try
            {
                switch (type)
                {
                    case PacketType.Hello:
                        {
                            int protoVer;
                            string peerName;
                            bool peerIsHost;
                            List<string> targets;
                            List<string> packages;
                            string hostLevel;
                            int hostState;
                            int hostDiff;
                            PacketCodec.ReadHello(br, out protoVer, out peerName, out peerIsHost,
                                out targets, out packages, out hostLevel, out hostState, out hostDiff);

                            if (protoVer != PacketCodec.ProtocolVersion)
                            {
                                string err = string.Format("Protocol mismatch ({0} != {1})", protoVer, PacketCodec.ProtocolVersion);
                                _lastError = err;
                                _manualDisconnectOrMismatch = true;
                                CancelAutoReconnect();
                                Transport.Stop();
                                HandlePeerDisconnected(err);
                                return;
                            }

                            if (peerIsHost == IsHost)
                            {
                                string err = "Role mismatch (both peers configured as " + (IsHost ? "Host" : "Client") + ")";
                                _lastError = err;
                                _manualDisconnectOrMismatch = true;
                                CancelAutoReconnect();
                                Transport.Stop();
                                HandlePeerDisconnected(err);
                                return;
                            }

                            _remotePlayerName = string.IsNullOrEmpty(peerName) ? "Friend" : peerName;
                            ShowToast(_remotePlayerName + " connected", GetRemoteRoleColor(), 2.5f);

                            if (IsClient)
                            {
                                _hostUnlockedTargets.Clear();
                                if (targets != null)
                                {
                                    for (int i = 0; i < targets.Count; i++)
                                    {
                                        _hostUnlockedTargets.Add(targets[i]);
                                    }
                                }

                                _hostUnlockedPackages.Clear();
                                if (packages != null)
                                {
                                    for (int i = 0; i < packages.Count; i++)
                                    {
                                        _hostUnlockedPackages.Add(packages[i]);
                                    }
                                }

                                if (!string.IsNullOrEmpty(hostLevel))
                                {
                                    _lastHostLevelName = hostLevel;
                                    _pendingExitToMenu = false;
                                    _pendingInitialLevelState = hostState;
                                    _pendingInitialDifficulty = hostDiff;
                                    _pendingJoinPaused = (LevelState)hostState == LevelState.Pause;
                                    _hostUnlockedTargets.Add(hostLevel);

                                    if (IsInPlayableLevel() && string.Equals(GetCurrentLevelName(), hostLevel, StringComparison.OrdinalIgnoreCase))
                                    {
                                        _pendingEnterLevelName = null;
                                        _awaitingInitialLevelSync = true;
                                        _awaitingSyncTimer = 0f;
                                        _awaitingSyncRetries = 0;
                                        Transport.Send(PacketCodec.BuildEmpty(PacketType.RequestSync));
                                    }
                                    else
                                    {
                                        _pendingEnterLevelName = hostLevel;
                                        _awaitingInitialLevelSync = true;
                                        _awaitingSyncTimer = 0f;
                                        _awaitingSyncRetries = 0;
                                    }
                                }
                                else if (IsInPlayableLevel() || _isLoadingRemoteLevel)
                                {
                                    _lastHostLevelName = string.Empty;
                                    _pendingEnterLevelName = null;
                                    _awaitingInitialLevelSync = false;
                                    _pendingInitialLevelState = -1;
                                    _pendingJoinPaused = false;
                                    _pendingExitToMenu = true;
                                    ClientExitToMenu();
                                }
                                else
                                {
                                    _lastHostLevelName = string.Empty;
                                    _pendingJoinPaused = false;
                                }
                            }
                            else if (IsHost && IsInPlayableLevel())
                            {
                                SendCurrentBridgeAndEditorObjects(true);
                                int curState = SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist()
                                    ? (int)SingletonInitializationBehaviour<LevelStateManager>.instance.state
                                    : 0;
                                int curDiff = SingletonInitializationBehaviour<LevelController>.DoesSingletonInstanceExist()
                                    ? (int)SingletonInitializationBehaviour<LevelController>.instance.currentDifficulty
                                    : 0;
                                bool needReset = curState == (int)LevelState.Simulate || curState == (int)LevelState.Drive;
                                Transport.Send(PacketCodec.BuildStateCommand(curState, curDiff, needReset));
                                Transport.Send(PacketCodec.BuildSimSpeed(CurrentSimulationSpeed));
                            }
                            break;
                        }

                    case PacketType.EnterLevel:
                        {
                            string levelName = br.ReadString();
                            if (!IsClient || string.IsNullOrEmpty(levelName)) return;

                            _lastHostLevelName = levelName;
                            _pendingExitToMenu = false;
                            _pendingInitialLevelState = -1;
                            _pendingJoinPaused = false;
                            _hostUnlockedTargets.Add(levelName);

                            if (IsInPlayableLevel() && string.Equals(GetCurrentLevelName(), levelName, StringComparison.OrdinalIgnoreCase))
                            {
                                _pendingEnterLevelName = null;
                                _awaitingInitialLevelSync = true;
                                _awaitingSyncTimer = 0f;
                                _awaitingSyncRetries = 0;
                                Transport.Send(PacketCodec.BuildEmpty(PacketType.RequestSync));
                            }
                            else
                            {
                                _pendingEnterLevelName = levelName;
                                _awaitingInitialLevelSync = true;
                                _awaitingSyncTimer = 0f;
                                _awaitingSyncRetries = 0;
                            }
                            break;
                        }

                    case PacketType.ExitToMenu:
                        {
                            if (!IsClient) return;
                            _lastHostLevelName = string.Empty;
                            _pendingEnterLevelName = null;
                            _awaitingInitialLevelSync = false;
                            _awaitingSyncTimer = 0f;
                            _awaitingSyncRetries = 0;
                            _isLoadingRemoteLevel = false;
                            _pendingInitialLevelState = -1;
                            _pendingJoinPaused = false;
                            _hasPendingHashCheck = false;
                            _bridgeDirty = false;
                            _bridgeDirtyTimer = 0f;
                            _editorObjectsDirty = false;
                            _editorObjectsDirtyTimer = 0f;
                            _pendingExitToMenu = true;
                            ClientExitToMenu();
                            break;
                        }

                    case PacketType.RequestSync:
                        {
                            if (!IsInPlayableLevel()) return;
                            SendCurrentBridgeAndEditorObjects(true);
                            if (SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist())
                            {
                                LevelStateManager lsm = SingletonInitializationBehaviour<LevelStateManager>.instance;
                                int diff = SingletonInitializationBehaviour<LevelController>.DoesSingletonInstanceExist()
                                    ? (int)SingletonInitializationBehaviour<LevelController>.instance.currentDifficulty
                                    : 0;
                                int curSt = (int)lsm.state;
                                bool needReset = curSt == (int)LevelState.Simulate || curSt == (int)LevelState.Drive;
                                Transport.Send(PacketCodec.BuildStateCommand(curSt, diff, needReset));
                            }
                            Transport.Send(PacketCodec.BuildSimSpeed(CurrentSimulationSpeed));
                            break;
                        }

                    case PacketType.BridgeSnapshot:
                        {
                            int seq;
                            byte[] payload;
                            PacketCodec.ReadBytesPacket(br, out seq, out payload);
                            if (IsClientTransitioningLevel()) return;
                            _awaitingInitialLevelSync = false;
                            _awaitingSyncTimer = 0f;
                            _awaitingSyncRetries = 0;
                            ApplyRemoteBridgeBytes(payload);

                            if (_pendingInitialLevelState >= 0)
                            {
                                LevelState initialState = (LevelState)_pendingInitialLevelState;
                                int initialDiff = _pendingInitialDifficulty;
                                _pendingInitialLevelState = -1;
                                if (initialState == LevelState.Simulate || initialState == LevelState.Drive)
                                {
                                    ApplyRemoteStateCommand(initialState, initialDiff, true);
                                }
                            }
                            if (_pendingJoinPaused)
                            {
                                _pendingJoinPaused = false;
                                ApplyRemotePauseCommand(true, false);
                            }
                            break;
                        }

                    case PacketType.EditorObjectsSnapshot:
                        {
                            int seq;
                            byte[] payload;
                            PacketCodec.ReadBytesPacket(br, out seq, out payload);
                            if (IsClientTransitioningLevel()) return;
                            ApplyRemoteEditorObjectsBytes(payload);
                            break;
                        }

                    case PacketType.StateCommand:
                        {
                            int st;
                            int diff;
                            bool reset;
                            PacketCodec.ReadStateCommand(br, out st, out diff, out reset);
                            if (IsClientTransitioningLevel()) return;
                            ApplyRemoteStateCommand((LevelState)st, diff, reset);
                            break;
                        }

                    case PacketType.CursorPos:
                        {
                            float wx;
                            float wy;
                            bool vis;
                            PacketCodec.ReadCursorPos(br, out wx, out wy, out vis);
                            if (float.IsNaN(wx) || float.IsInfinity(wx) || float.IsNaN(wy) || float.IsInfinity(wy))
                            {
                                vis = false;
                                wx = 0f;
                                wy = 0f;
                            }
                            Vector2 nextWorld = new Vector2(wx, wy);
                            if (!_remoteCursorVisible && vis)
                            {
                                _remoteCursorDisplayWorld = nextWorld;
                            }
                            _remoteCursorWorld = nextWorld;
                            _remoteCursorVisible = vis;
                            _remoteCursorLastSeenTime = Time.unscaledTime;
                            break;
                        }

                    case PacketType.PlayerName:
                        {
                            string pName = PacketCodec.ReadPlayerName(br);
                            if (!string.IsNullOrEmpty(pName))
                            {
                                _remotePlayerName = pName;
                            }
                            break;
                        }

                    case PacketType.WorldPing:
                        {
                            float wx;
                            float wy;
                            PacketCodec.ReadWorldPing(br, out wx, out wy);
                            if (!float.IsNaN(wx) && !float.IsInfinity(wx) && !float.IsNaN(wy) && !float.IsInfinity(wy))
                            {
                                AddWorldPing(new Vector2(wx, wy), _remotePlayerName, false);
                                PlayCoopAudioCue(0);
                            }
                            break;
                        }

                    case PacketType.PauseCommand:
                        {
                            bool paused;
                            bool reset;
                            PacketCodec.ReadPauseCommand(br, out paused, out reset);
                            if (IsClientTransitioningLevel()) return;
                            ApplyRemotePauseCommand(paused, reset);
                            break;
                        }

                    case PacketType.BridgeDelta:
                        {
                            List<LinkRecord> added;
                            List<LinkRecord> removed;
                            int expectedLinkCount;
                            uint stateHash;
                            PacketCodec.ReadBridgeDelta(br, out added, out removed, out expectedLinkCount, out stateHash);
                            if (IsClientTransitioningLevel() || _awaitingInitialLevelSync) return;
                            ApplyRemoteBridgeDelta(added, removed, expectedLinkCount, stateHash);
                            break;
                        }

                    case PacketType.CursorIcon:
                        {
                            List<byte[]> frames;
                            List<int> seqList;
                            List<float> durations;
                            int sz;
                            float hx;
                            float hy;
                            PacketCodec.ReadCursorIcon(br, out frames, out seqList, out durations, out sz, out hx, out hy);
                            ApplyRemoteCursorIcon(frames, seqList, durations, sz, hx, hy);
                            break;
                        }

                    case PacketType.BuildPreview:
                        {
                            List<GhostLinkRecord> links;
                            PacketCodec.ReadBuildPreview(br, out links);
                            _remoteGhosts = links ?? new List<GhostLinkRecord>();
                            _remoteGhostsLastSeenTime = Time.unscaledTime;
                            break;
                        }

                    case PacketType.SimSpeed:
                        {
                            int speed = PacketCodec.ReadSimSpeed(br);
                            SetSimulationSpeed(speed, false);
                            break;
                        }
                }
            }
            catch (Exception ex)
            {
                _lastError = "Packet error (" + type + "): " + ex.Message;
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("HandlePacketReceived (" + type + ") error: " + ex);
                }
            }
        }

        public void SendCurrentBridgeAndEditorObjects(bool forceSend)
        {
            SendCurrentBridgeSnapshot(forceSend);
            SendCurrentEditorObjectsSnapshot(forceSend);
        }

        public void SendCurrentBridgeSnapshot(bool forceSend)
        {
            if (!IsConnected || !SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
            {
                return;
            }

            try
            {
                BridgeController bc = SingletonInitializationBehaviour<BridgeController>.instance;
                bool usedStored = false;
                SerializedBridge sb = bc.isSimulationRunning ? bc.GetStoredBridgeForSerialization() : null;
                if (sb != null)
                {
                    usedStored = true;
                }
                else
                {
                    List<BridgeLink> liveLinks = bc._GetLinkList(false);
                    sb = new SerializedBridge();
                    sb.version = (SerializedBridge.BridgeVersion)1;
                    if (liveLinks != null)
                    {
                        for (int i = 0; i < liveLinks.Count; i++)
                        {
                            BridgeLink l = liveLinks[i];
                            if (l != null)
                            {
                                SerializedBridgeLink sbl = l.GetSerializedBridgeLink();
                                if (sbl != null)
                                {
                                    sb.links.Add(sbl);
                                }
                            }
                        }
                    }
                }

                byte[] bytes;
                if (!BridgeSerializer.SerializeBridge(out bytes, sb) || bytes == null)
                {
                    return;
                }

                if (!forceSend && BytesEqual(bytes, _lastBridgeBytes))
                {
                    return;
                }

                _lastBridgeBytes = bytes;
                _knownLinks = usedStored ? CaptureSerializedLinks(bc, sb) : CaptureCurrentLinks(bc);
                _txSeq++;
                Transport.Send(PacketCodec.BuildBytesPacket(PacketType.BridgeSnapshot, _txSeq, bytes));
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("SendCurrentBridgeSnapshot failed: " + ex);
                }
            }
        }

        private void SendBridgeDelta()
        {
            if (!IsConnected || !SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
            {
                return;
            }

            try
            {
                BridgeController bc = SingletonInitializationBehaviour<BridgeController>.instance;
                List<LinkRecord> current = CaptureCurrentLinks(bc);

                List<LinkRecord> remainingKnown = new List<LinkRecord>(_knownLinks);
                List<LinkRecord> added = new List<LinkRecord>();

                for (int i = 0; i < current.Count; i++)
                {
                    LinkRecord cur = current[i];
                    int foundIdx = -1;
                    for (int j = 0; j < remainingKnown.Count; j++)
                    {
                        if (LinksMatch(remainingKnown[j], cur, true))
                        {
                            foundIdx = j;
                            break;
                        }
                    }

                    if (foundIdx >= 0)
                    {
                        int lastIdx = remainingKnown.Count - 1;
                        remainingKnown[foundIdx] = remainingKnown[lastIdx];
                        remainingKnown.RemoveAt(lastIdx);
                    }
                    else
                    {
                        added.Add(cur);
                    }
                }

                _knownLinks = current;
                _lastBridgeBytes = null;

                if (added.Count == 0 && remainingKnown.Count == 0)
                {
                    return;
                }

                uint stateHash = ComputeBridgeStateHash(current);
                _lastLocalDeltaTime = Time.unscaledTime;
                _hasPendingHashCheck = false;
                Transport.Send(PacketCodec.BuildBridgeDelta(added, remainingKnown, current.Count, stateHash));
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("SendBridgeDelta failed: " + ex);
                }
            }
        }

        private void ApplyRemoteBridgeDelta(List<LinkRecord> added, List<LinkRecord> removed, int expectedLinkCount, uint stateHash)
        {
            if (IsClientTransitioningLevel() || !SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
            {
                return;
            }

            try
            {
                BridgeController bc = SingletonInitializationBehaviour<BridgeController>.instance;

                if (SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist())
                {
                    LevelState st = SingletonInitializationBehaviour<LevelStateManager>.instance.state;
                    if (st != LevelState.Build && st != LevelState.BuildWithPortals)
                    {
                        bool needReset = st != LevelState.Pause || bc.isSimulationRunning;
                        IsApplyingRemoteState = true;
                        try
                        {
                            SingletonInitializationBehaviour<LevelStateManager>.instance.BuildMode(needReset);
                        }
                        finally
                        {
                            IsApplyingRemoteState = false;
                        }
                    }
                }

                IsApplyingRemoteBridge = true;
                int unplacedCount = 0;
                int finalLinkCount = 0;
                uint finalHash = 0u;
                try
                {
                    JointMoverControlOverride ov = GetJointMoverControlOverride(bc);
                    if (ov != null && ov.isJointMoverInControl)
                    {
                        JointMover jm = GetJointMover(bc);
                        if (jm != null)
                        {
                            jm.AbortMove();
                        }
                    }

                    List<BridgeLink> rawLiveLinks = bc._GetLinkList(false);
                    int initialCap = rawLiveLinks != null ? rawLiveLinks.Count : 0;
                    List<BridgeLink> snapLinks = new List<BridgeLink>(initialCap);
                    List<LinkRecord> snapRecs = new List<LinkRecord>(initialCap);
                    if (rawLiveLinks != null)
                    {
                        for (int i = 0; i < rawLiveLinks.Count; i++)
                        {
                            LinkRecord rec;
                            if (TryToRecord(rawLiveLinks[i], out rec))
                            {
                                snapLinks.Add(rawLiveLinks[i]);
                                snapRecs.Add(rec);
                            }
                        }
                    }

                    bool changed = false;
                    if (removed != null)
                    {
                        JointMover jm = GetJointMover(bc);
                        for (int i = 0; i < removed.Count; i++)
                        {
                            LinkRecord rem = removed[i];
                            int matchIdx = FindMatchingRecordIndex(snapRecs, rem, true);
                            if (matchIdx < 0)
                            {
                                matchIdx = FindMatchingRecordIndex(snapRecs, rem, false);
                            }
                            if (matchIdx >= 0)
                            {
                                BridgeLink match = snapLinks[matchIdx];
                                int lastIdx = snapLinks.Count - 1;
                                snapLinks[matchIdx] = snapLinks[lastIdx];
                                snapLinks.RemoveAt(lastIdx);
                                snapRecs[matchIdx] = snapRecs[lastIdx];
                                snapRecs.RemoveAt(lastIdx);

                                if (jm != null && jm.CurrentMovementContainsLink(match))
                                {
                                    jm.AbortMove();
                                }
                                bc.RemoveLink(match, false);
                                match.DestroyElement(false);
                                RecordRemoteEditFlash(new Vector2(rem.FromX, rem.FromY), new Vector2(rem.ToX, rem.ToY), false);
                                changed = true;
                            }
                            RemoveFromKnownLinks(rem);
                        }
                    }

                    if (added != null && added.Count > 0)
                    {
                        List<LinkRecord> pendingAdd = new List<LinkRecord>(added);
                        int maxPasses = Math.Min(16, pendingAdd.Count);
                        for (int pass = 0; pass < maxPasses && pendingAdd.Count > 0; pass++)
                        {
                            bool passProgress = false;
                            List<LinkRecord> nextPending = new List<LinkRecord>();
                            for (int i = 0; i < pendingAdd.Count; i++)
                            {
                                LinkRecord add = pendingAdd[i];
                                if (FindMatchingRecordIndex(snapRecs, add, true) >= 0)
                                {
                                    AddToKnownLinksIfMissing(add);
                                    continue;
                                }

                                BridgeLink created = bc.AddLink(
                                    add.Type,
                                    new Vector2(add.FromX, add.FromY),
                                    new Vector2(add.ToX, add.ToY),
                                    add.TrackMode,
                                    false,
                                    false,
                                    true,
                                    false,
                                    null);
                                if (created != null)
                                {
                                    LinkRecord createdRec;
                                    if (!TryToRecord(created, out createdRec))
                                    {
                                        createdRec = add;
                                    }
                                    snapLinks.Add(created);
                                    snapRecs.Add(createdRec);
                                    AddToKnownLinksIfMissing(createdRec);
                                    RecordRemoteEditFlash(new Vector2(createdRec.FromX, createdRec.FromY), new Vector2(createdRec.ToX, createdRec.ToY), true);
                                    changed = true;
                                    passProgress = true;
                                }
                                else
                                {
                                    nextPending.Add(add);
                                }
                            }
                            pendingAdd = nextPending;
                            if (!passProgress)
                            {
                                break;
                            }
                        }
                        unplacedCount = pendingAdd.Count;
                    }

                    if (changed)
                    {
                        bc.FireBridgeChangedEvent(true);
                    }
                    _lastBridgeBytes = null;
                    finalLinkCount = snapRecs.Count;
                    finalHash = ComputeBridgeStateHash(snapRecs);
                }
                finally
                {
                    IsApplyingRemoteBridge = false;
                }

                if (unplacedCount > 0 && !_bridgeDirty)
                {
                    _hasPendingHashCheck = false;
                    if (Time.unscaledTime - _lastAutoResyncTime >= 1.0f)
                    {
                        _lastAutoResyncTime = Time.unscaledTime;
                        AutoResyncCount++;
                        Transport.Send(PacketCodec.BuildEmpty(PacketType.RequestSync));
                        ShowToast("Auto-resynced bridge (#" + AutoResyncCount + ")", new Color(1f, 0.8f, 0.25f, 1f), 2.5f);
                        if (Plugin.Log != null)
                        {
                            Plugin.Log.LogInfo(string.Format(
                                "Bridge delta unplaced links (unplaced={0}, count={1}/{2}, hash={3:X8}/{4:X8}); auto-resync #{5}.",
                                unplacedCount, finalLinkCount, expectedLinkCount, finalHash, stateHash, AutoResyncCount));
                        }
                    }
                }
                else
                {
                    _lastRemoteDeltaTime = Time.unscaledTime;
                    _expectedRemoteLinkCount = expectedLinkCount;
                    _expectedRemoteStateHash = stateHash;
                    _hasPendingHashCheck = true;
                }
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("ApplyRemoteBridgeDelta failed: " + ex);
                }
            }
        }

        private static int FindMatchingRecordIndex(List<LinkRecord> recs, LinkRecord target, bool matchTrackMode)
        {
            if (recs == null) return -1;
            for (int i = 0; i < recs.Count; i++)
            {
                if (LinksMatch(recs[i], target, matchTrackMode))
                {
                    return i;
                }
            }
            return -1;
        }

        private static List<LinkRecord> CaptureSerializedLinks(BridgeController bc, SerializedBridge sb)
        {
            List<LinkRecord> list = new List<LinkRecord>();
            if (sb == null || sb.links == null) return list;

            for (int i = 0; i < sb.links.Count; i++)
            {
                SerializedBridgeLink sbl = sb.links[i];
                if (sbl == null) continue;
                LinkRecord rec = new LinkRecord();
                rec.Type = sbl.linkType;
                rec.FromX = sbl.posFrom.x;
                rec.FromY = sbl.posFrom.y;
                rec.ToX = sbl.posTo.x;
                rec.ToY = sbl.posTo.y;
                bool isTrack = bc != null ? bc.IsTrackLink(sbl) : (sbl.isTrack == BuildTrackMode.Track);
                rec.TrackMode = isTrack ? BuildTrackMode.Track : BuildTrackMode.NoTrack;
                list.Add(rec);
            }
            return list;
        }

        private static uint ComputeBridgeStateHash(IList<LinkRecord> links)
        {
            if (links == null || links.Count == 0) return 0u;
            uint xorAcc = 0u;
            uint sumAcc = 0u;
            for (int i = 0; i < links.Count; i++)
            {
                LinkRecord r = links[i];
                int qx0 = Mathf.RoundToInt(r.FromX * 50f);
                int qy0 = Mathf.RoundToInt(r.FromY * 50f);
                int qx1 = Mathf.RoundToInt(r.ToX * 50f);
                int qy1 = Mathf.RoundToInt(r.ToY * 50f);
                if (qx0 > qx1 || (qx0 == qx1 && qy0 > qy1))
                {
                    int tx = qx0; qx0 = qx1; qx1 = tx;
                    int ty = qy0; qy0 = qy1; qy1 = ty;
                }

                uint h = 2166136261u;
                h = (h ^ (uint)r.Type) * 16777619u;
                h = (h ^ (uint)r.TrackMode) * 16777619u;
                h = (h ^ (uint)qx0) * 16777619u;
                h = (h ^ (uint)qy0) * 16777619u;
                h = (h ^ (uint)qx1) * 16777619u;
                h = (h ^ (uint)qy1) * 16777619u;

                xorAcc ^= h;
                sumAcc += h;
            }
            return xorAcc ^ (sumAcc * 16777619u);
        }

        private void RemoveFromKnownLinks(LinkRecord rem)
        {
            for (int i = 0; i < _knownLinks.Count; i++)
            {
                if (LinksMatch(_knownLinks[i], rem, true))
                {
                    _knownLinks.RemoveAt(i);
                    return;
                }
            }
            for (int i = 0; i < _knownLinks.Count; i++)
            {
                if (LinksMatch(_knownLinks[i], rem, false))
                {
                    _knownLinks.RemoveAt(i);
                    return;
                }
            }
        }

        private void AddToKnownLinksIfMissing(LinkRecord add)
        {
            for (int i = 0; i < _knownLinks.Count; i++)
            {
                if (LinksMatch(_knownLinks[i], add, true))
                {
                    return;
                }
            }
            _knownLinks.Add(add);
        }

        private static BridgeLink FindMatchingLink(List<BridgeLink> links, LinkRecord target, bool matchTrackMode)
        {
            if (links == null) return null;
            for (int i = 0; i < links.Count; i++)
            {
                BridgeLink l = links[i];
                LinkRecord rec;
                if (TryToRecord(l, out rec) && LinksMatch(rec, target, matchTrackMode))
                {
                    return l;
                }
            }
            return null;
        }

        private static List<LinkRecord> CaptureCurrentLinks(BridgeController bc)
        {
            List<LinkRecord> list = new List<LinkRecord>();
            if (bc == null) return list;
            List<BridgeLink> links = bc._GetLinkList(false);
            if (links == null) return list;

            for (int i = 0; i < links.Count; i++)
            {
                LinkRecord rec;
                if (TryToRecord(links[i], out rec))
                {
                    list.Add(rec);
                }
            }
            return list;
        }

        private static bool TryToRecord(BridgeLink link, out LinkRecord record)
        {
            record = new LinkRecord();
            if (link == null || link.GetJoint(0) == null || link.GetJoint(1) == null)
            {
                return false;
            }
            Vector2 p0 = link.GetJointPosition(0);
            Vector2 p1 = link.GetJointPosition(1);
            record.Type = link.LinkType;
            record.FromX = p0.x;
            record.FromY = p0.y;
            record.ToX = p1.x;
            record.ToY = p1.y;
            record.TrackMode = link.IsTrack ? BuildTrackMode.Track : BuildTrackMode.NoTrack;
            return true;
        }

        private static bool LinksMatch(LinkRecord a, LinkRecord b, bool matchTrackMode)
        {
            if (a.Type != b.Type) return false;
            if (matchTrackMode && a.TrackMode != b.TrackMode) return false;

            const float eps = 0.0025f;
            float d00 = (a.FromX - b.FromX) * (a.FromX - b.FromX) + (a.FromY - b.FromY) * (a.FromY - b.FromY);
            float d11 = (a.ToX - b.ToX) * (a.ToX - b.ToX) + (a.ToY - b.ToY) * (a.ToY - b.ToY);
            if (d00 <= eps && d11 <= eps) return true;

            float d01 = (a.FromX - b.ToX) * (a.FromX - b.ToX) + (a.FromY - b.ToY) * (a.FromY - b.ToY);
            float d10 = (a.ToX - b.FromX) * (a.ToX - b.FromX) + (a.ToY - b.FromY) * (a.ToY - b.FromY);
            return d01 <= eps && d10 <= eps;
        }

        private void ApplyRemoteBridgeBytes(byte[] bytes)
        {
            if (IsClientTransitioningLevel() || !SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
            {
                return;
            }
            if (bytes == null || bytes.Length == 0 || BytesEqual(bytes, _lastBridgeBytes))
            {
                return;
            }

            try
            {
                SerializedBridge sb;
                if (!BridgeSerializer.DeserializeBridge(bytes, out sb) || sb == null)
                {
                    return;
                }

                BridgeController bc = SingletonInitializationBehaviour<BridgeController>.instance;
                if (SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist())
                {
                    LevelState st = SingletonInitializationBehaviour<LevelStateManager>.instance.state;
                    if (st != LevelState.Build && st != LevelState.BuildWithPortals)
                    {
                        bool needReset = st != LevelState.Pause || bc.isSimulationRunning;
                        IsApplyingRemoteState = true;
                        try
                        {
                            SingletonInitializationBehaviour<LevelStateManager>.instance.BuildMode(needReset);
                        }
                        finally
                        {
                            IsApplyingRemoteState = false;
                        }
                    }
                }

                IsApplyingRemoteBridge = true;
                try
                {
                    JointMoverControlOverride ov = GetJointMoverControlOverride(bc);
                    if (ov != null && ov.isJointMoverInControl)
                    {
                        JointMover jm = GetJointMover(bc);
                        if (jm != null)
                        {
                            jm.AbortMove();
                        }
                    }

                    _lastBridgeBytes = bytes;
                    bc.SetBridgeFromSaveData(sb);
                    _knownLinks = CaptureCurrentLinks(bc);
                    _bridgeDirty = false;
                    _bridgeDirtyTimer = 0f;
                }
                finally
                {
                    IsApplyingRemoteBridge = false;
                }
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("ApplyRemoteBridgeBytes failed: " + ex);
                }
            }
        }

        public void SendCurrentEditorObjectsSnapshot(bool forceSend)
        {
            if (!IsConnected || !SingletonInitializationBehaviour<LevelEditorObjectRegistry>.DoesSingletonInstanceExist())
            {
                return;
            }

            try
            {
                SerializedLevelEditorObjects obj = SingletonInitializationBehaviour<LevelEditorObjectRegistry>.instance.GetSerializedBuildModeLevelEditorObjects();
                byte[] bytes;
                using (MemoryStream ms = new MemoryStream())
                {
                    SharedEditorSerializer.SerializeWithLengthPrefix(ms, obj, typeof(SerializedLevelEditorObjects), PrefixStyle.Base128, 0);
                    bytes = ms.ToArray();
                }

                if (!forceSend && BytesEqual(bytes, _lastEditorBytes))
                {
                    return;
                }

                _lastEditorBytes = bytes;
                _txSeq++;
                Transport.Send(PacketCodec.BuildBytesPacket(PacketType.EditorObjectsSnapshot, _txSeq, bytes));
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("SendCurrentEditorObjectsSnapshot failed: " + ex);
                }
            }
        }

        private void ApplyRemoteEditorObjectsBytes(byte[] bytes)
        {
            if (IsClientTransitioningLevel() || !SingletonInitializationBehaviour<LevelEditorObjectRegistry>.DoesSingletonInstanceExist())
            {
                return;
            }
            if (bytes == null || bytes.Length == 0 || BytesEqual(bytes, _lastEditorBytes))
            {
                return;
            }

            try
            {
                SerializedLevelEditorObjects deserialized;
                using (MemoryStream ms = new MemoryStream(bytes))
                {
                    deserialized = SharedEditorSerializer.DeserializeWithLengthPrefix(ms, null, typeof(SerializedLevelEditorObjects), PrefixStyle.Base128, 0) as SerializedLevelEditorObjects;
                }

                LevelEditorObjectAdder adder = UnityEngine.Object.FindFirstObjectByType<LevelEditorObjectAdder>();
                if (adder == null)
                {
                    return;
                }

                IsApplyingRemoteEditorObjects = true;
                try
                {
                    _lastEditorBytes = bytes;
                    SingletonInitializationBehaviour<LevelEditorObjectRegistry>.instance.DestroyAllBuildModeObjects();
                    if (deserialized != null)
                    {
                        adder.SetLevelEditorObjectsFromSavegame(deserialized);
                    }
                    _editorObjectsDirty = false;
                    _editorObjectsDirtyTimer = 0f;
                }
                finally
                {
                    IsApplyingRemoteEditorObjects = false;
                }
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("ApplyRemoteEditorObjectsBytes failed: " + ex);
                }
            }
        }

        private void ApplyRemotePauseCommand(bool paused, bool reset)
        {
            if (IsClientTransitioningLevel() || !SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist())
            {
                return;
            }

            try
            {
                LevelStateManager lsm = SingletonInitializationBehaviour<LevelStateManager>.instance;
                if (paused && lsm.state == LevelState.Pause) return;
                if (!paused && lsm.state != LevelState.Pause) return;

                IsApplyingRemoteState = true;
                try
                {
                    if (paused)
                    {
                        lsm.Pause();
                    }
                    else
                    {
                        lsm.UnPause(reset);
                    }
                    ShowToast((_remotePlayerName ?? "Friend") + (paused ? " paused" : " resumed"), GetRemoteRoleColor(), 2.0f);
                }
                finally
                {
                    IsApplyingRemoteState = false;
                }
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("ApplyRemotePauseCommand failed: " + ex);
                }
            }
        }

        private void ApplyRemoteStateCommand(LevelState targetState, int difficulty, bool reset)
        {
            if (IsClientTransitioningLevel() || !SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist())
            {
                return;
            }

            try
            {
                LevelStateManager lsm = SingletonInitializationBehaviour<LevelStateManager>.instance;
                int currentDiff = SingletonInitializationBehaviour<LevelController>.DoesSingletonInstanceExist()
                    ? (int)SingletonInitializationBehaviour<LevelController>.instance.currentDifficulty
                    : 0;

                bool targetIsBuild = targetState == LevelState.Build || targetState == LevelState.BuildWithPortals;
                bool currentIsBuild = lsm.state == LevelState.Build || lsm.state == LevelState.BuildWithPortals;
                bool sameState = targetState == lsm.state || (targetIsBuild && currentIsBuild);
                if (sameState && !reset && (targetState != LevelState.Drive || currentDiff == difficulty))
                {
                    return;
                }

                if (targetState == LevelState.Drive)
                {
                    LastSyncedDriveDifficulty = difficulty;
                }

                bool effectiveReset = reset;
                if (!effectiveReset && lsm.state != LevelState.Pause)
                {
                    if (targetIsBuild && !currentIsBuild)
                    {
                        effectiveReset = true;
                    }
                    else if (targetState == LevelState.Drive && (!sameState || currentDiff != difficulty))
                    {
                        effectiveReset = true;
                    }
                    else if (targetState == LevelState.Simulate && !sameState)
                    {
                        effectiveReset = true;
                    }
                }

                IsApplyingRemoteState = true;
                try
                {
                    if (targetState == LevelState.Build || targetState == LevelState.BuildWithPortals)
                    {
                        lsm.BuildMode(effectiveReset);
                        ShowToast((_remotePlayerName ?? "Friend") + " returned to Build", GetRemoteRoleColor(), 2.0f);
                    }
                    else if (targetState == LevelState.Simulate)
                    {
                        lsm.SimulationMode(effectiveReset);
                        ShowToast((_remotePlayerName ?? "Friend") + " started Test", GetRemoteRoleColor(), 2.0f);
                    }
                    else if (targetState == LevelState.Drive)
                    {
                        if (SingletonInitializationBehaviour<LevelController>.DoesSingletonInstanceExist())
                        {
                            SingletonInitializationBehaviour<LevelController>.instance.currentDifficulty = (SerializedLevel.Mode)difficulty;
                        }
                        lsm.DriveMode(effectiveReset);
                        ShowToast((_remotePlayerName ?? "Friend") + " started Drive", GetRemoteRoleColor(), 2.0f);
                    }
                }
                finally
                {
                    IsApplyingRemoteState = false;
                }
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("ApplyRemoteStateCommand failed: " + ex);
                }
            }
        }

        private bool TryClientEnterLevel(string levelName)
        {
            if (string.IsNullOrEmpty(levelName)) return true;
            if (!SingletonInitializationBehaviour<LevelPackageHandler>.DoesSingletonInstanceExist()
                || !SingletonInitializationBehaviour<TargetManager>.DoesSingletonInstanceExist()
                || !SingletonInitializationBehaviour<SceneFader>.DoesSingletonInstanceExist())
            {
                return false;
            }

            if (SingletonInitializationBehaviour<SceneFader>.instance.state != SceneFader.State.FadedIn)
            {
                return false;
            }

            if (SceneManager.GetActiveScene().name == "QuickLoadingScene")
            {
                return false;
            }

            LevelPackageHandler lph = SingletonInitializationBehaviour<LevelPackageHandler>.instance;
            ATargetInfo target = FindTargetByName(lph, levelName);
            if (target == null)
            {
                _lastError = "Level not found: " + levelName;
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogWarning(_lastError);
                }
                _awaitingInitialLevelSync = false;
                return true;
            }

            if (!string.IsNullOrEmpty(target.name))
            {
                _hostUnlockedTargets.Add(target.name);
            }
            PackageInfo pkg = lph.GetPackageFromTarget(target);
            if (pkg != null && !string.IsNullOrEmpty(pkg.name))
            {
                _hostUnlockedPackages.Add(pkg.name);
            }

            IsApplyingRemoteNavigation = true;
            try
            {
                _cachedViewCamera = null;
                _cachedBridgeBuilder = null;
                _lastBridgeBytes = null;
                _lastEditorBytes = null;
                _knownLinks.Clear();
                _lastSentGhosts.Clear();
                _lastSentGhostsEmpty = true;
                _remoteGhosts.Clear();
                _activeWorldPings.Clear();
                _remoteEditFlashes.Clear();
                _hasPendingHashCheck = false;
                ForcedSteelTrackMode = BuildTrackMode.Auto;
                _awaitingInitialLevelSync = true;
                _awaitingSyncTimer = 0f;
                _awaitingSyncRetries = 0;

                SceneState sceneState = UnityEngine.Object.FindFirstObjectByType<SceneState>();
                if (sceneState != null && sceneState.state == SceneState.State.Level)
                {
                    sceneState.state = SceneState.State.MainMenu;
                }

                lph.SelectTargetOnNextSceneLoad(target);
                SingletonInitializationBehaviour<TargetManager>.instance.SetSelectedTarget(target, 0f);
                lph.SelectTargetOnNextSceneLoad(target);
                SingletonInitializationBehaviour<SceneFader>.instance.LoadScene("QuickLoadingScene", true, -1f);
                _isLoadingRemoteLevel = true;
                return true;
            }
            catch (Exception ex)
            {
                _isLoadingRemoteLevel = false;
                _awaitingInitialLevelSync = false;
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("TryClientEnterLevel failed: " + ex);
                }
                return false;
            }
            finally
            {
                IsApplyingRemoteNavigation = false;
            }
        }

        private void ClientExitToMenu()
        {
            if (!SingletonInitializationBehaviour<SceneFader>.DoesSingletonInstanceExist())
            {
                _pendingExitToMenu = true;
                return;
            }

            string activeSceneName = SceneManager.GetActiveScene().name;
            if (activeSceneName == "MainMenu")
            {
                _pendingExitToMenu = false;
                return;
            }

            if (activeSceneName == "QuickLoadingScene"
                || SingletonInitializationBehaviour<SceneFader>.instance.state != SceneFader.State.FadedIn)
            {
                _pendingExitToMenu = true;
                return;
            }

            IsApplyingRemoteNavigation = true;
            try
            {
                _cachedViewCamera = null;
                _cachedBridgeBuilder = null;
                _pendingEnterLevelName = null;
                _pendingExitToMenu = false;
                _awaitingInitialLevelSync = false;
                _awaitingSyncTimer = 0f;
                _awaitingSyncRetries = 0;
                _isLoadingRemoteLevel = false;
                _pendingInitialLevelState = -1;
                _bridgeDirty = false;
                _bridgeDirtyTimer = 0f;
                _editorObjectsDirty = false;
                _editorObjectsDirtyTimer = 0f;
                _lastBridgeBytes = null;
                _lastEditorBytes = null;
                _knownLinks.Clear();
                _lastSentGhosts.Clear();
                _lastSentGhostsEmpty = true;
                _remoteGhosts.Clear();
                _activeWorldPings.Clear();
                _remoteEditFlashes.Clear();
                _hasPendingHashCheck = false;
                _pendingJoinPaused = false;
                ForcedSteelTrackMode = BuildTrackMode.Auto;
                LastSyncedDriveDifficulty = 0;

                SceneState sceneState = UnityEngine.Object.FindFirstObjectByType<SceneState>();
                if (sceneState != null && sceneState.state != SceneState.State.Level)
                {
                    sceneState.state = SceneState.State.Level;
                }

                SingletonInitializationBehaviour<SceneFader>.instance.LoadScene("QuickLoadingScene", true, -1f);
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("ClientExitToMenu failed: " + ex);
                }
            }
            finally
            {
                IsApplyingRemoteNavigation = false;
            }
        }

        private ViewCamera GetViewCamera()
        {
            if (_cachedViewCamera == null)
            {
                _cachedViewCamera = UnityEngine.Object.FindFirstObjectByType<ViewCamera>();
            }
            return _cachedViewCamera;
        }

        private void SelectMaterialPreset(int presetIndex)
        {
            if (_cachedBridgeBuilder == null)
            {
                _cachedBridgeBuilder = UnityEngine.Object.FindFirstObjectByType<BridgeBuilder>();
            }
            if (_cachedBridgeBuilder == null)
            {
                return;
            }

            BridgeLinkType targetType = presetIndex == 2 ? BridgeLinkType.Cable : BridgeLinkType.Steel;
            BuildTrackMode targetTrackMode = BuildTrackMode.Auto;
            if (presetIndex == 0)
            {
                targetTrackMode = BuildTrackMode.NoTrack;
            }
            else if (presetIndex == 1)
            {
                targetTrackMode = BuildTrackMode.Track;
            }

            if (SingletonInitializationBehaviour<TargetManager>.DoesSingletonInstanceExist())
            {
                BuiltInLevelTargetInfo info = SingletonInitializationBehaviour<TargetManager>.instance.SelectedTarget as BuiltInLevelTargetInfo;
                if (info != null && info.availableBridgeLinkMaterials != null && info.availableBridgeLinkMaterials.Count > 0)
                {
                    if (!info.availableBridgeLinkMaterials.Contains(targetType))
                    {
                        return;
                    }
                }
            }

            IsApplyingMaterialHotkey = true;
            try
            {
                ForcedSteelTrackMode = targetTrackMode;
                _cachedBridgeBuilder.SetCurrentBuildType(targetType);

                if (MethodIsPlacingElement != null && MethodUpdateBuildingElement != null)
                {
                    object placingObj = MethodIsPlacingElement.Invoke(_cachedBridgeBuilder, null);
                    if (placingObj is bool && (bool)placingObj)
                    {
                        MethodUpdateBuildingElement.Invoke(_cachedBridgeBuilder, null);
                    }
                }
            }
            finally
            {
                IsApplyingMaterialHotkey = false;
            }
        }

        private void SendLocalCursor()
        {
            if (!IsConnected) return;

            if (!IsInPlayableLevel() || !SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
            {
                if (!_lastSentCursorHidden)
                {
                    _lastSentCursorHidden = true;
                    _lastSentCursorWorld = Vector2.negativeInfinity;
                    _lastCursorKeepaliveTime = Time.unscaledTime;
                    Transport.Send(PacketCodec.BuildCursorPos(0f, 0f, false));
                }
                return;
            }

            Vector2 world2 = SingletonInitializationBehaviour<BridgeController>.instance.ScreenToPlane(Input.mousePosition);
            if (float.IsNaN(world2.x) || float.IsNaN(world2.y) || float.IsInfinity(world2.x) || float.IsInfinity(world2.y))
            {
                return;
            }

            if ((world2 - _lastSentCursorWorld).sqrMagnitude < 0.0001f
                && Time.unscaledTime - _lastCursorKeepaliveTime < 0.35f)
            {
                return;
            }

            _lastSentCursorHidden = false;
            _lastSentCursorWorld = world2;
            _lastCursorKeepaliveTime = Time.unscaledTime;
            Transport.Send(PacketCodec.BuildCursorPos(world2.x, world2.y, true));
        }

        private void SendLocalBuildPreview()
        {
            if (!IsConnected) return;

            _previewScratch.Clear();
            if (IsInPlayableLevel() && IsInBuildState() && SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
            {
                BridgeController bc = SingletonInitializationBehaviour<BridgeController>.instance;
                List<BridgeLink> previewLinks = bc._GetLinkList(true);
                if (previewLinks != null)
                {
                    for (int i = 0; i < previewLinks.Count && _previewScratch.Count < PacketCodec.MaxGhostLinks; i++)
                    {
                        BridgeLink l = previewLinks[i];
                        if (l == null || l.GetJoint(0) == null || l.GetJoint(1) == null) continue;
                        Vector2 p0 = l.GetJointPosition(0);
                        Vector2 p1 = l.GetJointPosition(1);
                        GhostLinkRecord gr = new GhostLinkRecord();
                        gr.Type = l.LinkType;
                        gr.IsTrack = l.IsTrack;
                        gr.IsValid = l.isValid;
                        gr.FromX = p0.x;
                        gr.FromY = p0.y;
                        gr.ToX = p1.x;
                        gr.ToY = p1.y;
                        _previewScratch.Add(gr);
                    }
                }
            }

            if (_previewScratch.Count == 0 && _lastSentGhostsEmpty)
            {
                return;
            }

            if (_previewScratch.Count > 0
                && Time.unscaledTime - _lastGhostsKeepaliveTime < 0.3f
                && GhostsEqual(_previewScratch, _lastSentGhosts))
            {
                return;
            }

            List<GhostLinkRecord> swap = _lastSentGhosts;
            _lastSentGhosts = _previewScratch;
            _previewScratch = swap;
            _lastSentGhostsEmpty = _lastSentGhosts.Count == 0;
            _lastGhostsKeepaliveTime = Time.unscaledTime;
            Transport.Send(PacketCodec.BuildBuildPreview(_lastSentGhosts));
        }

        private static bool GhostsEqual(List<GhostLinkRecord> a, List<GhostLinkRecord> b)
        {
            if (a == null || b == null) return a == b;
            if (a.Count != b.Count) return false;

            for (int i = 0; i < a.Count; i++)
            {
                GhostLinkRecord x = a[i];
                GhostLinkRecord y = b[i];
                if (x.Type != y.Type || x.IsTrack != y.IsTrack || x.IsValid != y.IsValid)
                {
                    return false;
                }
                float dx0 = x.FromX - y.FromX;
                float dy0 = x.FromY - y.FromY;
                float dx1 = x.ToX - y.ToX;
                float dy1 = x.ToY - y.ToY;
                if (dx0 * dx0 + dy0 * dy0 > 0.0004f || dx1 * dx1 + dy1 * dy1 > 0.0004f)
                {
                    return false;
                }
            }
            return true;
        }

        public void OnGUI()
        {
            GUI.depth = -1000;
            EnsureGuiStyles();
            DrawRemoteEditFlashes();
            DrawRemoteBuildPreview();
            DrawWorldPings();
            DrawRemoteCursor();
            DrawCoopStatusHud();

            if (!ShowWindow) return;

            Event ev = Event.current;
            if (ev != null && ev.type == EventType.MouseDown && !_windowRect.Contains(ev.mousePosition))
            {
                GUIUtility.keyboardControl = 0;
            }

            Rect closeBtnRect = new Rect(_windowRect.x + _windowRect.width - 28f, _windowRect.y + 4f, 22f, 20f);
            HandleWindowDrag(closeBtnRect);

            DrawWindowChrome(_windowRect, closeBtnRect);
            DrawWindowContents(_windowRect);

            if (ev != null
                && _windowRect.Contains(ev.mousePosition)
                && (ev.type == EventType.MouseDown || ev.type == EventType.MouseUp || ev.type == EventType.ScrollWheel))
            {
                ev.Use();
            }
        }

        private void EnsureGuiStyles()
        {
            if (_wrappedLabelStyle == null)
            {
                _wrappedLabelStyle = new GUIStyle(GUI.skin.label);
                _wrappedLabelStyle.wordWrap = true;
            }
            if (_headerLabelStyle == null)
            {
                _headerLabelStyle = new GUIStyle(GUI.skin.label);
                _headerLabelStyle.fontStyle = FontStyle.Bold;
                _headerLabelStyle.alignment = TextAnchor.MiddleLeft;
                _headerLabelStyle.normal.textColor = new Color(0.9f, 0.96f, 1f, 1f);
            }
            if (_smallLabelStyle == null)
            {
                _smallLabelStyle = new GUIStyle(GUI.skin.label);
                _smallLabelStyle.fontSize = 11;
                _smallLabelStyle.normal.textColor = new Color(0.75f, 0.85f, 0.92f, 1f);
            }
        }

        private void EnsureWindowBgTex()
        {
            if (_windowBgTex != null) return;
            _windowBgTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _windowBgTex.SetPixel(0, 0, Color.white);
            _windowBgTex.Apply(false, true);
        }

        private void EnsurePingRingTex()
        {
            if (_pingRingTex != null) return;
            const int sz = 64;
            Texture2D tex = new Texture2D(sz, sz, TextureFormat.RGBA32, false);
            Color32[] px = new Color32[sz * sz];
            float center = (sz - 1) * 0.5f;
            float outerR = sz * 0.48f;
            float innerR = sz * 0.38f;
            for (int y = 0; y < sz; y++)
            {
                float dy = y - center;
                for (int x = 0; x < sz; x++)
                {
                    float dx = x - center;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float a = 0f;
                    if (r >= innerR - 1.5f && r <= outerR + 1.5f)
                    {
                        float inFade = Mathf.Clamp01((r - (innerR - 1.5f)) / 1.5f);
                        float outFade = Mathf.Clamp01(((outerR + 1.5f) - r) / 1.5f);
                        a = Mathf.Min(inFade, outFade);
                    }
                    px[y * sz + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(a * 255f));
                }
            }
            tex.SetPixels32(px);
            tex.filterMode = FilterMode.Bilinear;
            tex.Apply(false, true);
            _pingRingTex = tex;
        }

        private void DrawWindowChrome(Rect r, Rect closeBtnRect)
        {
            EnsureWindowBgTex();
            Color prevColor = GUI.color;

            // Main dark background
            GUI.color = new Color(0.07f, 0.10f, 0.14f, 0.94f);
            GUI.DrawTexture(r, _windowBgTex);

            // Header bar
            GUI.color = new Color(0.10f, 0.16f, 0.22f, 0.98f);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 28f), _windowBgTex);

            // Thin Aperture border
            GUI.color = new Color(0f, 0.74f, 0.96f, 0.65f);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 2f), _windowBgTex);
            GUI.DrawTexture(new Rect(r.x, r.y + r.height - 1f, r.width, 1f), _windowBgTex);
            GUI.DrawTexture(new Rect(r.x, r.y, 1f, r.height), _windowBgTex);
            GUI.DrawTexture(new Rect(r.x + r.width - 1f, r.y, 1f, r.height), _windowBgTex);

            GUI.color = prevColor;

            KeyCode titleKey = Plugin.CfgToggleKey != null ? Plugin.CfgToggleKey.Value : KeyCode.F8;
            if (_cachedWindowTitle == null || _cachedToggleKeyForTitle != titleKey)
            {
                _cachedToggleKeyForTitle = titleKey;
                _cachedWindowTitle = "BCP LAN Co-op v" + Plugin.PluginVersion + " (" + titleKey + ")";
            }
            GUI.Label(new Rect(r.x + 10f, r.y + 3f, r.width - 44f, 22f), _cachedWindowTitle, _headerLabelStyle);

            if (GUI.Button(closeBtnRect, "X"))
            {
                ShowWindow = false;
                GUIUtility.keyboardControl = 0;
                _isDraggingWindow = false;
            }
        }

        private void HandleWindowDrag(Rect closeBtnRect)
        {
            Event ev = Event.current;
            if (ev == null) return;

            Rect headerRect = new Rect(_windowRect.x, _windowRect.y, _windowRect.width, 28f);
            if (ev.type == EventType.MouseDown && ev.button == 0 && headerRect.Contains(ev.mousePosition) && !closeBtnRect.Contains(ev.mousePosition))
            {
                _isDraggingWindow = true;
                _dragOffset = ev.mousePosition - new Vector2(_windowRect.x, _windowRect.y);
                ev.Use();
            }
            else if (ev.type == EventType.MouseDrag && _isDraggingWindow)
            {
                _windowRect.x = ev.mousePosition.x - _dragOffset.x;
                _windowRect.y = ev.mousePosition.y - _dragOffset.y;
                ClampWindowToScreen();
                ev.Use();
            }
            else if (ev.type == EventType.MouseUp && _isDraggingWindow)
            {
                _isDraggingWindow = false;
                ClampWindowToScreen();
                ev.Use();
            }
        }

        private void ClampWindowToScreen()
        {
            float maxX = Mathf.Max(0f, Screen.width - _windowRect.width);
            float maxY = Mathf.Max(0f, Screen.height - _windowRect.height);
            _windowRect.x = Mathf.Clamp(_windowRect.x, 0f, maxX);
            _windowRect.y = Mathf.Clamp(_windowRect.y, 0f, maxY);
        }

        private void RebuildCachedIpLabels()
        {
            int portVal = Plugin.CfgPort != null ? Plugin.CfgPort.Value : 27055;
            _cachedIpPort = portVal;
            int count = _cachedLanIps != null ? Math.Min(_cachedLanIps.Count, 4) : 0;
            _cachedIpRowLabels = new string[count];
            for (int i = 0; i < count; i++)
            {
                _cachedIpRowLabels[i] = _cachedLanIps[i] + ":" + portVal;
            }
        }

        private void ScanCursorPresets()
        {
            _availableCursorPresets.Clear();
            string pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
            if (string.IsNullOrEmpty(pluginDir)) return;

            AddCursorFilesFromDir(pluginDir);
            string cursorsSubDir = Path.Combine(pluginDir, "cursors");
            if (Directory.Exists(cursorsSubDir))
            {
                AddCursorFilesFromDir(cursorsSubDir);
            }

            _availableCursorPresets.Sort(StringComparer.OrdinalIgnoreCase);

            _cursorPresetIndex = -1;
            if (!string.IsNullOrEmpty(_loadedCursorPath))
            {
                for (int i = 0; i < _availableCursorPresets.Count; i++)
                {
                    if (string.Equals(_availableCursorPresets[i], _loadedCursorPath, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(Path.GetFileName(_availableCursorPresets[i]), Path.GetFileName(_loadedCursorPath), StringComparison.OrdinalIgnoreCase))
                    {
                        _cursorPresetIndex = i;
                        break;
                    }
                }
            }
        }

        private void AddCursorFilesFromDir(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return;
                string[] files = Directory.GetFiles(dir);
                for (int i = 0; i < files.Length; i++)
                {
                    string ext = Path.GetExtension(files[i]);
                    if (string.Equals(ext, ".ani", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ext, ".cur", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ext, ".ico", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ext, ".png", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(ext, ".jpg", StringComparison.OrdinalIgnoreCase))
                    {
                        _availableCursorPresets.Add(files[i]);
                    }
                }
            }
            catch
            {
            }
        }

        private void CycleCursorPreset()
        {
            if (_availableCursorPresets.Count == 0)
            {
                ScanCursorPresets();
            }
            if (_availableCursorPresets.Count == 0)
            {
                _lastError = "No cursor files found in BepInEx/plugins or plugins/cursors";
                return;
            }
            _cursorPresetIndex = (_cursorPresetIndex + 1) % _availableCursorPresets.Count;
            LoadLocalCursorIcon(_availableCursorPresets[_cursorPresetIndex], true, true);
        }

        private void DrawWindowContents(Rect r)
        {
            const float headerH = 28f;
            float viewH = Mathf.Max(120f, r.height - headerH);
            bool needScroll = _lastWindowContentHeight > viewH + 0.5f;

            float x;
            float w;
            float y;
            if (needScroll)
            {
                Rect viewRect = new Rect(r.x, r.y + headerH, r.width, viewH);
                Rect contentRect = new Rect(0f, 0f, r.width - 18f, _lastWindowContentHeight);
                _windowScrollPos = GUI.BeginScrollView(viewRect, _windowScrollPos, contentRect, false, true);
                x = 12f;
                w = r.width - 40f;
                y = 6f;
            }
            else
            {
                _windowScrollPos = Vector2.zero;
                x = r.x + 12f;
                w = r.width - 24f;
                y = r.y + 34f;
            }
            float startY = y;

            string statusSrc = Transport.StatusText ?? string.Empty;
            if (!string.Equals(statusSrc, _cachedStatusSource, StringComparison.Ordinal))
            {
                _cachedStatusSource = statusSrc;
                _cachedStatusLabel = "Status: " + statusSrc;
            }
            GUI.Label(new Rect(x, y, w, 20f), _cachedStatusLabel);
            y += 20f;

            if (IsConnected)
            {
                int rtt = Transport.RttMs;
                int q = Transport.PendingSendCount;
                int resyncs = AutoResyncCount;
                if (rtt != _lastDiagRtt || q != _lastDiagQueue || resyncs != _lastDiagResyncs)
                {
                    _lastDiagRtt = rtt;
                    _lastDiagQueue = q;
                    _lastDiagResyncs = resyncs;
                    _cachedDiagText = (rtt >= 0 ? ("RTT: " + rtt + "ms") : "RTT: --")
                        + " | Q: " + q + " | Resyncs: " + resyncs;
                }
                GUI.Label(new Rect(x, y, w, 18f), _cachedDiagText, _smallLabelStyle);
                y += 19f;
            }

            if (_autoReconnectActive)
            {
                int remainSec = Mathf.CeilToInt(Mathf.Max(0f, _autoReconnectNextTime - Time.unscaledTime));
                if (_autoReconnectAttempt != _cachedReconAttempt || remainSec != _cachedReconRemainSec)
                {
                    _cachedReconAttempt = _autoReconnectAttempt;
                    _cachedReconRemainSec = remainSec;
                    _cachedReconText = "Reconnecting (" + _autoReconnectAttempt + "/" + MaxAutoReconnectAttempts + ") in " + remainSec + "s...";
                }
                Color prevColor = GUI.color;
                GUI.color = new Color(1f, 0.82f, 0.3f, 1f);
                GUI.Label(new Rect(x, y, w - 72f, 22f), _cachedReconText);
                GUI.color = prevColor;
                if (GUI.Button(new Rect(x + w - 68f, y, 68f, 22f), "Cancel"))
                {
                    _manualDisconnectOrMismatch = true;
                    CancelAutoReconnect();
                }
                y += 24f;
            }

            if (!string.IsNullOrEmpty(_lastError))
            {
                _measureContent.text = _lastError;
                float errHeight = Mathf.Max(20f, _wrappedLabelStyle.CalcHeight(_measureContent, w));
                Color prevColor = GUI.color;
                GUI.color = new Color(1f, 0.45f, 0.45f, 1f);
                GUI.Label(new Rect(x, y, w, errHeight), _lastError, _wrappedLabelStyle);
                GUI.color = prevColor;
                y += errHeight + 2f;
            }

            GUI.Label(new Rect(x, y, 45f, 22f), "Nick:");
            string newName = GUI.TextField(new Rect(x + 48f, y, w - 48f, 22f), _nameInput ?? "Player");
            if (newName.Length > 24)
            {
                newName = newName.Substring(0, 24);
            }
            if (newName != _nameInput)
            {
                _nameInput = newName;
                if (Plugin.CfgPlayerName != null && _nameInput != Plugin.CfgPlayerName.Value)
                {
                    _nameDirty = true;
                    _nameDirtyTimer = 0f;
                }
            }
            y += 26f;

            if (Transport.Role == CoopRole.None)
            {
                GUI.Label(new Rect(x, y, 45f, 22f), "Port:");
                _portInput = GUI.TextField(new Rect(x + 48f, y, 90f, 22f), _portInput ?? "27055");
                if (GUI.Button(new Rect(x + 146f, y, w - 146f, 24f), "Host LAN"))
                {
                    int port;
                    if (int.TryParse(_portInput, out port) && port >= 1 && port <= 65535)
                    {
                        FlushPendingPlayerName();
                        CancelAutoReconnect();
                        _manualDisconnectOrMismatch = true;
                        _autoReconnectIp = string.Empty;
                        if (Plugin.CfgPort != null) Plugin.CfgPort.Value = port;
                        _lastError = string.Empty;
                        _cachedLanIps = LanTransport.GetLocalLanIPv4s();
                        RebuildCachedIpLabels();
                        Transport.StartHost(port);
                    }
                    else
                    {
                        _lastError = "Invalid port";
                    }
                }
                y += 28f;

                GUI.Label(new Rect(x, y, 45f, 22f), "IP:");
                _ipInput = GUI.TextField(new Rect(x + 48f, y, w - 154f, 22f), _ipInput ?? "127.0.0.1");
                if (GUI.Button(new Rect(x + w - 98f, y, 98f, 24f), "Join"))
                {
                    int port;
                    if (int.TryParse(_portInput, out port) && port >= 1 && port <= 65535)
                    {
                        FlushPendingPlayerName();
                        string cleanIp = (_ipInput ?? string.Empty).Trim();
                        if (Plugin.CfgLastHostIp != null) Plugin.CfgLastHostIp.Value = cleanIp;
                        if (Plugin.CfgPort != null) Plugin.CfgPort.Value = port;
                        _lastError = string.Empty;
                        _autoReconnectIp = cleanIp;
                        _autoReconnectPort = port;
                        _manualDisconnectOrMismatch = false;
                        CancelAutoReconnect();
                        Transport.ConnectToHost(cleanIp, port);
                    }
                    else
                    {
                        _lastError = "Invalid port";
                    }
                }
                y += 28f;

                // LAN auto-discovery host list (cached, zero per-OnGUI lock/alloc)
                if ((Plugin.CfgLanDiscovery == null || Plugin.CfgLanDiscovery.Value) && !IsConnected)
                {
                    List<DiscoveredHost> hosts = _cachedDiscoveredHosts;
                    if (hosts != null && hosts.Count > 0)
                    {
                        GUI.Label(new Rect(x, y, w, 18f), "LAN Hosts Found:", _smallLabelStyle);
                        y += 19f;
                        int maxHosts = Math.Min(hosts.Count, _cachedDiscoveredHostLabels.Length);
                        for (int i = 0; i < maxHosts; i++)
                        {
                            DiscoveredHost h = hosts[i];
                            if (GUI.Button(new Rect(x, y, w, 22f), _cachedDiscoveredHostLabels[i]))
                            {
                                FlushPendingPlayerName();
                                _ipInput = h.Ip;
                                _portInput = h.TcpPort.ToString();
                                if (Plugin.CfgLastHostIp != null) Plugin.CfgLastHostIp.Value = h.Ip;
                                if (Plugin.CfgPort != null) Plugin.CfgPort.Value = h.TcpPort;
                                _lastError = string.Empty;
                                _autoReconnectIp = h.Ip;
                                _autoReconnectPort = h.TcpPort;
                                _manualDisconnectOrMismatch = false;
                                CancelAutoReconnect();
                                Transport.ConnectToHost(h.Ip, h.TcpPort);
                            }
                            y += 24f;
                        }
                    }
                    else if (_lanDiscovery.IsDiscoveryRunning)
                    {
                        GUI.Label(new Rect(x, y, w, 18f), "Scanning LAN for hosts...", _smallLabelStyle);
                        y += 20f;
                    }
                }

                DrawLanIpRows(x, w, ref y, false);
            }
            else
            {
                if (IsHost)
                {
                    DrawLanIpRows(x, w, ref y, true);
                }

                string levelDisplay = IsInPlayableLevel() ? GetCurrentLevelName() : "Main Menu";
                if (!string.Equals(levelDisplay, _cachedLevelSource, StringComparison.Ordinal))
                {
                    _cachedLevelSource = levelDisplay;
                    _cachedLevelLabel = "Level: " + levelDisplay;
                }
                GUI.Label(new Rect(x, y, w, 20f), _cachedLevelLabel);
                y += 22f;

                if (IsClient && IsConnected && !IsInPlayableLevel() && !string.IsNullOrEmpty(_lastHostLevelName))
                {
                    if (GUI.Button(new Rect(x, y, w, 24f), "Rejoin Host Level"))
                    {
                        RejoinHostLevel();
                    }
                    y += 28f;
                }

                if (IsConnected && IsInPlayableLevel())
                {
                    float halfW = (w - 8f) * 0.5f;
                    string syncLabel = Time.unscaledTime < _syncedToastUntil ? "Synced!" : "Sync Bridge Now";
                    if (GUI.Button(new Rect(x, y, halfW, 24f), syncLabel))
                    {
                        SendCurrentBridgeAndEditorObjects(true);
                        _syncedToastUntil = Time.unscaledTime + 1.5f;
                    }
                    if (GUI.Button(new Rect(x + halfW + 8f, y, halfW, 24f), "Disconnect"))
                    {
                        _manualDisconnectOrMismatch = true;
                        CancelAutoReconnect();
                        Transport.Stop();
                        HandlePeerDisconnected("Disconnected");
                    }
                    y += 28f;
                }
                else
                {
                    if (GUI.Button(new Rect(x, y, w, 24f), "Disconnect"))
                    {
                        _manualDisconnectOrMismatch = true;
                        CancelAutoReconnect();
                        Transport.Stop();
                        HandlePeerDisconnected("Disconnected");
                    }
                    y += 28f;
                }
            }

            // Cursor section
            GUI.Label(new Rect(x, y, w, 20f), "Cursor Icon (PNG/JPG/CUR/ICO/ANI):");
            y += 20f;

            _cursorPathInput = GUI.TextField(new Rect(x, y, w - 168f, 22f), _cursorPathInput ?? string.Empty);
            if (GUI.Button(new Rect(x + w - 164f, y, 50f, 22f), "Load"))
            {
                LoadLocalCursorIcon(_cursorPathInput, true, true);
            }
            if (GUI.Button(new Rect(x + w - 110f, y, 52f, 22f), "Next"))
            {
                CycleCursorPreset();
            }
            if (GUI.Button(new Rect(x + w - 54f, y, 54f, 22f), "Reset"))
            {
                ResetLocalCursorIcon(true);
            }
            y += 26f;

            // Cursor size + center click + 32x32 live preview with hotspot crosshair
            float previewBoxSize = 36f;
            float leftControlsW = w - previewBoxSize - 8f;
            float previewX = x + leftControlsW + 8f;
            float previewY = y + 2f;

            if (Plugin.CfgCursorCenterHotspot != null)
            {
                bool centerHs = GUI.Toggle(new Rect(x, y, leftControlsW, 20f), Plugin.CfgCursorCenterHotspot.Value, " Center click");
                if (centerHs != Plugin.CfgCursorCenterHotspot.Value)
                {
                    Plugin.CfgCursorCenterHotspot.Value = centerHs;
                    ReapplyLocalCursorSettings();
                }
            }

            GUI.Label(new Rect(x, y + 22f, 42f, 22f), "Size:");
            for (int i = 0; i < SizeSteps.Length; i++)
            {
                DrawSizeButton(x + 44f + i * 48f, y + 22f, i);
            }

            DrawCursorPreviewBox(new Rect(previewX, previewY, previewBoxSize, previewBoxSize));
            y += 48f;

            // Speed controls
            GUI.Label(new Rect(x, y, 52f, 22f), "Speed:");
            for (int i = 0; i < SpeedSteps.Length; i++)
            {
                DrawSpeedButton(x + 56f + i * 48f, y, i);
            }
            y += 26f;

            // Collapsible Options foldout
            string foldLabel = _showOptionsFoldout ? "v Options" : "> Options";
            if (GUI.Button(new Rect(x, y, 100f, 22f), foldLabel))
            {
                _showOptionsFoldout = !_showOptionsFoldout;
            }
            y += 24f;

            if (_showOptionsFoldout)
            {
                if (Plugin.CfgSaveClientProgress != null)
                {
                    bool v = GUI.Toggle(new Rect(x + 6f, y, w - 6f, 20f), Plugin.CfgSaveClientProgress.Value, " Save progress to my local profile");
                    if (v != Plugin.CfgSaveClientProgress.Value) Plugin.CfgSaveClientProgress.Value = v;
                    y += 21f;
                }
                if (Plugin.CfgShowCoopHud != null)
                {
                    bool v = GUI.Toggle(new Rect(x + 6f, y, w - 6f, 20f), Plugin.CfgShowCoopHud.Value, " Show compact co-op HUD & toasts");
                    if (v != Plugin.CfgShowCoopHud.Value) Plugin.CfgShowCoopHud.Value = v;
                    y += 21f;
                }
                if (Plugin.CfgCoopAudioCues != null)
                {
                    bool v = GUI.Toggle(new Rect(x + 6f, y, w - 6f, 20f), Plugin.CfgCoopAudioCues.Value, " Co-op audio cues");
                    if (v != Plugin.CfgCoopAudioCues.Value) Plugin.CfgCoopAudioCues.Value = v;
                    y += 21f;
                }
                if (Plugin.CfgAutoReconnect != null)
                {
                    bool v = GUI.Toggle(new Rect(x + 6f, y, w - 6f, 20f), Plugin.CfgAutoReconnect.Value, " Auto-reconnect on unexpected drop");
                    if (v != Plugin.CfgAutoReconnect.Value) Plugin.CfgAutoReconnect.Value = v;
                    y += 21f;
                }
                if (Plugin.CfgLanDiscovery != null)
                {
                    bool v = GUI.Toggle(new Rect(x + 6f, y, w - 6f, 20f), Plugin.CfgLanDiscovery.Value, " LAN auto-discovery");
                    if (v != Plugin.CfgLanDiscovery.Value) Plugin.CfgLanDiscovery.Value = v;
                    y += 21f;
                }
                if (Plugin.CfgMaterialHotkeys != null)
                {
                    bool v = GUI.Toggle(new Rect(x + 6f, y, w - 6f, 20f), Plugin.CfgMaterialHotkeys.Value, " 1/2/3 keys switch Steel/Road/Cable");
                    if (v != Plugin.CfgMaterialHotkeys.Value) Plugin.CfgMaterialHotkeys.Value = v;
                    y += 21f;
                }
                if (Plugin.CfgCtrlSmartAutoStrut != null)
                {
                    bool v = GUI.Toggle(new Rect(x + 6f, y, w - 6f, 20f), Plugin.CfgCtrlSmartAutoStrut.Value, " Ctrl: skip crossing struts (non-crossing)");
                    if (v != Plugin.CfgCtrlSmartAutoStrut.Value) Plugin.CfgCtrlSmartAutoStrut.Value = v;
                    y += 21f;
                }
                if (Plugin.CfgNoPauseOnAltTab != null)
                {
                    bool v = GUI.Toggle(new Rect(x + 6f, y, w - 6f, 20f), Plugin.CfgNoPauseOnAltTab.Value, " Keep game running on Alt+Tab");
                    if (v != Plugin.CfgNoPauseOnAltTab.Value) Plugin.CfgNoPauseOnAltTab.Value = v;
                    y += 21f;
                }
                y += 3f;
            }

            KeyCode toggleKey = Plugin.CfgToggleKey != null ? Plugin.CfgToggleKey.Value : KeyCode.F8;
            KeyCode pingKey = Plugin.CfgPingKey != null ? Plugin.CfgPingKey.Value : KeyCode.Mouse2;
            KeyCode jumpKey = Plugin.CfgJumpToPartnerKey != null ? Plugin.CfgJumpToPartnerKey.Value : KeyCode.G;
            if (toggleKey != _cachedToggleKeyForHint
                || pingKey != _cachedPingKeyForHint
                || jumpKey != _cachedJumpKeyForHint
                || _cachedToggleHint == null)
            {
                _cachedToggleKeyForHint = toggleKey;
                _cachedPingKeyForHint = pingKey;
                _cachedJumpKeyForHint = jumpKey;
                _cachedToggleHint = FormatKeyLabel(toggleKey) + " Menu | [/] Speed | " + FormatKeyLabel(pingKey) + " Ping | " + FormatKeyLabel(jumpKey) + " Jump";
            }
            GUI.Label(new Rect(x, y, w, 18f), _cachedToggleHint, _smallLabelStyle);
            y += 22f;

            if (needScroll)
            {
                GUI.EndScrollView();
            }

            float contentHeight = (y - startY) + 12f;
            _lastWindowContentHeight = contentHeight;
            float maxWindowHeight = Mathf.Max(220f, Screen.height - 24f);
            float desiredHeight = Mathf.Min(Mathf.Max(WindowMinHeight, headerH + contentHeight), maxWindowHeight);
            if (Mathf.Abs(_windowRect.height - desiredHeight) > 0.5f)
            {
                _windowRect.height = desiredHeight;
                ClampWindowToScreen();
            }
        }

        private static string FormatKeyLabel(KeyCode key)
        {
            switch (key)
            {
                case KeyCode.Mouse0: return "LMB";
                case KeyCode.Mouse1: return "RMB";
                case KeyCode.Mouse2: return "MMB";
                default: return key.ToString();
            }
        }

        private void DrawLanIpRows(float x, float w, ref float y, bool includePort)
        {
            if (_cachedLanIps == null || _cachedLanIps.Count == 0) return;
            int portVal = Plugin.CfgPort != null ? Plugin.CfgPort.Value : 27055;
            if (_cachedIpRowLabels == null || _cachedIpPort != portVal || _cachedIpRowLabels.Length != Math.Min(_cachedLanIps.Count, 4))
            {
                RebuildCachedIpLabels();
            }

            GUI.Label(new Rect(x, y, w, 18f), includePort ? "Share IP with friend:" : "Your LAN IP(s):", _smallLabelStyle);
            y += 18f;

            int count = _cachedIpRowLabels.Length;
            for (int i = 0; i < count; i++)
            {
                string ipText = includePort ? _cachedIpRowLabels[i] : _cachedLanIps[i];
                GUI.Label(new Rect(x + 4f, y, w - 70f, 20f), ipText);
                bool copied = (_copiedIpIndex == i && Time.unscaledTime < _copiedToastUntil);
                if (GUI.Button(new Rect(x + w - 62f, y, 62f, 20f), copied ? "Copied!" : "Copy"))
                {
                    GUIUtility.systemCopyBuffer = _cachedLanIps[i];
                    _copiedIpIndex = i;
                    _copiedToastUntil = Time.unscaledTime + 1.5f;
                }
                y += 22f;
            }
            y += 2f;
        }

        private void DrawCursorPreviewBox(Rect boxRect)
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            EnsureWindowBgTex();
            Color prevColor = GUI.color;

            GUI.color = new Color(0.04f, 0.06f, 0.09f, 0.95f);
            GUI.DrawTexture(boxRect, _windowBgTex);
            GUI.color = new Color(0.35f, 0.55f, 0.7f, 0.7f);
            GUI.DrawTexture(new Rect(boxRect.x, boxRect.y, boxRect.width, 1f), _windowBgTex);
            GUI.DrawTexture(new Rect(boxRect.x, boxRect.y + boxRect.height - 1f, boxRect.width, 1f), _windowBgTex);
            GUI.DrawTexture(new Rect(boxRect.x, boxRect.y, 1f, boxRect.height), _windowBgTex);
            GUI.DrawTexture(new Rect(boxRect.x + boxRect.width - 1f, boxRect.y, 1f, boxRect.height), _windowBgTex);

            Rect inner = new Rect(boxRect.x + 2f, boxRect.y + 2f, boxRect.width - 4f, boxRect.height - 4f);
            if (_localCursorFrames != null && _localCursorFrames.Length > 0)
            {
                int frameIdx = (_localCursorSeq != null && _localCursorSeq.Length > 0)
                    ? _localCursorSeq[_localCursorStep % _localCursorSeq.Length]
                    : 0;
                Texture2D frame = _localCursorFrames[frameIdx];
                if (frame != null)
                {
                    GUI.color = Color.white;
                    GUI.DrawTexture(inner, frame, ScaleMode.ScaleToFit);

                    float sx = frame.width > 0 ? (inner.width / frame.width) : 1f;
                    float sy = frame.height > 0 ? (inner.height / frame.height) : 1f;
                    float hx = inner.x + Mathf.Clamp(_localHotspotX * sx, 0f, inner.width - 1f);
                    float hy = inner.y + Mathf.Clamp(_localHotspotY * sy, 0f, inner.height - 1f);
                    GUI.color = new Color(1f, 0.2f, 0.2f, 0.95f);
                    GUI.DrawTexture(new Rect(hx - 2f, hy - 2f, 5f, 5f), _windowBgTex);
                    GUI.color = Color.white;
                    GUI.DrawTexture(new Rect(hx - 0.5f, hy - 0.5f, 2f, 2f), _windowBgTex);
                }
            }
            else
            {
                EnsureDefaultArrowTex();
                if (_defaultArrowTex != null)
                {
                    GUI.color = GetLocalRoleColor();
                    GUI.DrawTexture(new Rect(inner.x + 8f, inner.y + 6f, 16f, 20f), _defaultArrowTex);
                }
            }

            GUI.color = prevColor;
        }

        private void DrawSpeedButton(float x, float y, int speedIndex)
        {
            int speed = SpeedSteps[speedIndex];
            bool active = CurrentSimulationSpeed == speed;
            string label = active ? SpeedLabelsActive[speedIndex] : SpeedLabelsNormal[speedIndex];
            if (GUI.Button(new Rect(x, y, 44f, 22f), label))
            {
                SetSimulationSpeed(speed, true);
            }
        }

        private void DrawSizeButton(float x, float y, int sizeIndex)
        {
            int size = SizeSteps[sizeIndex];
            int cur = Plugin.CfgCursorSize != null ? Plugin.CfgCursorSize.Value : 32;
            bool active = cur == size;
            string label = active ? SizeLabelsActive[sizeIndex] : SizeLabelsNormal[sizeIndex];
            if (GUI.Button(new Rect(x, y, 44f, 22f), label))
            {
                if (Plugin.CfgCursorSize != null)
                {
                    Plugin.CfgCursorSize.Value = size;
                }
                string reloadPath = !string.IsNullOrWhiteSpace(_loadedCursorPath)
                    ? _loadedCursorPath
                    : (Plugin.CfgCursorIconPath != null ? Plugin.CfgCursorIconPath.Value : string.Empty);
                bool saveCfg = string.IsNullOrWhiteSpace(_loadedCursorPath);
                if (!string.IsNullOrWhiteSpace(reloadPath))
                {
                    LoadLocalCursorIcon(reloadPath, true, saveCfg);
                }
            }
        }

        private void UpdateCursorAnimations()
        {
            if (_localCursorFrames != null && _localCursorFrames.Length > 1
                && AdvanceAnimation(_localCursorFrames, _localCursorSeq, _localCursorDurations, ref _localCursorStep, ref _localCursorTimer))
            {
                int frameIdx = _localCursorSeq[_localCursorStep];
                Texture2D frame = _localCursorFrames[frameIdx];
                if (frame != null)
                {
                    Cursor.SetCursor(frame, new Vector2(_localHotspotX, _localHotspotY), CursorMode.Auto);
                }
            }

            if (_remoteCursorFrames != null && _remoteCursorFrames.Length > 1)
            {
                AdvanceAnimation(_remoteCursorFrames, _remoteCursorSeq, _remoteCursorDurations, ref _remoteCursorStep, ref _remoteCursorTimer);
            }
        }

        private static bool AdvanceAnimation(Texture2D[] frames, int[] seq, float[] durations, ref int step, ref float timer)
        {
            if (frames == null || frames.Length <= 1 || seq == null || durations == null || seq.Length == 0 || durations.Length == 0)
            {
                return false;
            }

            timer += Time.unscaledDeltaTime;
            int stepCount = seq.Length;
            int curStep = step % stepCount;
            float dur = curStep < durations.Length ? Math.Max(CursorDecoder.MinStepDuration, durations[curStep]) : 0.1f;

            if (timer < dur)
            {
                return false;
            }

            int guard = 0;
            while (timer >= dur && guard < 8)
            {
                timer -= dur;
                step = (step + 1) % stepCount;
                curStep = step;
                dur = curStep < durations.Length ? Math.Max(CursorDecoder.MinStepDuration, durations[curStep]) : 0.1f;
                guard++;
            }
            return true;
        }

        private void ApplyLocalHotspot()
        {
            if (_localCursorFrames == null || _localCursorFrames.Length == 0 || _localCursorFrames[0] == null)
            {
                _localHotspotX = 0f;
                _localHotspotY = 0f;
                return;
            }

            Texture2D first = _localCursorFrames[0];
            bool center = Plugin.CfgCursorCenterHotspot != null && Plugin.CfgCursorCenterHotspot.Value;
            if (center)
            {
                _localHotspotX = first.width * 0.5f;
                _localHotspotY = first.height * 0.5f;
            }
            else if (_localHasEmbeddedHotspot)
            {
                _localHotspotX = _localEmbeddedHotspotX;
                _localHotspotY = _localEmbeddedHotspotY;
            }
            else
            {
                _localHotspotX = 0f;
                _localHotspotY = 0f;
            }
        }

        private void ReapplyLocalCursorSettings()
        {
            if (_localCursorFrames == null || _localCursorFrames.Length == 0)
            {
                return;
            }

            ApplyLocalHotspot();

            int frameIdx = (_localCursorSeq != null && _localCursorSeq.Length > 0)
                ? _localCursorSeq[_localCursorStep % _localCursorSeq.Length]
                : 0;
            Texture2D frame = _localCursorFrames[frameIdx];
            if (frame != null)
            {
                Cursor.SetCursor(frame, new Vector2(_localHotspotX, _localHotspotY), CursorMode.Auto);
            }

            if (IsConnected)
            {
                SendLocalCursorIcon();
            }
        }

        private void LoadLocalCursorIcon(string rawPath, bool broadcast, bool saveToConfig)
        {
            string trimmed = rawPath != null ? rawPath.Trim().Trim('"') : string.Empty;
            if (string.IsNullOrEmpty(trimmed))
            {
                _lastError = "Enter path to PNG/JPG/CUR/ICO/ANI file";
                return;
            }

            string path = trimmed;
            if (!File.Exists(path))
            {
                string pluginDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? string.Empty;
                string combined = Path.Combine(pluginDir, path);
                if (File.Exists(combined))
                {
                    path = combined;
                }
            }

            if (!File.Exists(path))
            {
                _lastError = "Cursor image file not found";
                return;
            }

            try
            {
                FileInfo fi = new FileInfo(path);
                if (fi.Length > 10L * 1024L * 1024L)
                {
                    _lastError = "Image too large (max 10 MB)";
                    return;
                }

                byte[] fileBytes = File.ReadAllBytes(path);
                DecodedCursor decoded;
                string decErr;
                if (!CursorDecoder.TryDecode(fileBytes, out decoded, out decErr) || decoded == null || decoded.Frames == null || decoded.Frames.Length == 0)
                {
                    _lastError = string.IsNullOrEmpty(decErr) ? "Failed to decode cursor file" : decErr;
                    return;
                }

                int targetSize = Plugin.CfgCursorSize != null ? Mathf.Clamp(Plugin.CfgCursorSize.Value, 16, 64) : 32;
                int count = decoded.Frames.Length;
                Texture2D[] resizedFrames = new Texture2D[count];
                byte[][] pngFrames = new byte[count][];
                int totalPngBytes = 0;

                float scale = 1f;
                float offX = 0f;
                float offY = 0f;

                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        float fScale;
                        float fOffX;
                        float fOffY;
                        Texture2D resized = ResizeWithAspect(decoded.Frames[i], targetSize, out fScale, out fOffX, out fOffY);
                        resizedFrames[i] = resized;
                        if (i == 0)
                        {
                            scale = fScale;
                            offX = fOffX;
                            offY = fOffY;
                        }

                        byte[] png = ImageConversion.EncodeToPNG(resized);
                        if (png == null || png.Length == 0)
                        {
                            _lastError = "PNG encoding failed";
                            DestroyFrames(ref resizedFrames);
                            decoded.DestroyFrames();
                            return;
                        }
                        pngFrames[i] = png;
                        totalPngBytes += png.Length;
                        if (totalPngBytes > PacketCodec.MaxCursorTotalBytes)
                        {
                            _lastError = "Animated cursor exceeded 1 MB sync limit";
                            DestroyFrames(ref resizedFrames);
                            decoded.DestroyFrames();
                            return;
                        }
                    }
                }
                catch (Exception ex)
                {
                    _lastError = ex.Message;
                    DestroyFrames(ref resizedFrames);
                    decoded.DestroyFrames();
                    return;
                }

                bool hasEmbedded = decoded.HasHotspot;
                float embX = 0f;
                float embY = 0f;
                if (hasEmbedded)
                {
                    embX = Mathf.Clamp(offX + decoded.HotspotX * scale, 0f, Math.Max(0, targetSize - 1));
                    embY = Mathf.Clamp(offY + decoded.HotspotY * scale, 0f, Math.Max(0, targetSize - 1));
                }

                int[] seqCopy = decoded.Sequence != null ? (int[])decoded.Sequence.Clone() : new int[] { 0 };
                float[] durCopy = decoded.StepDurations != null ? (float[])decoded.StepDurations.Clone() : new float[] { 1f };

                decoded.DestroyFrames();

                DestroyFrames(ref _localCursorFrames);
                _localCursorFrames = resizedFrames;
                _localCursorPngFrames = pngFrames;
                _localCursorSeq = seqCopy;
                _localCursorDurations = durCopy;
                _localCursorStep = 0;
                _localCursorTimer = 0f;
                _loadedCursorPath = trimmed;

                _localHasEmbeddedHotspot = hasEmbedded;
                _localEmbeddedHotspotX = embX;
                _localEmbeddedHotspotY = embY;
                ApplyLocalHotspot();

                int firstIdx = _localCursorSeq.Length > 0 ? _localCursorSeq[0] : 0;
                Cursor.SetCursor(_localCursorFrames[firstIdx], new Vector2(_localHotspotX, _localHotspotY), CursorMode.Auto);

                if (saveToConfig && Plugin.CfgCursorIconPath != null)
                {
                    Plugin.CfgCursorIconPath.Value = trimmed;
                }
                _cursorPathInput = trimmed;
                _lastError = string.Empty;

                if (broadcast && IsConnected)
                {
                    SendLocalCursorIcon();
                }
            }
            catch (Exception ex)
            {
                _lastError = "Cursor load error: " + ex.Message;
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogWarning("LoadLocalCursorIcon failed: " + ex);
                }
            }
        }

        private void ResetLocalCursorIcon(bool broadcast)
        {
            DestroyFrames(ref _localCursorFrames);
            _localCursorPngFrames = null;
            _localCursorSeq = null;
            _localCursorDurations = null;
            _localCursorStep = 0;
            _localCursorTimer = 0f;
            _localHotspotX = 0f;
            _localHotspotY = 0f;
            _localHasEmbeddedHotspot = false;
            _localEmbeddedHotspotX = 0f;
            _localEmbeddedHotspotY = 0f;
            _loadedCursorPath = string.Empty;

            Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);

            if (Plugin.CfgCursorIconPath != null)
            {
                Plugin.CfgCursorIconPath.Value = string.Empty;
            }
            _cursorPathInput = string.Empty;
            _lastError = string.Empty;

            if (broadcast && IsConnected)
            {
                SendLocalCursorIcon();
            }
        }

        private void SendLocalCursorIcon()
        {
            if (!IsConnected) return;
            int sz = Plugin.CfgCursorSize != null ? Mathf.Clamp(Plugin.CfgCursorSize.Value, 16, 64) : 32;
            Transport.Send(PacketCodec.BuildCursorIcon(
                _localCursorPngFrames,
                _localCursorSeq,
                _localCursorDurations,
                sz,
                _localHotspotX,
                _localHotspotY));
        }

        private void ApplyRemoteCursorIcon(
            List<byte[]> pngFrames,
            List<int> sequence,
            List<float> stepDurations,
            int size,
            float hotspotX,
            float hotspotY)
        {
            DestroyFrames(ref _remoteCursorFrames);
            _remoteCursorSeq = null;
            _remoteCursorDurations = null;
            _remoteCursorStep = 0;
            _remoteCursorTimer = 0f;

            if (pngFrames == null || pngFrames.Count == 0)
            {
                return;
            }

            List<Texture2D> loaded = new List<Texture2D>(pngFrames.Count);
            for (int i = 0; i < pngFrames.Count; i++)
            {
                byte[] bytes = pngFrames[i];
                if (bytes == null || bytes.Length == 0) continue;
                Texture2D t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (ImageConversion.LoadImage(t, bytes, true))
                {
                    t.filterMode = FilterMode.Bilinear;
                    loaded.Add(t);
                }
                else
                {
                    UnityEngine.Object.Destroy(t);
                }
            }

            if (loaded.Count == 0)
            {
                return;
            }

            _remoteCursorFrames = loaded.ToArray();
            _remoteCursorSize = Mathf.Clamp(size, 16, 64);
            _remoteHotspotX = (float.IsNaN(hotspotX) || float.IsInfinity(hotspotX))
                ? 0f
                : Mathf.Clamp(hotspotX, 0f, _remoteCursorSize);
            _remoteHotspotY = (float.IsNaN(hotspotY) || float.IsInfinity(hotspotY))
                ? 0f
                : Mathf.Clamp(hotspotY, 0f, _remoteCursorSize);

            if (sequence != null && sequence.Count > 0)
            {
                int[] seqArr = new int[sequence.Count];
                for (int i = 0; i < sequence.Count; i++)
                {
                    int idx = sequence[i];
                    seqArr[i] = (idx >= 0 && idx < _remoteCursorFrames.Length) ? idx : (i % _remoteCursorFrames.Length);
                }
                _remoteCursorSeq = seqArr;
            }
            else
            {
                int[] seqArr = new int[_remoteCursorFrames.Length];
                for (int i = 0; i < seqArr.Length; i++) seqArr[i] = i;
                _remoteCursorSeq = seqArr;
            }

            if (stepDurations != null && stepDurations.Count > 0)
            {
                float[] durArr = new float[_remoteCursorSeq.Length];
                for (int i = 0; i < durArr.Length; i++)
                {
                    float d = i < stepDurations.Count ? stepDurations[i] : stepDurations[stepDurations.Count - 1];
                    durArr[i] = (float.IsNaN(d) || float.IsInfinity(d))
                        ? 0.1f
                        : Mathf.Clamp(d, CursorDecoder.MinStepDuration, 60f);
                }
                _remoteCursorDurations = durArr;
            }
            else
            {
                float[] durArr = new float[_remoteCursorSeq.Length];
                for (int i = 0; i < durArr.Length; i++) durArr[i] = 0.1f;
                _remoteCursorDurations = durArr;
            }
        }

        private static Texture2D ResizeWithAspect(Texture2D src, int targetSize, out float scale, out float offX, out float offY)
        {
            int srcW = Math.Max(1, src.width);
            int srcH = Math.Max(1, src.height);
            scale = Mathf.Min((float)targetSize / srcW, (float)targetSize / srcH);
            float scaledW = srcW * scale;
            float scaledH = srcH * scale;
            offX = (targetSize - scaledW) * 0.5f;
            offY = (targetSize - scaledH) * 0.5f;

            Texture2D result = new Texture2D(targetSize, targetSize, TextureFormat.RGBA32, false);
            Color[] pixels = new Color[targetSize * targetSize];
            for (int y = 0; y < targetSize; y++)
            {
                int topY = targetSize - 1 - y;
                int rowOffset = y * targetSize;
                for (int x = 0; x < targetSize; x++)
                {
                    float px = x + 0.5f - offX;
                    float py = topY + 0.5f - offY;
                    if (px < 0f || px >= scaledW || py < 0f || py >= scaledH)
                    {
                        pixels[rowOffset + x] = Color.clear;
                    }
                    else
                    {
                        float u = px / scaledW;
                        float v = 1f - (py / scaledH);
                        pixels[rowOffset + x] = src.GetPixelBilinear(u, v);
                    }
                }
            }
            result.SetPixels(pixels);
            result.Apply(false, false);
            return result;
        }

        private static void DestroyFrames(ref Texture2D[] frames)
        {
            if (frames == null) return;
            for (int i = 0; i < frames.Length; i++)
            {
                if (frames[i] != null)
                {
                    UnityEngine.Object.Destroy(frames[i]);
                    frames[i] = null;
                }
            }
            frames = null;
        }

        private static void DestroyTexture(ref Texture2D tex)
        {
            if (tex != null)
            {
                UnityEngine.Object.Destroy(tex);
                tex = null;
            }
        }

        private void DrawCoopStatusHud()
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            if (Plugin.CfgShowCoopHud == null || !Plugin.CfgShowCoopHud.Value) return;

            bool hasToast = !string.IsNullOrEmpty(_toastText) && Time.unscaledTime < _toastExpireTime;
            bool hasForcedMode = IsInPlayableLevel() && IsInBuildState() && ForcedSteelTrackMode != BuildTrackMode.Auto;
            bool hasSession = IsConnected || Transport.Role != CoopRole.None || _autoReconnectActive;
            if (!hasSession && !hasToast && !hasForcedMode) return;

            EnsureWindowBgTex();
            Color prevColor = GUI.color;

            float baseX = 12f;
            float curY = Screen.height - 34f;

            if (hasSession)
            {
                string pillText;
                Color dotColor;
                Color accentColor;
                if (IsConnected)
                {
                    string rName = _remotePlayerName ?? "Friend";
                    int rtt = Transport.RttMs;
                    if (rName != _cachedHudName || rtt != _cachedHudRtt || string.IsNullOrEmpty(_cachedHudConnectedText))
                    {
                        _cachedHudName = rName;
                        _cachedHudRtt = rtt;
                        _cachedHudConnectedText = rtt >= 0 ? (rName + " (" + rtt + "ms)") : (rName + " (--)");
                    }
                    pillText = _cachedHudConnectedText;
                    dotColor = new Color(0.25f, 0.92f, 0.42f, 1f);
                    accentColor = GetRemoteRoleColor();
                }
                else if (_autoReconnectActive)
                {
                    if (_autoReconnectAttempt != _cachedHudReconAttempt || string.IsNullOrEmpty(_cachedHudReconText))
                    {
                        _cachedHudReconAttempt = _autoReconnectAttempt;
                        _cachedHudReconText = "Reconnecting " + _autoReconnectAttempt + "/" + MaxAutoReconnectAttempts + "...";
                    }
                    pillText = _cachedHudReconText;
                    dotColor = new Color(1f, 0.78f, 0.2f, 1f);
                    accentColor = dotColor;
                }
                else if (IsHost)
                {
                    pillText = "Hosting (waiting...)";
                    dotColor = new Color(1f, 0.78f, 0.2f, 1f);
                    accentColor = HostColor;
                }
                else
                {
                    pillText = "Connecting...";
                    dotColor = new Color(1f, 0.78f, 0.2f, 1f);
                    accentColor = ClientColor;
                }

                _measureContent.text = pillText;
                Vector2 sz = GUI.skin.label.CalcSize(_measureContent);
                float pillW = Mathf.Max(84f, sz.x + 28f);
                Rect pillRect = new Rect(baseX, curY, pillW, 24f);

                GUI.color = new Color(0.06f, 0.09f, 0.13f, 0.85f);
                GUI.DrawTexture(pillRect, _windowBgTex);
                GUI.color = accentColor;
                GUI.DrawTexture(new Rect(pillRect.x, pillRect.y, 3f, pillRect.height), _windowBgTex);
                GUI.color = dotColor;
                GUI.DrawTexture(new Rect(pillRect.x + 8f, pillRect.y + 8f, 8f, 8f), _windowBgTex);
                GUI.color = Color.white;
                GUI.Label(new Rect(pillRect.x + 21f, pillRect.y + 2f, pillRect.width - 24f, 20f), pillText);

                if (hasForcedMode)
                {
                    string modeText = ForcedSteelTrackMode == BuildTrackMode.Track ? "Steel: Road [2]" : "Steel: Strut [1]";
                    Color modeAccent = ForcedSteelTrackMode == BuildTrackMode.Track
                        ? new Color(1f, 0.85f, 0.2f, 1f)
                        : new Color(0.25f, 0.88f, 1f, 1f);
                    _measureContent.text = modeText;
                    Vector2 msz = GUI.skin.label.CalcSize(_measureContent);
                    float modeW = msz.x + 16f;
                    Rect modeRect = new Rect(pillRect.x + pillRect.width + 6f, curY, modeW, 24f);
                    GUI.color = new Color(0.06f, 0.09f, 0.13f, 0.85f);
                    GUI.DrawTexture(modeRect, _windowBgTex);
                    GUI.color = modeAccent;
                    GUI.DrawTexture(new Rect(modeRect.x, modeRect.y, 3f, modeRect.height), _windowBgTex);
                    GUI.color = Color.white;
                    GUI.Label(new Rect(modeRect.x + 8f, modeRect.y + 2f, modeRect.width - 10f, 20f), modeText);
                }

                curY -= 28f;
            }
            else if (hasForcedMode)
            {
                string modeText = ForcedSteelTrackMode == BuildTrackMode.Track ? "Steel: Road [2]" : "Steel: Strut [1]";
                Color modeAccent = ForcedSteelTrackMode == BuildTrackMode.Track
                    ? new Color(1f, 0.85f, 0.2f, 1f)
                    : new Color(0.25f, 0.88f, 1f, 1f);
                _measureContent.text = modeText;
                Vector2 msz = GUI.skin.label.CalcSize(_measureContent);
                float modeW = msz.x + 16f;
                Rect modeRect = new Rect(baseX, curY, modeW, 24f);
                GUI.color = new Color(0.06f, 0.09f, 0.13f, 0.85f);
                GUI.DrawTexture(modeRect, _windowBgTex);
                GUI.color = modeAccent;
                GUI.DrawTexture(new Rect(modeRect.x, modeRect.y, 3f, modeRect.height), _windowBgTex);
                GUI.color = Color.white;
                GUI.Label(new Rect(modeRect.x + 8f, modeRect.y + 2f, modeRect.width - 10f, 20f), modeText);
                curY -= 28f;
            }

            if (hasToast)
            {
                float remaining = _toastExpireTime - Time.unscaledTime;
                float alpha = Mathf.Clamp01(remaining / 0.5f);
                _measureContent.text = _toastText;
                Vector2 tsz = GUI.skin.label.CalcSize(_measureContent);
                float toastW = Mathf.Max(90f, tsz.x + 18f);
                Rect toastRect = new Rect(baseX, curY, toastW, 24f);

                GUI.color = new Color(0.06f, 0.09f, 0.13f, 0.88f * alpha);
                GUI.DrawTexture(toastRect, _windowBgTex);
                GUI.color = new Color(_toastAccent.r, _toastAccent.g, _toastAccent.b, alpha);
                GUI.DrawTexture(new Rect(toastRect.x, toastRect.y, 3f, toastRect.height), _windowBgTex);
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.Label(new Rect(toastRect.x + 9f, toastRect.y + 2f, toastRect.width - 12f, 20f), _toastText);
            }

            GUI.color = prevColor;
        }

        private void DrawWorldPings()
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            if (_activeWorldPings == null || _activeWorldPings.Count == 0 || !IsInPlayableLevel()) return;

            ViewCamera vc = GetViewCamera();
            if (vc == null) return;

            EnsurePingRingTex();
            EnsureCursorTex();

            Color prevColor = GUI.color;
            float now = Time.unscaledTime;
            const float lifetime = 2.5f;

            for (int i = 0; i < _activeWorldPings.Count; i++)
            {
                WorldPingMarker m = _activeWorldPings[i];
                float age = now - m.CreatedTime;
                if (age < 0f || age > lifetime) continue;

                Vector2 sp = vc.WorldToScreen(BridgeController.PlaneToWorldCoord(m.WorldPos));
                if (float.IsNaN(sp.x) || float.IsNaN(sp.y) || float.IsInfinity(sp.x) || float.IsInfinity(sp.y))
                {
                    continue;
                }

                float gx = sp.x;
                float gy = Screen.height - sp.y;
                float progress = age / lifetime;
                float alpha = 1f - progress;
                Color roleColor = m.IsLocal ? GetLocalRoleColor() : GetRemoteRoleColor();

                bool offScreen = gx < 16f || gx > Screen.width - 16f || gy < 16f || gy > Screen.height - 16f;
                if (offScreen)
                {
                    float cx = Mathf.Clamp(gx, 28f, Screen.width - 28f);
                    float cy = Mathf.Clamp(gy, 28f, Screen.height - 28f);
                    float pulseR = Mathf.Lerp(10f, 24f, (age * 2f) % 1f);
                    GUI.color = new Color(roleColor.r, roleColor.g, roleColor.b, alpha);
                    GUI.DrawTexture(new Rect(cx - pulseR, cy - pulseR, pulseR * 2f, pulseR * 2f), _pingRingTex);
                    GUI.DrawTexture(new Rect(cx - 3f, cy - 3f, 6f, 6f), _cursorTex);

                    string pingLabel = m.SenderName ?? "Ping";
                    _measureContent.text = pingLabel;
                    Vector2 psz = GUI.skin.label.CalcSize(_measureContent);
                    float boxW = psz.x + 14f;
                    float lx = cx > Screen.width * 0.5f ? (cx - boxW - 14f) : (cx + 14f);
                    float ly = Mathf.Clamp(cy - 10f, 8f, Screen.height - 28f);
                    lx = Mathf.Clamp(lx, 8f, Screen.width - boxW - 8f);
                    DrawShadowedLabel(new Rect(lx, ly, boxW, 20f), pingLabel, roleColor);
                }
                else
                {
                    float r1 = Mathf.Lerp(10f, 54f, progress);
                    float r2 = Mathf.Lerp(6f, 30f, progress);
                    GUI.color = new Color(roleColor.r, roleColor.g, roleColor.b, alpha * 0.95f);
                    GUI.DrawTexture(new Rect(gx - r1, gy - r1, r1 * 2f, r1 * 2f), _pingRingTex);
                    GUI.color = new Color(roleColor.r, roleColor.g, roleColor.b, alpha * 0.65f);
                    GUI.DrawTexture(new Rect(gx - r2, gy - r2, r2 * 2f, r2 * 2f), _pingRingTex);
                    GUI.color = new Color(1f, 1f, 1f, alpha);
                    GUI.DrawTexture(new Rect(gx - 3f, gy - 3f, 6f, 6f), _cursorTex);

                    if (!string.IsNullOrEmpty(m.SenderName))
                    {
                        DrawShadowedLabel(new Rect(gx + 10f, gy - 22f, 140f, 20f), m.SenderName, roleColor);
                    }
                }
            }

            GUI.color = prevColor;
        }

        private void DrawRemoteEditFlashes()
        {
            if (Event.current == null || Event.current.type != EventType.Repaint)
            {
                return;
            }
            if (_remoteEditFlashes == null || _remoteEditFlashes.Count == 0 || !IsInPlayableLevel())
            {
                return;
            }

            ViewCamera vc = GetViewCamera();
            if (vc == null) return;

            EnsureCursorTex();

            Color prevColor = GUI.color;
            Matrix4x4 prevMatrix = GUI.matrix;
            float now = Time.unscaledTime;
            const float lifetime = 1.1f;
            Color addColor = GetRemoteRoleColor();
            Color removeColor = new Color(1f, 0.3f, 0.25f, 1f);

            for (int i = 0; i < _remoteEditFlashes.Count; i++)
            {
                RemoteEditFlash f = _remoteEditFlashes[i];
                float age = now - f.CreatedTime;
                if (age < 0f || age > lifetime) continue;

                Vector2 s0 = vc.WorldToScreen(BridgeController.PlaneToWorldCoord(f.From));
                Vector2 s1 = vc.WorldToScreen(BridgeController.PlaneToWorldCoord(f.To));
                if (float.IsNaN(s0.x) || float.IsNaN(s0.y) || float.IsNaN(s1.x) || float.IsNaN(s1.y)
                    || float.IsInfinity(s0.x) || float.IsInfinity(s0.y) || float.IsInfinity(s1.x) || float.IsInfinity(s1.y))
                {
                    continue;
                }

                Vector2 p0 = new Vector2(s0.x, Screen.height - s0.y);
                Vector2 p1 = new Vector2(s1.x, Screen.height - s1.y);
                Vector2 delta = p1 - p0;
                float len = Mathf.Sqrt(delta.x * delta.x + delta.y * delta.y);
                if (len < 1f) continue;

                float alpha = 1f - (age / lifetime);
                alpha *= alpha;
                Color baseCol = f.IsAdded ? addColor : removeColor;
                float angle = Mathf.Atan2(delta.y, delta.x) * 57.29578f;

                GUI.matrix = Matrix4x4.TRS(new Vector3(p0.x, p0.y, 0f), Quaternion.Euler(0f, 0f, angle), Vector3.one);
                GUI.color = new Color(baseCol.r, baseCol.g, baseCol.b, 0.35f * alpha);
                GUI.DrawTexture(new Rect(-2f, -6f, len + 4f, 12f), _cursorTex);
                GUI.color = new Color(baseCol.r, baseCol.g, baseCol.b, 0.9f * alpha);
                GUI.DrawTexture(new Rect(0f, -2.5f, len, 5f), _cursorTex);
            }

            GUI.matrix = prevMatrix;
            GUI.color = prevColor;
        }

        private void DrawRemoteBuildPreview()
        {
            if (Event.current == null || Event.current.type != EventType.Repaint)
            {
                return;
            }
            if (!IsConnected || _remoteGhosts == null || _remoteGhosts.Count == 0 || !IsInPlayableLevel() || !IsInBuildState())
            {
                return;
            }

            ViewCamera vc = GetViewCamera();
            if (vc == null) return;

            EnsureCursorTex();

            Color prevColor = GUI.color;
            Matrix4x4 prevMatrix = GUI.matrix;
            float pulse = 0.65f + 0.2f * Mathf.Sin(Time.unscaledTime * 7f);

            for (int i = 0; i < _remoteGhosts.Count; i++)
            {
                GhostLinkRecord g = _remoteGhosts[i];
                Vector2 s0 = vc.WorldToScreen(BridgeController.PlaneToWorldCoord(new Vector2(g.FromX, g.FromY)));
                Vector2 s1 = vc.WorldToScreen(BridgeController.PlaneToWorldCoord(new Vector2(g.ToX, g.ToY)));

                if (float.IsNaN(s0.x) || float.IsNaN(s0.y) || float.IsNaN(s1.x) || float.IsNaN(s1.y))
                {
                    continue;
                }

                Vector2 p0 = new Vector2(s0.x, Screen.height - s0.y);
                Vector2 p1 = new Vector2(s1.x, Screen.height - s1.y);
                Vector2 delta = p1 - p0;
                float len = Mathf.Sqrt(delta.x * delta.x + delta.y * delta.y);
                if (len < 1f) continue;

                Color c;
                float thickness = 5f;
                if (!g.IsValid)
                {
                    c = new Color(1f, 0.25f, 0.25f, 0.72f * pulse);
                }
                else if (g.IsTrack)
                {
                    c = new Color(1f, 0.85f, 0.2f, 0.82f * pulse);
                    thickness = 7f;
                }
                else if (g.Type == BridgeLinkType.Cable)
                {
                    c = new Color(1f, 0.55f, 0.15f, 0.82f * pulse);
                    thickness = 3.5f;
                }
                else
                {
                    c = new Color(0.25f, 0.88f, 1f, 0.82f * pulse);
                    thickness = 5f;
                }

                float angle = Mathf.Atan2(delta.y, delta.x) * 57.29578f;
                Matrix4x4 linkMat = Matrix4x4.TRS(new Vector3(p0.x, p0.y, 0f), Quaternion.Euler(0f, 0f, angle), Vector3.one);

                // Subtle dark under-stroke for contrast against bright walls
                GUI.matrix = linkMat;
                GUI.color = new Color(0.04f, 0.06f, 0.09f, 0.35f * pulse);
                GUI.DrawTexture(new Rect(-1f, -(thickness + 2f) * 0.5f, len + 2f, thickness + 2f), _cursorTex);

                GUI.color = c;
                GUI.DrawTexture(new Rect(0f, -thickness * 0.5f, len, thickness), _cursorTex);

                GUI.matrix = prevMatrix;
                GUI.color = new Color(0.04f, 0.06f, 0.09f, 0.35f * pulse);
                GUI.DrawTexture(new Rect(p0.x - 4.5f, p0.y - 4.5f, 9f, 9f), _cursorTex);
                GUI.DrawTexture(new Rect(p1.x - 4.5f, p1.y - 4.5f, 9f, 9f), _cursorTex);
                GUI.color = c;
                GUI.DrawTexture(new Rect(p0.x - 3.5f, p0.y - 3.5f, 7f, 7f), _cursorTex);
                GUI.DrawTexture(new Rect(p1.x - 3.5f, p1.y - 3.5f, 7f, 7f), _cursorTex);
            }

            GUI.matrix = prevMatrix;
            GUI.color = prevColor;
        }

        private void DrawRemoteCursor()
        {
            if (Event.current == null || Event.current.type != EventType.Repaint)
            {
                return;
            }
            if (!IsConnected || !_remoteCursorVisible || !IsInPlayableLevel())
            {
                return;
            }

            ViewCamera vc = GetViewCamera();
            if (vc == null) return;

            Vector2 sp = vc.WorldToScreen(BridgeController.PlaneToWorldCoord(_remoteCursorDisplayWorld));
            if (float.IsNaN(sp.x) || float.IsNaN(sp.y) || float.IsInfinity(sp.x) || float.IsInfinity(sp.y))
            {
                return;
            }

            float gx = sp.x;
            float gy = Screen.height - sp.y;
            Color roleColor = GetRemoteRoleColor();

            if (gx < 16f || gx > Screen.width - 16f || gy < 16f || gy > Screen.height - 16f)
            {
                DrawOffScreenPartnerIndicator(gx, gy, roleColor);
                return;
            }

            Color prevColor = GUI.color;
            if (_remoteCursorFrames != null && _remoteCursorFrames.Length > 0)
            {
                int frameIdx = (_remoteCursorSeq != null && _remoteCursorSeq.Length > 0)
                    ? _remoteCursorSeq[_remoteCursorStep % _remoteCursorSeq.Length]
                    : 0;
                Texture2D frame = _remoteCursorFrames[frameIdx];
                if (frame != null)
                {
                    GUI.color = Color.white;
                    GUI.DrawTexture(new Rect(gx - _remoteHotspotX, gy - _remoteHotspotY, _remoteCursorSize, _remoteCursorSize), frame);
                    GUI.color = prevColor;
                    DrawShadowedLabel(new Rect(gx + (_remoteCursorSize - _remoteHotspotX) + 4f, gy - _remoteHotspotY * 0.25f, 180f, 22f), _remotePlayerName ?? "Friend", roleColor);
                    return;
                }
            }

            EnsureDefaultArrowTex();
            if (_defaultArrowTex != null)
            {
                int targetSz = Plugin.CfgCursorSize != null ? Mathf.Clamp(Plugin.CfgCursorSize.Value, 16, 64) : 32;
                float scale = targetSz / 24f;
                float drawW = _defaultArrowTex.width * scale;
                float drawH = _defaultArrowTex.height * scale;

                GUI.color = roleColor;
                GUI.DrawTexture(new Rect(gx, gy, drawW, drawH), _defaultArrowTex);
                GUI.color = prevColor;
                DrawShadowedLabel(new Rect(gx + drawW + 2f, gy + drawH * 0.55f, 180f, 22f), _remotePlayerName ?? "Friend", roleColor);
            }
        }

        private void DrawOffScreenPartnerIndicator(float gx, float gy, Color roleColor)
        {
            EnsureCursorTex();
            float margin = 28f;
            float cx = Mathf.Clamp(gx, margin, Screen.width - margin);
            float cy = Mathf.Clamp(gy, margin, Screen.height - margin);
            float angle = Mathf.Atan2(gy - cy, gx - cx) * 57.29578f;

            Color prevColor = GUI.color;
            Matrix4x4 prevMatrix = GUI.matrix;

            // Directional chevron pointing toward off-screen partner
            GUI.matrix = Matrix4x4.TRS(new Vector3(cx, cy, 0f), Quaternion.Euler(0f, 0f, angle), Vector3.one);
            GUI.color = new Color(0.04f, 0.06f, 0.09f, 0.85f);
            GUI.DrawTexture(new Rect(-8f, -8f, 16f, 16f), _cursorTex);
            GUI.color = roleColor;
            GUI.DrawTexture(new Rect(-5f, -5f, 10f, 10f), _cursorTex);
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(3f, -2f, 7f, 4f), _cursorTex);

            GUI.matrix = prevMatrix;
            GUI.color = prevColor;

            string label = _remotePlayerName ?? "Friend";
            _measureContent.text = label;
            Vector2 sz = GUI.skin.label.CalcSize(_measureContent);
            float boxW = sz.x + 14f;
            float lx = cx > Screen.width * 0.5f ? (cx - boxW - 14f) : (cx + 14f);
            float ly = Mathf.Clamp(cy - 10f, 8f, Screen.height - 28f);
            lx = Mathf.Clamp(lx, 8f, Screen.width - boxW - 8f);
            DrawShadowedLabel(new Rect(lx, ly, boxW, 20f), label, roleColor);
        }

        private void DrawShadowedLabel(Rect rect, string text, Color accentColor)
        {
            if (string.IsNullOrEmpty(text)) return;
            EnsureWindowBgTex();
            Color prev = GUI.color;

            _measureContent.text = text;
            Vector2 sz = GUI.skin.label.CalcSize(_measureContent);
            float pillW = sz.x + 12f;
            float pillH = Mathf.Max(18f, sz.y + 2f);
            Rect bgRect = new Rect(rect.x, rect.y, pillW, pillH);

            GUI.color = new Color(0.05f, 0.08f, 0.12f, 0.82f);
            GUI.DrawTexture(bgRect, _windowBgTex);
            GUI.color = accentColor;
            GUI.DrawTexture(new Rect(bgRect.x, bgRect.y, 3f, bgRect.height), _windowBgTex);

            GUI.color = Color.white;
            GUI.Label(new Rect(bgRect.x + 6f, bgRect.y, pillW - 6f, pillH), text);
            GUI.color = prev;
        }

        private void EnsureCursorTex()
        {
            if (_cursorTex != null) return;
            _cursorTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _cursorTex.SetPixel(0, 0, Color.white);
            _cursorTex.Apply(false, true);
        }

        private void EnsureDefaultArrowTex()
        {
            if (_defaultArrowTex != null) return;

            const int w = 16;
            const int h = 20;
            Texture2D tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            Color32[] px = new Color32[w * h];
            Color32 transparent = new Color32(0, 0, 0, 0);
            Color32 border = new Color32(20, 25, 32, 255);
            Color32 fill = new Color32(255, 255, 255, 255);

            for (int y = 0; y < h; y++)
            {
                int rowFromTop = h - 1 - y;
                int span = rowFromTop < 14 ? rowFromTop + 1 : Math.Max(1, 16 - (rowFromTop - 14) * 3);
                if (span > w - 2) span = w - 2;
                for (int x = 0; x < w; x++)
                {
                    if (rowFromTop >= 14 && (x < 4 || x > 8))
                    {
                        px[y * w + x] = transparent;
                    }
                    else if (x < span)
                    {
                        bool isEdge = x == 0 || x == span - 1 || rowFromTop == 0 || rowFromTop == h - 1;
                        px[y * w + x] = isEdge ? border : fill;
                    }
                    else
                    {
                        px[y * w + x] = transparent;
                    }
                }
            }

            tex.SetPixels32(px);
            tex.Apply(false, true);
            _defaultArrowTex = tex;
        }

        public static void TryBuildNonCrossingAutoStruts(
            BridgeBuilder builder,
            BridgeJoint builtEndJoint,
            int prevLinkCount,
            Vector2 fallbackStartPos,
            BridgeLinkType buildType)
        {
            if (builder == null || buildType != BridgeLinkType.Steel) return;
            if (!SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist()) return;

            BridgeController bc = SingletonInitializationBehaviour<BridgeController>.instance;
            if (!bc.allowAutoBuildStruttings) return;

            BridgeJoint targetJoint = builtEndJoint;
            List<BridgeLink> allLinks = bc._GetLinkList(false);

            if (targetJoint == null && allLinks != null && allLinks.Count > prevLinkCount)
            {
                BridgeLink lastLink = allLinks[allLinks.Count - 1];
                if (lastLink != null)
                {
                    BridgeJoint j0 = lastLink.GetJoint(0);
                    BridgeJoint j1 = lastLink.GetJoint(1);
                    if (j0 == null || j1 == null)
                    {
                        targetJoint = j1 != null ? j1 : j0;
                    }
                    else
                    {
                        float d0 = Vector2.Distance(j0.GetOriginalPos(), fallbackStartPos);
                        float d1 = Vector2.Distance(j1.GetOriginalPos(), fallbackStartPos);
                        targetJoint = d1 >= d0 ? j1 : j0;
                    }
                }
            }

            if (targetJoint == null) return;

            Vector2 endPos = targetJoint.GetOriginalPos();
            List<BridgeJoint> jointsInRange = new List<BridgeJoint>();
            builder.FindJointsInBuildRangeOfJoint(targetJoint, jointsInRange, BridgeLinkType.Steel);

            if (jointsInRange.Count == 0) return;

            List<Vector2> candidatePositions = new List<Vector2>(jointsInRange.Count);
            for (int i = 0; i < jointsInRange.Count; i++)
            {
                BridgeJoint cand = jointsInRange[i];
                if (cand == null) continue;
                Vector2 p = cand.GetOriginalPos();
                if ((p - endPos).sqrMagnitude < 0.0001f) continue;
                candidatePositions.Add(p);
            }

            if (candidatePositions.Count == 0) return;

            candidatePositions.Sort(delegate(Vector2 a, Vector2 b)
            {
                float da = (a - endPos).sqrMagnitude;
                float db = (b - endPos).sqrMagnitude;
                return da.CompareTo(db);
            });

            bool anyAdded = false;
            IsApplyingAutoStrut = true;
            bc.StartUndoGroup(true);
            try
            {
                for (int i = 0; i < candidatePositions.Count; i++)
                {
                    Vector2 candPos = candidatePositions[i];
                    List<BridgeLink> liveLinks = bc._GetLinkList(false);
                    if (SegmentIntersectsAnyExistingLink(endPos, candPos, liveLinks))
                    {
                        continue;
                    }
                    if (bc.CanAddLink(BridgeLinkType.Steel, endPos, candPos, null, false) != 0)
                    {
                        continue;
                    }

                    BridgeLink strut = bc.AddLink(
                        BridgeLinkType.Steel,
                        endPos,
                        candPos,
                        BuildTrackMode.NoTrack,
                        false,
                        true,
                        false,
                        false,
                        null);
                    if (strut != null)
                    {
                        anyAdded = true;
                    }
                }
            }
            finally
            {
                bc.EndUndoGroup();
                IsApplyingAutoStrut = false;
            }

            if (anyAdded)
            {
                bc.FireBridgeChangedEvent(false);
            }
        }

        private static bool SegmentIntersectsAnyExistingLink(Vector2 a, Vector2 b, List<BridgeLink> links)
        {
            if (links == null) return false;
            for (int i = 0; i < links.Count; i++)
            {
                BridgeLink l = links[i];
                if (l == null || l.GetJoint(0) == null || l.GetJoint(1) == null) continue;
                Vector2 c = l.GetJointPosition(0);
                Vector2 d = l.GetJointPosition(1);
                if (SegmentsCrossOrOverlap(a, b, c, d))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool SegmentsCrossOrOverlap(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            const float shareEps = 0.0001f;
            bool sharesEndpoint =
                (a - c).sqrMagnitude <= shareEps || (a - d).sqrMagnitude <= shareEps ||
                (b - c).sqrMagnitude <= shareEps || (b - d).sqrMagnitude <= shareEps;

            Vector2 ab = b - a;
            Vector2 cd = d - c;
            float crossDir = Cross2D(ab, cd);
            float scale = ab.magnitude * cd.magnitude;
            if (scale < 1e-6f) return false;

            if (sharesEndpoint)
            {
                if (Mathf.Abs(crossDir) <= scale * 0.01f)
                {
                    if ((a - c).sqrMagnitude <= shareEps && VectorsCollinearSameDir(b - a, d - c)) return true;
                    if ((a - d).sqrMagnitude <= shareEps && VectorsCollinearSameDir(b - a, c - d)) return true;
                    if ((b - c).sqrMagnitude <= shareEps && VectorsCollinearSameDir(a - b, d - c)) return true;
                    if ((b - d).sqrMagnitude <= shareEps && VectorsCollinearSameDir(a - b, c - d)) return true;
                }
                return false;
            }

            float d1 = Cross2D(ab, c - a);
            float d2 = Cross2D(ab, d - a);
            float d3 = Cross2D(cd, a - c);
            float d4 = Cross2D(cd, b - c);

            if (((d1 > 0f && d2 < 0f) || (d1 < 0f && d2 > 0f))
                && ((d3 > 0f && d4 < 0f) || (d3 < 0f && d4 > 0f)))
            {
                return true;
            }

            const float colDistSq = 0.005f * 0.005f;
            float abSq = ab.sqrMagnitude;
            float cdSq = cd.sqrMagnitude;
            if (d1 * d1 <= colDistSq * abSq && PointOnSegment(c, a, b, 0.005f)) return true;
            if (d2 * d2 <= colDistSq * abSq && PointOnSegment(d, a, b, 0.005f)) return true;
            if (d3 * d3 <= colDistSq * cdSq && PointOnSegment(a, c, d, 0.005f)) return true;
            if (d4 * d4 <= colDistSq * cdSq && PointOnSegment(b, c, d, 0.005f)) return true;

            return false;
        }

        private static float Cross2D(Vector2 u, Vector2 v)
        {
            return u.x * v.y - u.y * v.x;
        }

        private static bool VectorsCollinearSameDir(Vector2 u, Vector2 v)
        {
            return Vector2.Dot(u.normalized, v.normalized) > 0.995f;
        }

        private static bool PointOnSegment(Vector2 p, Vector2 a, Vector2 b, float eps)
        {
            return p.x >= Mathf.Min(a.x, b.x) - eps && p.x <= Mathf.Max(a.x, b.x) + eps
                && p.y >= Mathf.Min(a.y, b.y) - eps && p.y <= Mathf.Max(a.y, b.y) + eps;
        }

        private static bool IsInPlayableLevel()
        {
            if (!SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist())
            {
                return false;
            }
            LevelState st = SingletonInitializationBehaviour<LevelStateManager>.instance.state;
            return st != LevelState.Unloaded && st != LevelState.Intro;
        }

        private static bool IsInBuildState()
        {
            if (!SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist())
            {
                return false;
            }
            LevelState st = SingletonInitializationBehaviour<LevelStateManager>.instance.state;
            return st == LevelState.Build || st == LevelState.BuildWithPortals;
        }

        private static string GetCurrentLevelName()
        {
            if (!SingletonInitializationBehaviour<TargetManager>.DoesSingletonInstanceExist())
            {
                return string.Empty;
            }
            ATargetInfo info = SingletonInitializationBehaviour<TargetManager>.instance.SelectedTarget;
            return info != null && !string.IsNullOrEmpty(info.name) ? info.name : string.Empty;
        }

        private static ATargetInfo FindTargetByName(LevelPackageHandler lph, string name)
        {
            if (lph == null || string.IsNullOrEmpty(name)) return null;

            List<ATargetInfo> all = GetAllBuiltInTargets(lph);
            if (all != null)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    ATargetInfo t = all[i];
                    if (t != null && string.Equals(t.name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        return t;
                    }
                }
            }

            if (lph.levelPackages != null)
            {
                for (int i = 0; i < lph.levelPackages.Count; i++)
                {
                    PackageInfo pkg = lph.levelPackages[i];
                    if (pkg == null || pkg.targets == null) continue;
                    for (int j = 0; j < pkg.targets.Count; j++)
                    {
                        ATargetInfo t = pkg.targets[j];
                        if (t != null && string.Equals(t.name, name, StringComparison.OrdinalIgnoreCase))
                        {
                            return t;
                        }
                    }
                }
            }

            return null;
        }

        private string GetEffectivePlayerName()
        {
            string n = !string.IsNullOrEmpty(_nameInput)
                ? _nameInput.Trim()
                : (Plugin.CfgPlayerName != null ? Plugin.CfgPlayerName.Value : "Player");
            return string.IsNullOrEmpty(n) ? "Player" : n;
        }

        private void FlushPendingPlayerName()
        {
            _nameDirty = false;
            _nameDirtyTimer = 0f;
            string effective = GetEffectivePlayerName();
            if (Plugin.CfgPlayerName != null)
            {
                Plugin.CfgPlayerName.Value = effective;
            }
            if (IsConnected)
            {
                Transport.Send(PacketCodec.BuildPlayerName(effective));
            }
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i]) return false;
            }
            return true;
        }
    }
}
