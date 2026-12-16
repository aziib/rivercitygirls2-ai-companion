using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using RCG.UI.Screens;
using Rewired;
using Tools.BinaryRollback;
using TwoP5;
using UnityEngine;
using RCGInputManager = RCG.UI.InputManager;

namespace RCG2Companion
{
    /// <summary>
    /// Virtual local input handle for the AI companion.
    /// Subclasses RewiredInputHandle (with explicit IHandleInput overrides) so InputManager's
    /// internal foreach(RewiredInputHandle) loops never throw InvalidCastException while
    /// UpdateInput remains a clean no-op — all AI inputs are injected deterministically in
    /// BoltLinker.HandleInput Prefix.
    /// </summary>
    public class AIInputHandle : RewiredInputHandle, IHandleInput
    {
        public AIInputHandle(int playerID, Rewired.Player rewiredPlayer)
            : base(playerID, rewiredPlayer, 99990 + playerID)
        {
        }

        void IHandleInput.UpdateInput(int category, RCGInputManager manager)
        {
            // No-op: AI inputs are injected directly in BoltLinker.HandleInput Prefix.
        }

        bool IHandleInput.CheckActivate() => false;
    }

    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class RCG2CompanionPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.claude.rcg2companion";
        public const string PluginName = "RCG2 AI Companion";
        public const string PluginVersion = "1.1.0";

        internal static ManualLogSource Log;
        internal static RCG2CompanionPlugin Instance;

        // General & Controls
        public static ConfigEntry<bool> EnableOnStart;
        public static ConfigEntry<KeyCode> ToggleKey;
        public static ConfigEntry<KeyCode> SwapCharacterKey;
        public static ConfigEntry<bool> AllowSelectSwapOnGamepad;

        // HUD
        public static ConfigEntry<bool> ShowStatusToasts;
        public static ConfigEntry<bool> ShowYouMarkerOnSwap;
        public static ConfigEntry<bool> AlwaysShowYouMarker;
        public static ConfigEntry<bool> DebugOverlay;

        // Behaviour & Combat (full RCG1 parity!)
        public static ConfigEntry<float> FollowDistance;
        public static ConfigEntry<float> LeashDistance;
        public static ConfigEntry<float> ReturnDistance;
        public static ConfigEntry<float> TeleportDistance;
        public static ConfigEntry<float> BlockSkill;
        public static ConfigEntry<float> ComboInterval;
        public static ConfigEntry<bool> UseSpecials;
        public static ConfigEntry<float> SpecialMeterThreshold;
        public static ConfigEntry<bool> RecruitBeggingEnemies;
        public static ConfigEntry<bool> UseRecruitSupport;
        public static ConfigEntry<bool> RevivePlayer;

        // Navigation & Bosses
        public static ConfigEntry<bool> FollowMapExit;
        public static ConfigEntry<bool> AvoidPitsAndWalls;
        public static ConfigEntry<bool> PreferBossFocus;

        // Items, Menus & Respawn
        public static ConfigEntry<bool> AllowManualShopControl;
        public static ConfigEntry<bool> AutoShopHealthItem;
        public static ConfigEntry<bool> AllowManualPhoneControl;
        public static ConfigEntry<KeyCode> SwitchPhoneKey;
        public static ConfigEntry<bool> AutoConsumeHealthItem;
        public static ConfigEntry<float> CriticalHealthThreshold;
        public static ConfigEntry<bool> AllowRejoinAfterDeath;
        public static ConfigEntry<float> RejoinDelay;

        // Runtime state
        public static bool CompanionEnabled { get; private set; }
        public static bool CompanionActive => _aiHandle != null && _aiHandle.Active;
        public static bool Swapped { get; private set; }
        public static int HumanLocalSlot => Swapped ? 1 : 0;
        public static int AILocalSlot => Swapped ? 0 : 1;

        private static AIInputHandle _aiHandle;
        private static readonly CompanionBrain _brain = new CompanionBrain();
        private static Harmony _harmony;

        private static bool _swapRequested;
        private static bool _rawSelectHeld;
        private static float _swapCooldown;
        private static float _swapMarkerUntil;
        private static float _toastTimer;
        private static string _toastText = "";
        private static float _inGameDelay;
        private static float _simTeleportCooldown;

        // Cached GUI styles
        private static GUIStyle _markerStyle;
        private static GUIStyle _markerShadowStyle;
        private static GUIStyle _toastStyle;
        private static GUIStyle _toastShadowStyle;
        private static GUIStyle _bannerStyle;
        private static GUIStyle _badgeStyle;
        private static GUIStyle _debugStyle;

