using System;
using ClockStone;
using HarmonyLib;
using UnityEngine;

namespace BcpLanCoop.Patches
{
    [HarmonyPatch]
    public static class CoopPatches
    {
        public class EndBuildState
        {
            public int PrevLinkCount;
            public Vector2 StartPos;
            public BridgeLinkType BuildType;
            public bool RunSmartStrut;
        }

        [HarmonyPatch(typeof(TargetProfile), "IsTargetUnlocked")]
        [HarmonyPostfix]
        private static void TargetProfile_IsTargetUnlocked_Postfix(IProfileUnlockable target, ref bool __result)
        {
            CoopSession session = CoopSession.Instance;
            ATargetInfo info = target as ATargetInfo;
            if (session != null && session.IsClient && session.IsConnected && info != null)
            {
                __result = session.IsTargetUnlockedByHost(info);
            }
        }

        [HarmonyPatch(typeof(TargetProfile), "IsLevelPackageUnlocked")]
        [HarmonyPostfix]
        private static void TargetProfile_IsLevelPackageUnlocked_Postfix(PackageInfo package, ref bool __result)
        {
            CoopSession session = CoopSession.Instance;
            if (session != null && session.IsClient && session.IsConnected)
            {
                __result = session.IsPackageUnlockedByHost(package);
            }
        }

        [HarmonyPatch(typeof(ALevelTargetInfo), "DifficultyUnlocked")]
        [HarmonyPostfix]
        private static void ALevelTargetInfo_DifficultyUnlocked_Postfix(ref bool __result)
        {
            CoopSession session = CoopSession.Instance;
            if (session != null && session.IsClient && session.IsConnected)
            {
                __result = true;
            }
        }

        [HarmonyPatch(typeof(Profile), "Write")]
        [HarmonyPrefix]
        private static bool Profile_Write_Prefix()
        {
            CoopSession session = CoopSession.Instance;
            return session == null || !session.ShouldProtectLocalSave;
        }

        [HarmonyPatch(typeof(TargetProfile), "SetTargetDone")]
        [HarmonyPrefix]
        private static bool TargetProfile_SetTargetDone_Prefix()
        {
            CoopSession session = CoopSession.Instance;
            return session == null || !session.ShouldProtectLocalSave;
        }

        [HarmonyPatch(typeof(TargetProfile), "SetHighScore")]
        [HarmonyPrefix]
        private static bool TargetProfile_SetHighScore_Prefix()
        {
            CoopSession session = CoopSession.Instance;
            return session == null || !session.ShouldProtectLocalSave;
        }

        [HarmonyPatch(typeof(TargetProfile), "Save")]
        [HarmonyPrefix]
        private static bool TargetProfile_Save_Prefix()
        {
            CoopSession session = CoopSession.Instance;
            return session == null || !session.ShouldProtectLocalSave;
        }

        [HarmonyPatch(typeof(TargetProfile), "SetNumberOfLevelStarts")]
        [HarmonyPrefix]
        private static bool TargetProfile_SetNumberOfLevelStarts_Prefix()
        {
            CoopSession session = CoopSession.Instance;
            return session == null || !session.ShouldProtectLocalSave;
        }

        [HarmonyPatch(typeof(TargetProfile), "DeleteSavegame")]
        [HarmonyPrefix]
        private static bool TargetProfile_DeleteSavegame_Prefix()
        {
            CoopSession session = CoopSession.Instance;
            return session == null || !session.ShouldProtectLocalSave;
        }

        [HarmonyPatch(typeof(AutomaticSavegameLoader), "Load")]
        [HarmonyPrefix]
        private static bool AutomaticSavegameLoader_Load_Prefix()
        {
            CoopSession session = CoopSession.Instance;
            return session == null || !session.ShouldSkipClientAutoSaveLoad;
        }

