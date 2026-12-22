using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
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

        public readonly LanTransport Transport = new LanTransport();

        private readonly HashSet<string> _hostUnlockedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _hostUnlockedPackages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public bool IsApplyingRemoteBridge { get; private set; }
        public bool IsApplyingRemoteEditorObjects { get; private set; }
        public bool IsApplyingRemoteState { get; private set; }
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
        private Rect _windowRect = new Rect(20f, 20f, 390f, WindowMinHeight);
        private const float WindowMinHeight = 456f;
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

            Transport.OnPeerConnected += HandlePeerConnected;
            Transport.OnPeerDisconnected += HandlePeerDisconnected;
            Transport.OnPacketReceived += HandlePacketReceived;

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
            if (Plugin.CfgNoPauseOnAltTab != null && Plugin.CfgNoPauseOnAltTab.Value)
            {
                Application.runInBackground = true;
            }

            Transport.PumpMainThread();

            KeyCode toggleKey = Plugin.CfgToggleKey != null ? Plugin.CfgToggleKey.Value : KeyCode.F8;
            if (Input.GetKeyDown(toggleKey))
            {
                ShowWindow = !ShowWindow;
                if (ShowWindow)
                {
                    _cachedLanIps = LanTransport.GetLocalLanIPv4s();
                }
                else
                {
                    GUIUtility.keyboardControl = 0;
                    _isDraggingWindow = false;
                }
            }

            if (Plugin.CfgMaterialHotkeys != null
                && Plugin.CfgMaterialHotkeys.Value
                && !IsUiTextFieldFocused()
                && IsInPlayableLevel()
                && IsInBuildState())
            {
                if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1))
                {
                    SelectMaterialPreset(0);
                }
                else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2))
                {
                    SelectMaterialPreset(1);
                }
                else if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3))
                {
                    SelectMaterialPreset(2);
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
        }

        public void OnDestroy()
        {
            Transport.OnPeerConnected -= HandlePeerConnected;
            Transport.OnPeerDisconnected -= HandlePeerDisconnected;
            Transport.OnPacketReceived -= HandlePacketReceived;
            Transport.Stop();

            _speedHud.Destroy();
            DestroyFrames(ref _localCursorFrames);
            DestroyFrames(ref _remoteCursorFrames);
            DestroyTexture(ref _cursorTex);
            DestroyTexture(ref _defaultArrowTex);

            if (ReferenceEquals(Instance, this))
            {
                Instance = null;
            }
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
            _bridgeDirty = false;
            _bridgeDirtyTimer = 0f;
            _editorObjectsDirty = false;
            _editorObjectsDirtyTimer = 0f;
            _lastBridgeBytes = null;
            _lastEditorBytes = null;
            _knownLinks.Clear();
            _lastSentGhosts.Clear();
            _remoteGhosts.Clear();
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
            _pendingSendLevelEnter = false;
            _bridgeDirty = false;
            _bridgeDirtyTimer = 0f;
            _editorObjectsDirty = false;
            _editorObjectsDirtyTimer = 0f;
            _lastBridgeBytes = null;
            _lastEditorBytes = null;
            _knownLinks.Clear();
            _lastSentGhosts.Clear();
            _remoteGhosts.Clear();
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
            _remoteGhosts.Clear();
            _remoteCursorVisible = false;
            _remotePlayerName = "Friend";
            _lastBridgeBytes = null;
            _lastEditorBytes = null;
            _knownLinks.Clear();
            _lastSentGhosts.Clear();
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
            _remoteCursorVisible = false;
            _remotePlayerName = "Friend";
            _remoteGhosts.Clear();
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
            _lastSentCursorWorld = Vector2.negativeInfinity;
            _lastSentCursorHidden = false;
            ForcedSteelTrackMode = BuildTrackMode.Auto;

            if (IsClient || Transport.Role == CoopRole.None)
            {
                _hostUnlockedTargets.Clear();
                _hostUnlockedPackages.Clear();
            }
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
                                Transport.Stop();
                                HandlePeerDisconnected(err);
                                return;
                            }

                            if (peerIsHost == IsHost)
                            {
                                string err = "Role mismatch (both peers configured as " + (IsHost ? "Host" : "Client") + ")";
                                _lastError = err;
                                Transport.Stop();
                                HandlePeerDisconnected(err);
                                return;
                            }

                            _remotePlayerName = string.IsNullOrEmpty(peerName) ? "Friend" : peerName;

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
                                    _pendingExitToMenu = false;
                                    _pendingInitialLevelState = hostState;
                                    _pendingInitialDifficulty = hostDiff;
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
                                    _pendingEnterLevelName = null;
                                    _awaitingInitialLevelSync = false;
                                    _pendingInitialLevelState = -1;
                                    _pendingExitToMenu = true;
                                    ClientExitToMenu();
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

                            _pendingExitToMenu = false;
                            _pendingInitialLevelState = -1;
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
                            _pendingEnterLevelName = null;
                            _awaitingInitialLevelSync = false;
                            _awaitingSyncTimer = 0f;
                            _awaitingSyncRetries = 0;
                            _isLoadingRemoteLevel = false;
                            _pendingInitialLevelState = -1;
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
                            string pName;
                            PacketCodec.ReadCursorPos(br, out wx, out wy, out vis, out pName);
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
                            if (!string.IsNullOrEmpty(pName))
                            {
                                _remotePlayerName = pName;
                            }
                            _remoteCursorLastSeenTime = Time.unscaledTime;
                            break;
                        }

                    case PacketType.BridgeDelta:
                        {
                            List<LinkRecord> added;
                            List<LinkRecord> removed;
                            PacketCodec.ReadBridgeDelta(br, out added, out removed);
                            if (IsClientTransitioningLevel()) return;
                            _awaitingInitialLevelSync = false;
                            _awaitingSyncTimer = 0f;
                            _awaitingSyncRetries = 0;
                            ApplyRemoteBridgeDelta(added, removed);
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
                SerializedBridge sb = bc.isSimulationRunning ? bc.GetStoredBridgeForSerialization() : null;
                if (sb == null)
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
                _knownLinks = CaptureCurrentLinks(bc);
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
                        remainingKnown.RemoveAt(foundIdx);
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

                Transport.Send(PacketCodec.BuildBridgeDelta(added, remainingKnown));
            }
            catch (Exception ex)
            {
                if (Plugin.Log != null)
                {
                    Plugin.Log.LogError("SendBridgeDelta failed: " + ex);
                }
            }
        }

        private void ApplyRemoteBridgeDelta(List<LinkRecord> added, List<LinkRecord> removed)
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

                    bool changed = false;
                    if (removed != null)
                    {
                        JointMover jm = GetJointMover(bc);
                        for (int i = 0; i < removed.Count; i++)
                        {
                            LinkRecord rem = removed[i];
                            List<BridgeLink> liveLinks = bc._GetLinkList(false);
                            BridgeLink match = FindMatchingLink(liveLinks, rem, true);
                            if (match == null)
                            {
                                match = FindMatchingLink(liveLinks, rem, false);
                            }
                            if (match != null)
                            {
                                if (jm != null && jm.CurrentMovementContainsLink(match))
                                {
                                    jm.AbortMove();
                                }
                                bc.RemoveLink(match, false);
                                match.DestroyElement(false);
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
                                List<BridgeLink> liveLinks = bc._GetLinkList(false);
                                if (FindMatchingLink(liveLinks, add, true) != null)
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
                                    AddToKnownLinksIfMissing(add);
                                    changed = true;
                                    passProgress = true;
                                }
                                else
                                {
                                    nextPending.Add(add);
                                }
                            }
                            if (!passProgress)
                            {
                                break;
                            }
                            pendingAdd = nextPending;
                        }
                    }

                    if (changed)
                    {
                        bc.FireBridgeChangedEvent(true);
                    }
                    _lastBridgeBytes = null;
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
                    Plugin.Log.LogError("ApplyRemoteBridgeDelta failed: " + ex);
                }
            }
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
                    BridgeConstructorSerializer ser = new BridgeConstructorSerializer();
                    ser.SerializeWithLengthPrefix(ms, obj, typeof(SerializedLevelEditorObjects), PrefixStyle.Base128, 0);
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
                    BridgeConstructorSerializer ser = new BridgeConstructorSerializer();
                    deserialized = ser.DeserializeWithLengthPrefix(ms, null, typeof(SerializedLevelEditorObjects), PrefixStyle.Base128, 0) as SerializedLevelEditorObjects;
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
                    }
                    else if (targetState == LevelState.Simulate)
                    {
                        lsm.SimulationMode(effectiveReset);
                    }
                    else if (targetState == LevelState.Drive)
                    {
                        if (SingletonInitializationBehaviour<LevelController>.DoesSingletonInstanceExist())
                        {
                            SingletonInitializationBehaviour<LevelController>.instance.currentDifficulty = (SerializedLevel.Mode)difficulty;
                        }
                        lsm.DriveMode(effectiveReset);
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
                _remoteGhosts.Clear();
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
                _remoteGhosts.Clear();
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
                    Transport.Send(PacketCodec.BuildCursorPos(0f, 0f, false, GetEffectivePlayerName()));
                }
                else if (Time.unscaledTime - _lastCursorKeepaliveTime >= 0.4f)
                {
                    _lastCursorKeepaliveTime = Time.unscaledTime;
                    Transport.Send(PacketCodec.BuildCursorPos(0f, 0f, false, GetEffectivePlayerName()));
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
            Transport.Send(PacketCodec.BuildCursorPos(world2.x, world2.y, true, GetEffectivePlayerName()));
        }

        private void SendLocalBuildPreview()
        {
            if (!IsConnected) return;

            List<GhostLinkRecord> current = new List<GhostLinkRecord>();
            if (IsInPlayableLevel() && IsInBuildState() && SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist())
            {
                BridgeController bc = SingletonInitializationBehaviour<BridgeController>.instance;
                List<BridgeLink> previewLinks = bc._GetLinkList(true);
                if (previewLinks != null)
                {
                    for (int i = 0; i < previewLinks.Count && current.Count < PacketCodec.MaxGhostLinks; i++)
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
                        current.Add(gr);
                    }
                }
            }

            if (Time.unscaledTime - _lastGhostsKeepaliveTime < 0.3f && GhostsEqual(current, _lastSentGhosts))
            {
                return;
            }

            _lastSentGhosts = current;
            _lastGhostsKeepaliveTime = Time.unscaledTime;
            Transport.Send(PacketCodec.BuildBuildPreview(current));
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
            DrawRemoteBuildPreview();
            DrawRemoteCursor();

            if (!ShowWindow) return;

            Event ev = Event.current;
            if (ev != null && ev.type == EventType.MouseDown && !_windowRect.Contains(ev.mousePosition))
            {
                GUIUtility.keyboardControl = 0;
            }

            HandleWindowDrag();

            string title = "BCP LAN Co-op v" + Plugin.PluginVersion + " (F8)";
            GUI.Box(_windowRect, title);
            DrawWindowContents(_windowRect);
        }

        private void HandleWindowDrag()
        {
            Event ev = Event.current;
            if (ev == null) return;

            Rect headerRect = new Rect(_windowRect.x, _windowRect.y, _windowRect.width, 28f);
            if (ev.type == EventType.MouseDown && ev.button == 0 && headerRect.Contains(ev.mousePosition))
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

        private void DrawWindowContents(Rect r)
        {
            float x = r.x + 12f;
            float w = r.width - 24f;
            float y = r.y + 30f;

            GUIStyle wrappedLabel = new GUIStyle(GUI.skin.label);
            wrappedLabel.wordWrap = true;

            GUI.Label(new Rect(x, y, w, 22f), "Status: " + Transport.StatusText);
            y += 22f;

            if (!string.IsNullOrEmpty(_lastError))
            {
                float errHeight = Mathf.Max(22f, wrappedLabel.CalcHeight(new GUIContent(_lastError), w));
                Color prevColor = GUI.color;
                GUI.color = new Color(1f, 0.45f, 0.45f, 1f);
                GUI.Label(new Rect(x, y, w, errHeight), _lastError, wrappedLabel);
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
            y += 28f;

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
                        if (Plugin.CfgPort != null) Plugin.CfgPort.Value = port;
                        _lastError = string.Empty;
                        _cachedLanIps = LanTransport.GetLocalLanIPv4s();
                        Transport.StartHost(port);
                    }
                    else
                    {
                        _lastError = "Invalid port";
                    }
                }
                y += 30f;

                GUI.Label(new Rect(x, y, 45f, 22f), "IP:");
                _ipInput = GUI.TextField(new Rect(x + 48f, y, w - 154f, 22f), _ipInput ?? "127.0.0.1");
                if (GUI.Button(new Rect(x + w - 98f, y, 98f, 24f), "Join"))
                {
                    int port;
                    if (int.TryParse(_portInput, out port) && port >= 1 && port <= 65535)
                    {
                        FlushPendingPlayerName();
                        if (Plugin.CfgLastHostIp != null) Plugin.CfgLastHostIp.Value = (_ipInput ?? string.Empty).Trim();
                        if (Plugin.CfgPort != null) Plugin.CfgPort.Value = port;
                        _lastError = string.Empty;
                        Transport.ConnectToHost(_ipInput, port);
                    }
                    else
                    {
                        _lastError = "Invalid port";
                    }
                }
                y += 28f;

                if (_cachedLanIps.Count > 0)
                {
                    string ipList = string.Join(", ", _cachedLanIps.ToArray());
                    string ipText = "Your LAN IP(s): " + ipList;
                    float textW = w - 58f;
                    float ipHeight = Mathf.Max(22f, wrappedLabel.CalcHeight(new GUIContent(ipText), textW));
                    GUI.Label(new Rect(x, y, textW, ipHeight), ipText, wrappedLabel);
                    if (GUI.Button(new Rect(x + w - 54f, y, 54f, 22f), "Copy"))
                    {
                        GUIUtility.systemCopyBuffer = _cachedLanIps[0];
                    }
                    y += ipHeight + 4f;
                }
            }
            else
            {
                if (IsHost && _cachedLanIps.Count > 0)
                {
                    int portVal = Plugin.CfgPort != null ? Plugin.CfgPort.Value : 27055;
                    string hostText = string.Format("Friend IP: {0} : {1}", string.Join(" / ", _cachedLanIps.ToArray()), portVal);
                    float textW = w - 58f;
                    float ipHeight = Mathf.Max(22f, wrappedLabel.CalcHeight(new GUIContent(hostText), textW));
                    GUI.Label(new Rect(x, y, textW, ipHeight), hostText, wrappedLabel);
                    if (GUI.Button(new Rect(x + w - 54f, y, 54f, 22f), "Copy"))
                    {
                        GUIUtility.systemCopyBuffer = _cachedLanIps[0];
                    }
                    y += ipHeight + 4f;
                }

                if (IsClient && Plugin.CfgSaveClientProgress != null)
                {
                    bool saveProgress = GUI.Toggle(new Rect(x, y, w, 22f), Plugin.CfgSaveClientProgress.Value, " Save progress to my local profile");
                    if (saveProgress != Plugin.CfgSaveClientProgress.Value)
                    {
                        Plugin.CfgSaveClientProgress.Value = saveProgress;
                    }
                    y += 24f;
                }

                string levelDisplay = IsInPlayableLevel() ? GetCurrentLevelName() : "Main Menu";
                GUI.Label(new Rect(x, y, w, 22f), "Level: " + levelDisplay);
                y += 22f;

                if (IsConnected && IsInPlayableLevel())
                {
                    float halfW = (w - 8f) * 0.5f;
                    if (GUI.Button(new Rect(x, y, halfW, 24f), "Sync Bridge Now"))
                    {
                        SendCurrentBridgeAndEditorObjects(true);
                    }
                    if (GUI.Button(new Rect(x + halfW + 8f, y, halfW, 24f), "Disconnect"))
                    {
                        Transport.Stop();
                        HandlePeerDisconnected("Disconnected");
                    }
                    y += 30f;
                }
                else
                {
                    if (GUI.Button(new Rect(x, y, w, 24f), "Disconnect"))
                    {
                        Transport.Stop();
                        HandlePeerDisconnected("Disconnected");
                    }
                    y += 30f;
                }
            }

            GUI.Label(new Rect(x, y, w, 22f), "Cursor Icon (PNG/JPG/CUR/ICO/ANI):");
            y += 22f;

            _cursorPathInput = GUI.TextField(new Rect(x, y, w - 122f, 22f), _cursorPathInput ?? string.Empty);
            if (GUI.Button(new Rect(x + w - 116f, y, 54f, 22f), "Load"))
            {
                LoadLocalCursorIcon(_cursorPathInput, true, true);
            }
            if (GUI.Button(new Rect(x + w - 58f, y, 58f, 22f), "Reset"))
            {
                ResetLocalCursorIcon(true);
            }
            y += 28f;

            if (Plugin.CfgCursorCenterHotspot != null)
            {
                bool centerHs = GUI.Toggle(new Rect(x, y, w, 22f), Plugin.CfgCursorCenterHotspot.Value, " Center click");
                if (centerHs != Plugin.CfgCursorCenterHotspot.Value)
                {
                    Plugin.CfgCursorCenterHotspot.Value = centerHs;
                    ReapplyLocalCursorSettings();
                }
                y += 24f;
            }

            GUI.Label(new Rect(x, y, 42f, 22f), "Size:");
            DrawSizeButton(x + 48f, y, 24);
            DrawSizeButton(x + 98f, y, 32);
            DrawSizeButton(x + 148f, y, 48);
            y += 28f;

            GUI.Label(new Rect(x, y, 52f, 22f), "Speed:");
            DrawSpeedButton(x + 56f, y, 1);
            DrawSpeedButton(x + 104f, y, 2);
            DrawSpeedButton(x + 152f, y, 3);
            DrawSpeedButton(x + 200f, y, 5);
            y += 28f;

            if (Plugin.CfgCtrlSmartAutoStrut != null)
            {
                bool smartStrut = GUI.Toggle(new Rect(x, y, w, 22f), Plugin.CfgCtrlSmartAutoStrut.Value, " Ctrl: skip crossing struts (non-crossing only)");
                if (smartStrut != Plugin.CfgCtrlSmartAutoStrut.Value)
                {
                    Plugin.CfgCtrlSmartAutoStrut.Value = smartStrut;
                }
                y += 26f;
            }

            KeyCode toggleKey = Plugin.CfgToggleKey != null ? Plugin.CfgToggleKey.Value : KeyCode.F8;
            GUI.Label(new Rect(x, y, w, 22f), string.Format("Press {0} to hide/show (drag header to move)", toggleKey));
            y += 26f;

            float desiredHeight = Mathf.Max(WindowMinHeight, y - r.y + 8f);
            if (Mathf.Abs(_windowRect.height - desiredHeight) > 0.5f)
            {
                _windowRect.height = desiredHeight;
                ClampWindowToScreen();
            }
        }

        private void DrawSpeedButton(float x, float y, int speed)
        {
            bool active = CurrentSimulationSpeed == speed;
            string label = active ? string.Format("[{0}x]", speed) : string.Format("{0}x", speed);
            if (GUI.Button(new Rect(x, y, 44f, 22f), label))
            {
                SetSimulationSpeed(speed, true);
            }
        }

        private void DrawSizeButton(float x, float y, int size)
        {
            int cur = Plugin.CfgCursorSize != null ? Plugin.CfgCursorSize.Value : 32;
            bool active = cur == size;
            string label = active ? string.Format("[{0}]", size) : size.ToString();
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
                if (ImageConversion.LoadImage(t, bytes, false))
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
                    c = new Color(1f, 0.25f, 0.25f, 0.65f);
                }
                else if (g.IsTrack)
                {
                    c = new Color(1f, 0.85f, 0.2f, 0.72f);
                    thickness = 7f;
                }
                else if (g.Type == BridgeLinkType.Cable)
                {
                    c = new Color(1f, 0.55f, 0.15f, 0.72f);
                    thickness = 3.5f;
                }
                else
                {
                    c = new Color(0.25f, 0.88f, 1f, 0.72f);
                    thickness = 5f;
                }

                float angle = Mathf.Atan2(delta.y, delta.x) * 57.29578f;

                GUI.color = c;
                GUI.matrix = Matrix4x4.TRS(new Vector3(p0.x, p0.y, 0f), Quaternion.Euler(0f, 0f, angle), Vector3.one);
                GUI.DrawTexture(new Rect(0f, -thickness * 0.5f, len, thickness), _cursorTex);

                GUI.matrix = prevMatrix;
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
            if (gx < -64f || gx > Screen.width + 64f || gy < -64f || gy > Screen.height + 64f)
            {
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
                    DrawShadowedLabel(new Rect(gx + (_remoteCursorSize - _remoteHotspotX) + 4f, gy - _remoteHotspotY * 0.25f, 180f, 22f), _remotePlayerName ?? "Friend");
                    return;
                }
            }

            EnsureDefaultArrowTex();
            if (_defaultArrowTex != null)
            {
                GUI.color = Color.white;
                GUI.DrawTexture(new Rect(gx, gy, _defaultArrowTex.width, _defaultArrowTex.height), _defaultArrowTex);
                GUI.color = prevColor;
                DrawShadowedLabel(new Rect(gx + 16f, gy + 14f, 180f, 22f), _remotePlayerName ?? "Friend");
            }
        }

        private static void DrawShadowedLabel(Rect rect, string text)
        {
            Color prev = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.85f);
            GUI.Label(new Rect(rect.x + 1f, rect.y + 1f, rect.width, rect.height), text);
            GUI.color = Color.white;
            GUI.Label(rect, text);
            GUI.color = prev;
        }

        private void EnsureCursorTex()
        {
            if (_cursorTex != null) return;
            _cursorTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _cursorTex.SetPixel(0, 0, Color.white);
            _cursorTex.Apply(false, false);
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
            Color32 fill = new Color32(0, 220, 255, 255);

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
            tex.Apply(false, false);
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
            if (Plugin.CfgPlayerName != null)
            {
                Plugin.CfgPlayerName.Value = GetEffectivePlayerName();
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