        internal static void LogInfo(string msg) => Log?.LogInfo(msg);
        internal static void LogWarn(string msg) => Log?.LogWarning(msg);

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            EnableOnStart = Config.Bind("General", "EnableOnStart", true, "Automatically drop in the AI companion when gameplay starts.");
            ToggleKey = Config.Bind("General", "ToggleKey", KeyCode.F8, "Hotkey to toggle the AI companion ON/OFF during gameplay.");
            SwapCharacterKey = Config.Bind("Controls", "SwapCharacterKey", KeyCode.Tab, "Keyboard key to swap control between P1 and P2 during gameplay.");
            AllowSelectSwapOnGamepad = Config.Bind("Controls", "AllowSelectSwapOnGamepad", true, "Press Select/Back/View/Share/Minus on gamepad during gameplay to swap control between P1 and P2.");

            ShowStatusToasts = Config.Bind("HUD", "ShowStatusToasts", true, "Show brief status messages when toggling AI, swapping characters, recruiting enemies, or auto-healing.");
            ShowYouMarkerOnSwap = Config.Bind("HUD", "ShowYouMarkerOnSwap", true, "Show a floating '▼ YOU ▼' marker above your character for 2.5 seconds whenever you swap characters (matches RCG1).");
            AlwaysShowYouMarker = Config.Bind("HUD", "AlwaysShowYouMarker", false, "Keep the '▼ YOU ▼' head marker visible permanently instead of fading out after 2.5 seconds.");
            DebugOverlay = Config.Bind("HUD", "DebugOverlay", false, "Show live AI state, navigation, and boss tactics debug HUD.");

            FollowDistance = Config.Bind("Behaviour", "FollowDistance", 1.6f, "How far behind you the AI walks when no enemies are in sight.");
            LeashDistance = Config.Bind("Behaviour", "LeashDistance", 7.0f, "Maximum horizontal distance from you that the AI will chase regular enemies.");
            ReturnDistance = Config.Bind("Behaviour", "ReturnDistance", 5.0f, "Base separation threshold before the AI disengages to catch up when you move far away.");
            TeleportDistance = Config.Bind("Behaviour", "TeleportDistance", 14.0f, "If the AI gets separated farther than this (or stuck behind an uncrossable pit), warp it safely to your last ground spot.");
            BlockSkill = Config.Bind("Behaviour", "BlockSkill", 0.72f, new ConfigDescription("Chance (0-1) to block/parry an incoming melee attack.", new AcceptableValueRange<float>(0f, 1f)));
            ComboInterval = Config.Bind("Behaviour", "ComboInterval", 0.16f, new ConfigDescription("Seconds between light attack presses in a combo.", new AcceptableValueRange<float>(0.08f, 0.5f)));
            UseSpecials = Config.Bind("Behaviour", "UseSpecials", true, "AI uses Special moves against crowds, bosses, or blocking/attacking enemies.");
            SpecialMeterThreshold = Config.Bind("Behaviour", "SpecialMeterThreshold", 0.45f, new ConfigDescription("Minimum SP fraction (0-1) before the AI uses a Special.", new AcceptableValueRange<float>(0f, 1f)));
            RecruitBeggingEnemies = Config.Bind("Behaviour", "RecruitBeggingEnemies", true, "AI accepts mercy from begging enemies and recruits them into Slots 1 & 2 instead of finishing them off.");
            UseRecruitSupport = Config.Bind("Behaviour", "UseRecruitSupport", true, "AI calls its recruited enemy supports during fights and boss battles.");
            RevivePlayer = Config.Bind("Behaviour", "RevivePlayer", true, "AI rushes over to stomp-revive you when you are knocked down.");

            FollowMapExit = Config.Bind("Navigation", "FollowMapExit", true, "When you leave an area through a door or enter a shop, the AI runs to the same door and enters with you.");
            AvoidPitsAndWalls = Config.Bind("Navigation", "AvoidPitsAndWalls", true, "AI uses NavMesh + pit/wall/ledge probes, momentum pit jumps, and ladder climbing.");
            PreferBossFocus = Config.Bind("Bosses", "PreferBossFocus", true, "During boss fights, prioritize defeating the boss with custom boss patterns over following Player 1.");