        [HarmonyPatch(typeof(LevelSavegame), "Load")]
        [HarmonyPostfix]
        private static void LevelSavegame_Load_Postfix()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.NotifyLocalBridgeSlotLoaded();
            }
        }

        [HarmonyPatch(typeof(LevelStateManager), "LevelFinishedLoading")]
        [HarmonyPostfix]
        private static void LevelStateManager_LevelFinishedLoading_Postfix()
        {
            CoopSession session = CoopSession.Instance;
            if (session == null || !session.IsConnected) return;

            if (session.IsHost)
            {
                session.NotifyHostEnteredLevel();
            }
            else if (session.IsClient)
            {
                session.NotifyClientFinishedLoadingLevel();
            }
        }

        [HarmonyPatch(typeof(ExitLevelButton), "OnClicked")]
        [HarmonyPrefix]
        private static void ExitLevelButton_OnClicked_Prefix()
        {
            CoopSession session = CoopSession.Instance;
            if (session == null) return;

            if (session.IsHost)
            {
                session.NotifyHostExitedLevel();
            }
            else if (session.IsClient)
            {
                session.NotifyClientManualExit();
            }
        }

        [HarmonyPatch(typeof(BridgeController), "FireBridgeChangedEvent")]
        [HarmonyPostfix]
        private static void BridgeController_FireBridgeChangedEvent_Postfix(bool wasLoaded)
        {
            CoopSession session = CoopSession.Instance;
            if (session != null && !session.IsRestoringBridge)
            {
                session.MarkBridgeDirty();
            }
        }

        [HarmonyPatch(typeof(BridgeController), "RestoreBridge")]
        [HarmonyPrefix]
        private static void BridgeController_RestoreBridge_Prefix()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.BeginRestoreBridge();
            }
        }

        [HarmonyPatch(typeof(BridgeController), "RestoreBridge")]
        [HarmonyFinalizer]
        private static void BridgeController_RestoreBridge_Finalizer()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.EndRestoreBridge();
            }
        }

        [HarmonyPatch(typeof(LevelEditorObjectRegistry), "Add")]
        [HarmonyPostfix]
        private static void LevelEditorObjectRegistry_Add_Postfix()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.MarkEditorObjectsDirty();
            }
        }

        [HarmonyPatch(typeof(LevelEditorObjectRegistry), "Remove")]
        [HarmonyPostfix]
        private static void LevelEditorObjectRegistry_Remove_Postfix()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.MarkEditorObjectsDirty();
            }
        }

        [HarmonyPatch(typeof(LevelEditorObjectPivotMover), "EndMovement")]
        [HarmonyPostfix]
        private static void LevelEditorObjectPivotMover_EndMovement_Postfix()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.MarkEditorObjectsDirty();
            }
        }

        [HarmonyPatch(typeof(LevelEditorObjectFlipper), "Flip")]
        [HarmonyPostfix]
        private static void LevelEditorObjectFlipper_Flip_Postfix()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.MarkEditorObjectsDirty();
            }
        }

        [HarmonyPatch(typeof(LevelEditorObjectAdder), "EndAdding")]
        [HarmonyPostfix]
        private static void LevelEditorObjectAdder_EndAdding_Postfix()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.MarkEditorObjectsDirty();
            }
        }

        [HarmonyPatch(typeof(SetLevelEditorObjectTransformUndoStep), "Perform")]
        [HarmonyPostfix]
        private static void SetLevelEditorObjectTransformUndoStep_Perform_Postfix()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.MarkEditorObjectsDirty();
            }
        }

        [HarmonyPatch(typeof(SnapLevelEditorObjectUndoStep), "Perform")]
        [HarmonyPostfix]
        private static void SnapLevelEditorObjectUndoStep_Perform_Postfix()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.MarkEditorObjectsDirty();
            }
        }

        [HarmonyPatch(typeof(UnsnapLevelEditorObjectUndoStep), "Perform")]
        [HarmonyPostfix]
        private static void UnsnapLevelEditorObjectUndoStep_Perform_Postfix()
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.MarkEditorObjectsDirty();
            }
        }

        [HarmonyPatch(typeof(LevelStateManager), "BuildMode")]
        [HarmonyPrefix]
        private static void LevelStateManager_BuildMode_Prefix(LevelStateManager __instance, bool reset)
        {
            CoopSession session = CoopSession.Instance;
            if (session == null || !session.IsConnected || session.IsApplyingRemoteState || session.IsSuppressingStateSync || session.IsClientTransitioningLevel())
            {
                return;
            }
            if (__instance.state != LevelState.Build && __instance.state != LevelState.BuildWithPortals)
            {
                session.NotifyLocalLevelStateChange(LevelState.Build, 0, reset);
            }
        }

        [HarmonyPatch(typeof(LevelStateManager), "SimulationMode")]
        [HarmonyPrefix]
        private static void LevelStateManager_SimulationMode_Prefix(LevelStateManager __instance, bool reset)
        {
            CoopSession session = CoopSession.Instance;
            if (session == null || !session.IsConnected || session.IsApplyingRemoteState || session.IsSuppressingStateSync || session.IsClientTransitioningLevel())
            {
                return;
            }
            if (__instance.state != LevelState.Simulate || reset)
            {
                session.NotifyLocalLevelStateChange(LevelState.Simulate, 0, reset);
            }
        }

        [HarmonyPatch(typeof(LevelStateManager), "DriveMode")]
        [HarmonyPrefix]
        private static void LevelStateManager_DriveMode_Prefix(LevelStateManager __instance, bool reset)
        {
            CoopSession session = CoopSession.Instance;
            if (session == null || !session.IsConnected || session.IsApplyingRemoteState || session.IsSuppressingStateSync || session.IsClientTransitioningLevel())
            {
                return;
            }
            int difficulty = SingletonInitializationBehaviour<LevelController>.DoesSingletonInstanceExist()
                ? (int)SingletonInitializationBehaviour<LevelController>.instance.currentDifficulty
                : 0;
            if (__instance.state != LevelState.Drive || reset || difficulty != session.LastSyncedDriveDifficulty)
            {
                session.NotifyLocalLevelStateChange(LevelState.Drive, difficulty, reset);
            }
        }

        [HarmonyPatch(typeof(LevelStateManager), "Pause", new Type[0])]
        [HarmonyPrefix]
        private static void LevelStateManager_Pause_Prefix(LevelStateManager __instance, out bool __state)
        {
            __state = __instance != null && (__instance.state == LevelState.Drive || __instance.state == LevelState.Simulate);
        }

        [HarmonyPatch(typeof(LevelStateManager), "Pause", new Type[0])]
        [HarmonyPostfix]
        private static void LevelStateManager_Pause_Postfix(bool __state)
        {
            if (!__state) return;
            CoopSession session = CoopSession.Instance;
            if (session == null || !session.IsConnected || session.IsApplyingRemoteState || session.IsClientTransitioningLevel())
            {
                return;
            }
            session.NotifyPauseStateChanged(true, false);
        }

        [HarmonyPatch(typeof(LevelStateManager), "UnPause", new Type[] { typeof(bool) })]
        [HarmonyPrefix]
        private static void LevelStateManager_UnPause_Prefix(LevelStateManager __instance, out bool __state)
        {
            __state = __instance != null && __instance.state == LevelState.Pause;
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.IsSuppressingStateSync = true;
            }
        }

        [HarmonyPatch(typeof(LevelStateManager), "UnPause", new Type[] { typeof(bool) })]
        [HarmonyFinalizer]
        private static void LevelStateManager_UnPause_Finalizer(bool reset, bool __state, Exception __exception)
        {
            CoopSession session = CoopSession.Instance;
            if (session != null)
            {
                session.IsSuppressingStateSync = false;
            }
            if (__exception == null && __state && session != null && session.IsConnected && !session.IsApplyingRemoteState && !session.IsClientTransitioningLevel())
            {
                session.NotifyPauseStateChanged(false, reset);
            }
        }

        [HarmonyPatch(typeof(BridgeBuilder), "SetCurrentBuildType")]
        [HarmonyPostfix]
        private static void BridgeBuilder_SetCurrentBuildType_Postfix()
        {
            if (!CoopSession.IsApplyingMaterialHotkey)
            {
                CoopSession.ForcedSteelTrackMode = BuildTrackMode.Auto;
            }
        }

        [HarmonyPatch(typeof(BridgeController), "AddLink", new Type[]
        {
            typeof(BridgeLinkType),
            typeof(Vector2),
            typeof(Vector2),
            typeof(BuildTrackMode),
            typeof(bool),
            typeof(bool),
            typeof(bool),
            typeof(bool),
            typeof(Vector2?)
        })]
        [HarmonyPrefix]
        private static void BridgeController_AddLink_Prefix(
            BridgeLinkType type,
            ref BuildTrackMode trackMode,
            bool isLoading)
        {
            if (isLoading) return;
            if (type != BridgeLinkType.Steel) return;
            if (trackMode != BuildTrackMode.Auto) return;
            if (CoopSession.ForcedSteelTrackMode == BuildTrackMode.Auto) return;
            if (CoopSession.IsApplyingAutoStrut) return;

            CoopSession session = CoopSession.Instance;
            if (session != null && session.IsApplyingRemoteBridge) return;

            trackMode = CoopSession.ForcedSteelTrackMode;
        }

        [HarmonyPatch(typeof(BridgeBuilder), "EndBuildingElement")]
        [HarmonyPrefix]
        private static void BridgeBuilder_EndBuildingElement_Prefix(
            BridgeBuilder __instance,
            ref bool alsoBuildStruttings,
            ref EndBuildState __state)
        {
            __state = null;
            if (__instance == null) return;
            if (!SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist()) return;

            bool ctrlHeld = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            if (Plugin.CfgCtrlSmartAutoStrut == null || !Plugin.CfgCtrlSmartAutoStrut.Value || !ctrlHeld)
            {
                return;
            }

            BridgeController bc = SingletonInitializationBehaviour<BridgeController>.instance;
            EndBuildState st = new EndBuildState();
            st.PrevLinkCount = bc._GetLinkList(false).Count;
            st.StartPos = __instance.GetBuildingStartPosition();
            st.BuildType = __instance.GetCurrentBuildType();
            st.RunSmartStrut = true;
            __state = st;

            alsoBuildStruttings = false;
        }

        [HarmonyPatch(typeof(BridgeBuilder), "EndBuildingElement")]
        [HarmonyPostfix]
        private static void BridgeBuilder_EndBuildingElement_Postfix(
            BridgeBuilder __instance,
            BridgeJoint __result,
            EndBuildState __state)
        {
            if (__state == null || !__state.RunSmartStrut) return;
            if (!SingletonInitializationBehaviour<BridgeController>.DoesSingletonInstanceExist()) return;

            CoopSession.TryBuildNonCrossingAutoStruts(__instance, __result, __state.PrevLinkCount, __state.StartPos, __state.BuildType);
        }

        [HarmonyPatch(typeof(LevelStateManager), "OnApplicationPause")]
        [HarmonyPrefix]
        private static bool LevelStateManager_OnApplicationPause_Prefix(bool pause)
        {
            if (pause && Plugin.CfgNoPauseOnAltTab != null && Plugin.CfgNoPauseOnAltTab.Value)
            {
                return false;
            }
            return true;
        }

        private static bool ShouldBlockDefaultNumberHotkey(string key)
        {
            if (Plugin.CfgMaterialHotkeys == null || !Plugin.CfgMaterialHotkeys.Value)
            {
                return false;
            }
            if (CoopSession.IsOverlayBlockingKeyboard())
            {
                return false;
            }
            if (!SingletonInitializationBehaviour<LevelStateManager>.DoesSingletonInstanceExist())
            {
                return false;
            }

            LevelState state = SingletonInitializationBehaviour<LevelStateManager>.instance.state;
            if (state != LevelState.Build && state != LevelState.BuildWithPortals)
            {
                return false;
            }

            return key == "Simulate" || key == "BuildMode" || key == "DriveMode";
        }

        [HarmonyPatch(typeof(PortalInputActions), "_OnKeyboardAxisInputAsButton")]
        [HarmonyPrefix]
        private static bool PortalInputActions_KeyboardButton_Prefix(string key)
        {
            if (CoopSession.IsOverlayTextFieldFocused()) return false;
            return !ShouldBlockDefaultNumberHotkey(key);
        }

        [HarmonyPatch(typeof(IngameInputActions), "_OnKeyboardAxisInputAsButton")]
        [HarmonyPrefix]
        private static bool IngameInputActions_KeyboardButton_Prefix(string key)
        {
            if (CoopSession.IsOverlayTextFieldFocused()) return false;
            return !ShouldBlockDefaultNumberHotkey(key);
        }

        [HarmonyPatch(typeof(IngameInputActions), "IsPositionBlockedByGui", new Type[0])]
        [HarmonyPostfix]
        private static void IngameInputActions_IsPositionBlockedByGui_Postfix(ref bool __result)
        {
            if (CoopSession.IsPointerOverOverlay())
            {
                __result = true;
            }
        }
    }
}