            AllowManualShopControl = Config.Bind("Items", "AllowManualShopControl", true, "On the AI's Shop/Dojo turn, let Player 1 manually choose what to buy or press Back to finish.");
            AutoShopHealthItem = Config.Bind("Items", "AutoShopHealthItem", false, "Fallback when AllowManualShopControl is false: automatically buy 1 random affordable health item on the AI's shop turn and exit.");
            AllowManualPhoneControl = Config.Bind("Items", "AllowManualPhoneControl", true, "In the Pause Phone menu, let Player 1 switch to the AI's phone (Tab or Heavy/Y) to manually use items and equip accessories.");
            SwitchPhoneKey = Config.Bind("Items", "SwitchPhoneKey", KeyCode.Tab, "Keyboard key to switch between P1's phone and the AI's phone in the Pause menu (Heavy/Y/Triangle also switches on gamepad).");
            AutoConsumeHealthItem = Config.Bind("Items", "AutoConsumeHealthItem", true, "Automatically consume a healing food item from the AI's pocket when HP drops below CriticalHealthThreshold.");
            CriticalHealthThreshold = Config.Bind("Items", "CriticalHealthThreshold", 0.30f, new ConfigDescription("HP fraction (0.05-0.85) at or below which the AI eats a healing item.", new AcceptableValueRange<float>(0.05f, 0.85f)));

            AllowRejoinAfterDeath = Config.Bind("Respawn", "AllowRejoinAfterDeath", true, "If one player fully dies while the other is still alive, let them rejoin in the same room after RejoinDelay seconds.");
            RejoinDelay = Config.Bind("Respawn", "RejoinDelay", 10.0f, "Seconds before a fully-dead partner rejoins in the same room.");

            CompanionEnabled = EnableOnStart.Value;

            _harmony = new Harmony(PluginGuid);
            _harmony.PatchAll();

            BoltLinker.OnBoltShutdown += OnBoltShutdown;

            Log.LogInfo($"{PluginName} v{PluginVersion} loaded! Toggle: {ToggleKey.Value}, Swap: {SwapCharacterKey.Value}/Select.");
        }

        private void OnDestroy()
        {
            BoltLinker.OnBoltShutdown -= OnBoltShutdown;
            DeactivateAndRemoveAI();
            _harmony?.UnpatchSelf();
        }

        private static void OnBoltShutdown()
        {
            DeactivateAndRemoveAI();
            Swapped = false;
            _swapMarkerUntil = 0f;
            _inGameDelay = 0f;
            _brain.Reset();
            CompanionMenuControl.Reset();
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            if (_swapCooldown > 0f) _swapCooldown -= dt;
            if (_toastTimer > 0f) _toastTimer -= dt;

            CompanionMenuControl.Update(dt);
            _brain.Items.TickAutoShopFallback(dt);

            if (Input.GetKeyDown(ToggleKey.Value))
            {
                CompanionEnabled = !CompanionEnabled;
                if (!CompanionEnabled)
                {
                    Swapped = false;
                    _swapMarkerUntil = 0f;
                    DeactivateAndRemoveAI();
                    ShowToast("AI Companion: OFF");
                }
                else
                {
                    ShowToast("AI Companion: ON");
                }
            }

            // Poll swap triggers (Keyboard Tab OR raw Rewired Select/Back/View/Share/Minus button as fallback!)
            bool rawSelectNow = AllowSelectSwapOnGamepad.Value && PollRawGamepadSelect();
            bool rawSelectJustPressed = rawSelectNow && !_rawSelectHeld;
            _rawSelectHeld = rawSelectNow;

            if (CompanionActive
                && !CompanionMenuControl.IsPhoneOpen
                && !CompanionMenuControl.IsControllingAIShop
                && _swapCooldown <= 0f
                && (Input.GetKeyDown(SwapCharacterKey.Value) || rawSelectJustPressed))
            {
                _swapRequested = true;
            }

            ManageSessionLifecycle(dt);
        }

        private static bool PollRawGamepadSelect()
        {
            if (!ReInput.isReady) return false;
            var p0 = ReInput.players.GetPlayer(0);
            var joysticks = p0?.controllers?.Joysticks;
            if (joysticks == null) return false;

            for (int j = 0; j < joysticks.Count; j++)
            {
                var joy = joysticks[j];
                if (joy == null || !joy.isConnected) continue;
                var buttons = joy.Buttons;
                for (int b = 0; b < buttons.Count; b++)
                {
                    var btn = buttons[b];
                    if (btn != null && btn.value && IsSelectButtonName(btn.elementIdentifier?.name))
                        return true;
                }
            }
            return false;
        }

        private static bool IsSelectButtonName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            return name.Equals("Back", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Select", StringComparison.OrdinalIgnoreCase)
                || name.Equals("View", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Share", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Create", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Minus", StringComparison.OrdinalIgnoreCase)
                || name.Equals("-", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Left Center", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Center 1", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsGameplayActive(out SimulationIteration iter)
        {
            iter = null;
            if (!BoltNetwork.IsSinglePlayer) return false;
            if (!Singleton<ScreenManager>.HasInstance() || !Singleton<RCGInputManager>.HasInstance()) return false;

            var uiGame = Singleton<ScreenManager>.instance.Find<UI_Game>(checkSub: true);
            if (uiGame == null || !uiGame.gameObject.activeInHierarchy) return false;

            iter = BoltLinker.OpenCurrentFrame();
            if (iter == null) return false;

            iter.GetEntities(out IRestrictedList<PlayerControllerEntity> ctrls);
            if (ctrls == null || ctrls.RestrictedCount == 0) return false;

            for (int i = 0; i < ctrls.RestrictedCount; i++)
            {
                if (ctrls[i] != null && ctrls[i].IsLocalPlayer(iter) && ctrls[i].m_playerData.m_localPlayerID == 0
                    && ctrls[i].Player(iter) is PlayerEntity)
                {
                    return true;
                }
            }
            return false;
        }

        private static void ManageSessionLifecycle(float dt)
        {
            if (!IsGameplayActive(out SimulationIteration iter))
            {
                _inGameDelay = 0f;
                if (CompanionActive && !BoltNetwork.IsRunning)
                {
                    DeactivateAndRemoveAI();
                    Swapped = false;
                    _swapMarkerUntil = 0f;
                }
                return;
            }

            if (!CompanionEnabled)
            {
                if (CompanionActive) DeactivateAndRemoveAI();
                return;
            }

            _inGameDelay += dt;
            if (_inGameDelay < 0.75f) return;

            EnsureAIHandleActive();

            // Auto-failover if the character the human was controlling fully died!
            RCG2EntityUtil.FindLocalControllers(iter, HumanLocalSlot, AILocalSlot, out _, out _, out var humanP, out var aiP);
            bool humanFullyDead = humanP == null || humanP.StateMachine?.GetCurrentStateAs<PlayerEntityDead>() != null;
            if (humanFullyDead && aiP != null && RCG2EntityUtil.IsPlayerAlive(iter, aiP))
            {
                Swapped = !Swapped;
                _swapMarkerUntil = Time.unscaledTime + 2.5f;
                _brain.Reset();
                string aliveName = RCG2EntityUtil.GetCharacterDisplayName(aiP);
                ShowToast($"Switched to {aliveName}!");
                LogInfo($"[Swap] Auto-switched human control to surviving character {aliveName} (slot {HumanLocalSlot}).");
            }
        }

        private static void EnsureAIHandleActive()
        {
            if (!Singleton<RCGInputManager>.HasInstance()) return;
            var im = Singleton<RCGInputManager>.instance;

            if (_aiHandle != null && _aiHandle.Active) return;

            var existing = im.GetHandle(1);
            if (existing != null && existing != _aiHandle && existing.Active)
                return;

            int limit = Traverse.Create(im).Field("ControllerLimit").GetValue<int>();
            if (limit < 2) return;

            if (_aiHandle == null)
            {
                Rewired.Player rwPlayer = ReInput.isReady
                    ? (ReInput.players.GetPlayer(1) ?? ReInput.players.GetPlayer(0))
                    : null;
                if (rwPlayer == null) return;

                if (existing != null && !existing.Active)
                {
                    im.RemoveExternalHandle(existing);
                }

                _aiHandle = new AIInputHandle(1, rwPlayer);
                im.AddExternalHandle(_aiHandle);
            }

            if (!_aiHandle.Active)
            {
                im.Activate(_aiHandle);
                LogInfo("AI Companion handle activated on local slot 1.");
            }
        }

        private static void DeactivateAndRemoveAI()
        {
            if (_aiHandle == null) return;
            try
            {
                if (Singleton<RCGInputManager>.HasInstance())
                {
                    var im = Singleton<RCGInputManager>.instance;
                    if (_aiHandle.Active) im.Deactivate(_aiHandle);
                    im.RemoveExternalHandle(_aiHandle);
                }
            }
            catch (Exception ex)
            {
                LogWarn($"Error removing AI handle: {ex.Message}");
            }
            finally
            {
                _aiHandle = null;
            }
        }

        private static void PerformCharacterSwap(SimulationIteration iter)
        {
            RCG2EntityUtil.FindLocalControllers(iter, HumanLocalSlot, AILocalSlot, out _, out _, out var curHuman, out var curAI);
            if (curAI == null || !RCG2EntityUtil.IsPlayerAlive(iter, curAI) || curAI.IsInDoor)
            {
                _swapCooldown = 0.25f;
                return;
            }
            if (curHuman != null && curHuman.IsInDoor)
            {
                _swapCooldown = 0.25f;
                return;
            }

            Swapped = !Swapped;
            _swapCooldown = 0.35f;
            // Show the bobbing "▼ YOU ▼" marker for 2.5 seconds and then fade/hide it (exact RCG1 behavior!)
            _swapMarkerUntil = Time.unscaledTime + 2.5f;
            _brain.Reset();

            string youName = RCG2EntityUtil.GetCharacterDisplayName(curAI);
            string aiName = curHuman != null ? RCG2EntityUtil.GetCharacterDisplayName(curHuman) : "AI";
            ShowToast($"You: {youName}  |  AI: {aiName}");
            LogInfo($"[Swap] Human now controls {youName} (slot {HumanLocalSlot}); AI controls {aiName} (slot {AILocalSlot}).");
        }

        public static void ShowToast(string msg, float duration = 2.6f)
        {
            if (!ShowStatusToasts.Value) return;
            _toastText = msg;
            _toastTimer = duration;
        }

        // ===================== BOLTLINKER INPUT INTERCEPT & ROUTING =====================

        [HarmonyPatch(typeof(BoltLinker), "HandleInput")]
        private static class Patch_BoltLinker_HandleInput
        {
            private static void Prefix(BoltLinker __instance, int thisFrame)
            {
                if (__instance.InputFrame >= thisFrame) return;
                if (!CompanionEnabled || !CompanionActive) return;
                if (!BoltNetwork.IsSinglePlayer) return;

                SimulationIteration iter = BoltLinker.OpenCurrentFrame();
                if (iter == null) return;

                InputMasks humanMask = BoltLinker.GetControllerInput(0);

                bool uiGameFocused = Singleton<ScreenManager>.HasInstance()
                    && Singleton<ScreenManager>.instance.GetScreenForInput(0) is UI_Game;

                bool selectPressedInMask = AllowSelectSwapOnGamepad.Value
                    && uiGameFocused
                    && !CompanionMenuControl.IsPhoneOpen
                    && !CompanionMenuControl.IsControllingAIShop
                    && humanMask.DidPress(PlayerInput.Select);

                // Always suppress Select map shortcut during gameplay when Select is mapped to character swap!
                if (AllowSelectSwapOnGamepad.Value && uiGameFocused && (selectPressedInMask || _rawSelectHeld || _swapRequested))
                {
                    int selectBit = 1 << (int)PlayerInput.Select;
                    humanMask.PressMask &= ~selectBit;
                    humanMask.HoldMask &= ~selectBit;
                }

                if (uiGameFocused && !RCG2EntityUtil.IsCutsceneOrOverlayBlocking(iter)
                    && (selectPressedInMask || _swapRequested) && _swapCooldown <= 0f)
                {
                    _swapRequested = false;
                    PerformCharacterSwap(iter);
                }
                else
                {
                    _swapRequested = false;
                }

                RCG2EntityUtil.FindLocalControllers(
                    iter,
                    HumanLocalSlot,
                    AILocalSlot,
                    out var humanCtrl,
                    out var aiCtrl,
                    out var humanPlayer,
                    out var aiPlayer);

                float simDt = RCGRollback.System != null && RCGRollback.System.FPS > 0
                    ? 1f / RCGRollback.System.FPS
                    : (1f / 60f);

                InputMasks aiMask = default;
                if (aiCtrl != null && (uiGameFocused || aiCtrl.Player(iter) is LobbyEntity))
                {
                    aiMask = _brain.Tick(iter, aiCtrl, humanCtrl, aiPlayer, humanPlayer, simDt);
                }

                BoltLinker.SetControllerInput(HumanLocalSlot, humanMask);
                BoltLinker.SetControllerInput(AILocalSlot, aiMask);
            }
        }

        // ===================== DETERMINISTIC SIMULATION-SIDE SAFETY HELPERS =====================
        // Runs INSIDE SimulationIteration during PlayerControllerEntity.EvaluateInput so state
        // changes (door entry fallback, unstuck warp, same-room death rejoin) are 100% rollback-safe!

        [HarmonyPatch(typeof(PlayerControllerEntity), nameof(PlayerControllerEntity.EvaluateInput))]
        private static class Patch_PlayerControllerEntity_EvaluateInput
        {
            private static void Postfix(PlayerControllerEntity __instance, SimulationIteration iteration, bool canRunRecruitInputs)
            {
                if (!canRunRecruitInputs || iteration == null || !BoltNetwork.IsSinglePlayer) return;
                if (!CompanionEnabled || !CompanionActive) return;
                if (!__instance.IsLocalPlayer(iteration)) return;

                float dt = RCGRollback.System != null && RCGRollback.System.FPS > 0 ? 1f / RCGRollback.System.FPS : (1f / 60f);
                if (__instance.m_playerData.m_localPlayerID == AILocalSlot && _simTeleportCooldown > 0f)
                    _simTeleportCooldown -= dt;

                if (RCG2EntityUtil.IsCutsceneOrOverlayBlocking(iteration)) return;

                RCG2EntityUtil.FindLocalControllers(
                    iteration,
                    HumanLocalSlot,
                    AILocalSlot,
                    out _,
                    out _,
                    out var humanPlayer,
                    out var aiPlayer);

                // 1. Same-room death rejoin (AllowRejoinAfterDeath, ported from RCG1!)
                if (AllowRejoinAfterDeath.Value && __instance.Player(iteration) is PlayerEntity maybeDead)
                {
                    var deadState = maybeDead.StateMachine?.GetCurrentStateAs<PlayerEntityDead>();
                    PlayerEntity otherAlive = (__instance.m_playerData.m_localPlayerID == AILocalSlot) ? humanPlayer : aiPlayer;

                    if (deadState != null && deadState.TimeInState >= RejoinDelay.Value
                        && otherAlive != null && RCG2EntityUtil.IsPlayerAlive(iteration, otherAlive)
                        && !otherAlive.IsInDoor && otherAlive.IsGrounded)
                    {
                        Vector3 spawnPos = otherAlive.m_baseData.LastSafePosition != Vector3.zero
                            ? otherAlive.m_baseData.LastSafePosition
                            : otherAlive.Position;
                        maybeDead.Position = spawnPos;
                        maybeDead.Velocity = Vector3.zero;
                        maybeDead.StateMachine.ChangeState(new PlayerEntityResurrect(maybeDead), 10099);
                        string rejoinedName = RCG2EntityUtil.GetCharacterDisplayName(maybeDead);
                        ShowToast($"{rejoinedName} rejoined!");
                        return;
                    }
                }

                // Below checks apply once per tick on the AI's controller
                if (__instance.m_playerData.m_localPlayerID != AILocalSlot) return;
                if (aiPlayer == null || humanPlayer == null) return;
                if (!RCG2EntityUtil.IsPlayerAlive(iteration, aiPlayer)) return;

                // 2. Guaranteed Door / Area Exit Entry Fallback (mirrors RCG1 CompanionBrain line 539!):
                //    If Player 1 has ALREADY entered a team door (DoorEntity / ShopDoorEntity) and either:
                //    (a) the AI has been standing at the doorway holding interact for >= 0.95s, OR
                //    (b) DoorCountdown ticked below 6.8s while the AI was blocked across an obstacle,
                //    enter the door cleanly so Player 1 never has to wait out a 10-second timer!
                if (FollowMapExit.Value && !aiPlayer.IsInDoor)
                {
                    var humanEnterDoor = humanPlayer.StateMachine?.GetCurrentStateAs<PlayerEntityEnterDoor>();
                    var door = humanEnterDoor?.Door(iteration);
                    if (door != null && !door.Locked && (door is DoorEntity || door is ShopDoorEntity))
                    {
                        var sse = ServerStateEntity.Singleton(iteration);
                        float countdown = sse != null ? sse.m_serverData.DoorCountdown : -1f;
                        bool heldLongEnoughAtDoor = _brain.ActiveExitDoorNetId == door.NetID && _brain.ActiveExitDoorHoldTime >= 0.95f;
                        bool stuckDuringCountdown = countdown >= 0f && countdown <= 6.8f;

                        if (heldLongEnoughAtDoor || stuckDuringCountdown)
                        {
                            aiPlayer.Position = humanPlayer.Position;
                            aiPlayer.Velocity = Vector3.zero;
                            door.OnDoorInteract(iteration, aiPlayer);
                            return;
                        }
                    }
                }

                // 3. Teleport / Safe-Warp Fallback when hopelessly separated or behind an uncrossable gap!
                if (!RCG2EntityUtil.IsPlayerAlive(iteration, humanPlayer) || humanPlayer.IsInDoor || !humanPlayer.IsGrounded)
                    return;

                // Don't warp during active boss arenas unless genuinely out-of-bounds below floor
                if (!string.IsNullOrEmpty(_brain.ActiveBoss) && aiPlayer.Position.y >= humanPlayer.Position.y - 6f)
                    return;

                float dist = Vector3.Distance(aiPlayer.Position, humanPlayer.Position);
                bool needWarp = dist > TeleportDistance.Value
                    || (aiPlayer.Position.y < humanPlayer.Position.y - 6.0f && !_brain.Nav.IsUsingLadder)
                    || (_brain.Nav.NeedsPitWarpFallback && dist > 3.2f)
                    || (_brain.Nav.NeedsStuckWarpFallback && dist > 3.5f);

                if (needWarp && _simTeleportCooldown <= 0f)
                {
                    _simTeleportCooldown = 3.0f;
                    Vector3 safeDest = humanPlayer.m_baseData.LastSafePosition != Vector3.zero
                        ? humanPlayer.m_baseData.LastSafePosition
                        : humanPlayer.Position;
                    aiPlayer.Position = safeDest;
                    aiPlayer.Velocity = Vector3.zero;
                    _brain.Nav.Reset();
                    _brain.Nav.ClearWarpCounters();
                    LogInfo("[AI] Warped back to Player 1's safe ground position.");
                }
            }
        }

        // ===================== 2.5D '▼ YOU ▼' SWAP MARKER & HUD OVERLAYS =====================

        private void OnGUI()
        {
            if (!CompanionEnabled) return;
            EnsureStyles();

            // 1. Shop / Pause Phone overlays (only while Shop or Phone is open)
            if (!string.IsNullOrEmpty(CompanionMenuControl.ActiveShopHint))
            {
                DrawBottomBanner(CompanionMenuControl.ActiveShopHint, yOffset: 16f, isAI: true);
            }
            else if (CompanionMenuControl.IsPhoneOpen && !string.IsNullOrEmpty(CompanionMenuControl.ActivePhoneHint))
            {
                if (!string.IsNullOrEmpty(CompanionMenuControl.ActivePhoneBadge))
                    DrawTopPhoneBadge(CompanionMenuControl.ActivePhoneBadge, CompanionMenuControl.IsViewingAIPhone);
                DrawBottomBanner(CompanionMenuControl.ActivePhoneHint, yOffset: 16f, isAI: CompanionMenuControl.IsViewingAIPhone);
            }

            // 2. Gameplay-only HUD: Swap Head Marker ("▼ YOU ▼") & Toasts
            if (CompanionActive && !CompanionMenuControl.IsPhoneOpen && !CompanionMenuControl.IsControllingAIShop)
            {
                DrawSwapYouHeadMarker();
            }

            if (ShowStatusToasts.Value && _toastTimer > 0f && !string.IsNullOrEmpty(_toastText))
            {
                Rect tr = new Rect(0f, 20f, Screen.width, 38f);
                GUI.Label(new Rect(tr.x + 2f, tr.y + 2f, tr.width, tr.height), _toastText, _toastShadowStyle);
                GUI.Label(tr, _toastText, _toastStyle);
            }

            if (DebugOverlay.Value && CompanionActive)
            {
                DrawDebugOverlay();
            }
        }

        private static void DrawSwapYouHeadMarker()
        {
            // FIXED: Matches RCG1! Only shows for 2.5s when swapping characters (unless user explicitly opts into AlwaysShowYouMarker)!
            bool shouldShow = AlwaysShowYouMarker.Value || (ShowYouMarkerOnSwap.Value && Time.unscaledTime <= _swapMarkerUntil);
            if (!shouldShow) return;

            if (!IsGameplayActive(out SimulationIteration iter)) return;
            if (RCG2EntityUtil.IsCutsceneOrOverlayBlocking(iter)) return;
            if (!Singleton<ScreenManager>.HasInstance() || !(Singleton<ScreenManager>.instance.GetScreenForInput(0) is UI_Game))
                return;

            Camera cam = RCG2EntityUtil.GetGameplayCamera();
            if (cam == null) return;

            RCG2EntityUtil.FindLocalControllers(iter, HumanLocalSlot, AILocalSlot, out _, out _, out var humanPlayer, out _);
            if (humanPlayer == null || !RCG2EntityUtil.IsPlayerAlive(iter, humanPlayer) || humanPlayer.IsInDoor) return;

            float renderH = humanPlayer.m_baseData?.CharacterDescription != null
                ? humanPlayer.m_baseData.CharacterDescription.RenderBounds2DSize.y
                : 1.85f;
            Vector2 projected2D = Global.ProjectPos(humanPlayer.Position) + Vector2.up * (renderH + 0.28f);
            Vector3 vp = cam.WorldToViewportPoint(new Vector3(projected2D.x, projected2D.y, 0f));
            if (vp.z <= 0f || vp.x < 0.01f || vp.x > 0.99f || vp.y < 0.01f || vp.y > 0.99f) return;

            float bob = Mathf.Sin(Time.unscaledTime * 8f) * 3.5f;
            float sx = vp.x * Screen.width;
            float sy = (1f - vp.y) * Screen.height + bob;
            const string label = "▼ YOU ▼";
            Rect r = new Rect(sx - 70f, sy - 26f, 140f, 26f);

            GUI.Label(new Rect(r.x + 1.5f, r.y + 1.5f, r.width, r.height), label, _markerShadowStyle);
            GUI.Label(r, label, _markerStyle);
        }

        private static void DrawTopPhoneBadge(string label, bool isAI)
        {
            float w = Mathf.Max(260f, label.Length * 10.5f + 28f);
            const float h = 30f;
            Rect rect = new Rect((Screen.width - w) * 0.5f, 14f, w, h);
            Color prev = GUI.color;
            GUI.color = isAI ? new Color(0.75f, 0.18f, 0.55f, 0.92f) : new Color(0.08f, 0.10f, 0.16f, 0.88f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = prev;
            GUI.Label(rect, label, _badgeStyle);
        }

        private static void DrawBottomBanner(string text, float yOffset, bool isAI)
        {
            GUIContent content = new GUIContent(text);
            Vector2 sz = _bannerStyle.CalcSize(content);
            float w = Mathf.Min(Screen.width - 40f, Mathf.Max(500f, sz.x + 36f));
            float h = Mathf.Max(34f, sz.y + 12f);
            Rect rect = new Rect((Screen.width - w) * 0.5f, Screen.height - h - yOffset, w, h);

            Color prev = GUI.color;
            GUI.color = new Color(0.06f, 0.05f, 0.10f, 0.88f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = prev;

            _bannerStyle.normal.textColor = Color.black;
            GUI.Label(new Rect(rect.x + 1.5f, rect.y + 1.5f, rect.width, rect.height), content, _bannerStyle);
            _bannerStyle.normal.textColor = isAI ? new Color(1f, 0.65f, 0.90f) : new Color(0.85f, 0.95f, 1f);
            GUI.Label(rect, content, _bannerStyle);
        }

        private static void DrawDebugOverlay()
        {
            string info = $"RCG2Companion v{PluginVersion} | State: {_brain.CurrentState} | Nav: {_brain.Nav.Status} | Swap: {Swapped}";
            if (!string.IsNullOrEmpty(_brain.ActiveBoss))
                info += $"\nBoss: {_brain.ActiveBoss} | Action: {_brain.Bosses.CurrentAction}";
            if (!string.IsNullOrEmpty(_brain.Items.LastAction))
                info += $"\nItems: {_brain.Items.LastAction}";

            Rect rect = new Rect(14f, 14f, 560f, 66f);
            Color prev = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.68f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = prev;
            GUI.Label(new Rect(rect.x + 8f, rect.y + 6f, rect.width - 16f, rect.height - 12f), info, _debugStyle);
        }

        private static void EnsureStyles()
        {
            if (_markerStyle != null) return;

            _markerStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 18,
                fontStyle = FontStyle.Bold
            };
            _markerStyle.normal.textColor = new Color(0.45f, 1f, 0.65f, 1f);

            _markerShadowStyle = new GUIStyle(_markerStyle);
            _markerShadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.95f);

            _toastStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 21,
                fontStyle = FontStyle.Bold
            };
            _toastStyle.normal.textColor = new Color(1f, 0.55f, 0.85f, 1f);

            _toastShadowStyle = new GUIStyle(_toastStyle);
            _toastShadowStyle.normal.textColor = Color.black;

            _bannerStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 17,
                fontStyle = FontStyle.Bold,
                wordWrap = false
            };

            _badgeStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 16,
                fontStyle = FontStyle.Bold
            };
            _badgeStyle.normal.textColor = Color.white;

            _debugStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.UpperLeft,
                fontSize = 13
            };
            _debugStyle.normal.textColor = new Color(0.75f, 1f, 0.78f, 1f);
        }
    }
}
