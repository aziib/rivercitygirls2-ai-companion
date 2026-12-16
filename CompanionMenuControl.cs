using System.Collections;
using HarmonyLib;
using RCG.ResourceMaps;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.UI;
using RCG.UI.Screens;
using RCG.UI.Screens.Widgets;
using Tools.BinaryRollback;
using UnityEngine;

namespace RCG2Companion
{
    /// <summary>
    /// Full RCG1-parity manual menu control for RCG2:
    /// 1. Shop & Dojo turns (UI_Shop): Player 1 controls the AI's shop turn natively (browse, buy, eat, pocket,
    ///    stash, or press Back/Cancel when done).
    /// 2. Pause / Cellphone menu (UI_CellPhone): Player 1 switches live between P1 and P2 inside the phone
    ///    using [Tab], [Heavy / Y / Triangle], [Select], or [LT/RT] — with both a top active-phone badge
    ///    ("▼ CONTROLLING KYOKO (AI) ▼") and a bottom hint banner — to manually use AI pocket items,
    ///    equip/unequip accessories, view moves, and cleanly Save & Quit from either tab!
    /// 3. Hideout menus (Character Swap, Recruits, Storage) and Game Over screen: Player 1's physical
    ///    controller operates them seamlessly even when characters are swapped!
    /// </summary>
    public static class CompanionMenuControl
    {
        public static bool IsControllingAIShop { get; private set; }
        public static string ActiveShopHint { get; private set; } = "";

        public static bool IsPhoneOpen { get; private set; }
        public static bool IsViewingAIPhone { get; private set; }
        public static string ActivePhoneBadge { get; private set; } = "";
        public static string ActivePhoneHint { get; private set; } = "";

        private static UI_CellPhone _activePhone;
        private static int _viewedPhoneLocalSlot;
        private static float _switchCooldown;

        public static void Update(float dt)
        {
            if (_switchCooldown > 0f) _switchCooldown -= dt;

            if (_activePhone == null || !_activePhone.gameObject.activeInHierarchy)
            {
                _activePhone = null;
                IsPhoneOpen = false;
                IsViewingAIPhone = false;
                ActivePhoneBadge = "";
                ActivePhoneHint = "";
            }
            else if (RCG2CompanionPlugin.AllowManualPhoneControl.Value
                     && RCG2CompanionPlugin.CompanionActive
                     && _switchCooldown <= 0f
                     && Input.GetKeyDown(RCG2CompanionPlugin.SwitchPhoneKey.Value))
            {
                TrySwitchPhoneCharacter(_activePhone);
            }

            if (IsControllingAIShop)
            {
                var shop = Singleton<ScreenManager>.HasInstance()
                    ? Singleton<ScreenManager>.instance.Find<UI_Shop>(checkSub: true)
                    : null;
                if (shop == null || !shop.gameObject.activeInHierarchy)
                {
                    IsControllingAIShop = false;
                    ActiveShopHint = "";
                }
            }
        }

        public static void Reset()
        {
            IsControllingAIShop = false;
            ActiveShopHint = "";
            IsPhoneOpen = false;
            IsViewingAIPhone = false;
            ActivePhoneBadge = "";
            ActivePhoneHint = "";
            _activePhone = null;
        }

        public static bool TrySwitchPhoneCharacter(UI_CellPhone phone)
        {
            if (phone == null || !RCG2CompanionPlugin.AllowManualPhoneControl.Value) return false;
            if (!BoltNetwork.IsSinglePlayer) return false;

            // Don't switch while full-screen Map or ControlMapper sub-menu is open on top of phone
            if (Singleton<ScreenManager>.HasInstance())
            {
                if (Singleton<ScreenManager>.instance.Find<UI_Navigation>(checkSub: true) != null) return false;
                if (Singleton<ScreenManager>.instance.Find<UI_ControlMapper>(checkSub: true) != null) return false;
            }

            var t = Traverse.Create(phone);
            if (t.Field("m_disableInput").GetValue<bool>()) return false;

            // Don't switch mid-confirmation popup on Inventory or Accessories
            var curScreen = t.Field("m_currentScreen").GetValue<UI_CellPhone_SubScreen>();
            if (curScreen is UI_CellPhone_Inventory inv && inv.IsShowingConfirmationBox())
                return false;
            if (curScreen is UI_CellPhone_Accessories acc)
            {
                var ta = Traverse.Create(acc);
                var eq = ta.Field("m_equipConfirmation").GetValue<GameObject>();
                var uneq = ta.Field("m_unequipConfirmation").GetValue<GameObject>();
                if ((eq != null && eq.activeInHierarchy) || (uneq != null && uneq.activeInHierarchy))
                    return false;
            }

            SimulationIteration iter = BoltLinker.OpenCurrentFrame();
            if (iter == null) return false;

            int otherSlot = _viewedPhoneLocalSlot == 0 ? 1 : 0;
            iter.GetEntities(out IRestrictedList<PlayerControllerEntity> ctrls);
            if (ctrls == null) return false;

            PlayerControllerEntity targetCtrl = null;
            PlayerEntity targetPlayer = null;
            for (int i = 0; i < ctrls.RestrictedCount; i++)
            {
                var c = ctrls[i];
                if (c != null && c.IsLocalPlayer(iter) && c.m_playerData.m_localPlayerID == otherSlot)
                {
                    if (c.Player(iter) is PlayerEntity pe)
                    {
                        targetCtrl = c;
                        targetPlayer = pe;
                        break;
                    }
                }
            }

            if (targetCtrl == null || targetPlayer == null) return false;

            // Keep m_contollerNetId untouched so UI_CellPhone.OnRenderIteration's MenuType check
            // and SendClosePhoneEvent() always match the controller that actually opened the phone!
            t.Field("m_playerNetId").SetValue(targetPlayer.NetID);
            t.Property("PlayerControllerNetID").SetValue(targetCtrl.NetID);
            t.Property("PlayerControllerLocalID").SetValue(targetCtrl.LocalID);
            t.Property("PlayerClassName").SetValue(targetPlayer.PlayerCharacter);

            // Keep playerInputMask == 1 so P0's controller operates phone AND Save & Quit exits cleanly!
            phone.playerInputMask = 1;

            phone.SetPhoneFrameForCharacter();
            phone.UpdatePhoneUserName();
            UpdatePhoneMetersForPlayer(phone, iter, targetPlayer);

            if (curScreen is UI_CellPhone_Inventory || curScreen is UI_CellPhone_Accessories || curScreen is UI_CellPhone_MovesList)
            {
                curScreen.Close();
                curScreen.Open();
            }

            phone.PlaySFX("Phone_Access");

            _viewedPhoneLocalSlot = otherSlot;
            _switchCooldown = 0.20f;
            UpdatePhoneHints(iter, targetPlayer, otherSlot);
            return true;
        }

        private static void UpdatePhoneMetersForPlayer(UI_CellPhone phone, SimulationIteration iter, PlayerEntity pe)
        {
            if (phone == null || iter == null || pe == null) return;
            var t = Traverse.Create(phone);
            var stam = t.Field("m_staminaMeter").GetValue<UI_Meter>();
            var spec = t.Field("m_specialMeter").GetValue<UI_Meter>();
            if (stam != null) stam.SetValue(pe.StaminaPercent(iter));
            if (spec != null) spec.SetValue(pe.SpecialPercent(iter));
            t.Method("UpdateExperienceAndLevel", pe).GetValue();
        }

        private static void UpdatePhoneHints(SimulationIteration iter, PlayerEntity viewed, int slot)
        {
            IsViewingAIPhone = slot == RCG2CompanionPlugin.AILocalSlot;
            string charName = RCG2EntityUtil.GetCharacterDisplayName(viewed);
            string role = IsViewingAIPhone ? "AI" : "YOU";
            string keyLabel = RCG2CompanionPlugin.SwitchPhoneKey.Value.ToString();

            ActivePhoneBadge = $"▼ CONTROLLING {charName} ({role}) ▼";
            ActivePhoneHint = $"Controlling {charName}'s Phone ({role})  •  Use items / Equip gear   |   Press [{keyLabel}] or [Heavy / Y] to switch character";
        }

        // ===================== HARMONY PATCHES =====================

        [HarmonyPatch(typeof(UI_Shop), nameof(UI_Shop.ActivateNextPlayer))]
        private static class Patch_UI_Shop_ActivateNextPlayer
        {
            private static void Postfix(UI_Shop __instance)
            {
                if (!BoltNetwork.IsSinglePlayer)
                {
                    IsControllingAIShop = false;
                    ActiveShopHint = "";
                    return;
                }

                var t = Traverse.Create(__instance);
                int cur = t.Field("CurrentPlayer").GetValue<int>();
                var queue = t.Field("PlayerQueueCached").GetValue<IList>();
                if (queue == null || cur < 0 || cur >= queue.Count)
                {
                    IsControllingAIShop = false;
                    ActiveShopHint = "";
                    return;
                }

                var entry = Traverse.Create(queue[cur]);
                bool isLocal = entry.Field("m_localPlayer").GetValue<bool>();
                if (!isLocal)
                {
                    IsControllingAIShop = false;
                    ActiveShopHint = "";
                    return;
                }

                int localPlayerId = entry.Field("LocalPlayerID").GetValue<int>();
                bool isAI = localPlayerId == RCG2CompanionPlugin.AILocalSlot;

                // If human is swapped onto P2, ALWAYS let physical controller 0 control P2's own shop turn!
                // If it's the AI's shop turn, let physical controller 0 control it when AllowManualShopControl is true.
                if (!isAI || RCG2CompanionPlugin.AllowManualShopControl.Value)
                {
                    __instance.playerInputMask |= 1;
                }

                IsControllingAIShop = isAI && RCG2CompanionPlugin.AllowManualShopControl.Value;
                if (IsControllingAIShop)
                {
                    var charDesc = entry.Field("m_characterDescription").GetValue<CharacterDescription>();
                    int money = entry.Field("m_money").GetValue<int>();
                    string charName = charDesc != null
                        ? charDesc.name.Replace("Description", "").ToUpperInvariant()
                        : "AI PARTNER";
                    ActiveShopHint = $"Shopping for {charName} (AI — ${money})   —   Choose items to buy, or press Back to finish";
                }
                else
                {
                    ActiveShopHint = "";
                }
            }
        }

        [HarmonyPatch(typeof(UI_Shop), nameof(UI_Shop.OnClose))]
        private static class Patch_UI_Shop_OnClose
        {
            private static void Postfix()
            {
                IsControllingAIShop = false;
                ActiveShopHint = "";
            }
        }

        [HarmonyPatch(typeof(UI_CellPhone), nameof(UI_CellPhone.OnOpen))]
        private static class Patch_UI_CellPhone_OnOpen
        {
            private static void Postfix(UI_CellPhone __instance)
            {
                if (!BoltNetwork.IsSinglePlayer) return;

                // Always allow P0 physical controller to operate the phone AND ensure Save & Quit exits cleanly!
                __instance.playerInputMask = 1;

                _activePhone = __instance;
                IsPhoneOpen = true;
                _viewedPhoneLocalSlot = __instance.PlayerControllerLocalID;

                SimulationIteration iter = BoltLinker.OpenCurrentFrame();
                if (iter != null)
                {
                    __instance.GetPlayerEntity(iter, out var pe, out _, out _);
                    if (pe != null && RCG2CompanionPlugin.CompanionActive && RCG2CompanionPlugin.AllowManualPhoneControl.Value)
                    {
                        UpdatePhoneHints(iter, pe, _viewedPhoneLocalSlot);
                    }
                    else
                    {
                        ActivePhoneBadge = "";
                        ActivePhoneHint = "";
                        IsViewingAIPhone = false;
                    }
                }
            }
        }

        [HarmonyPatch(typeof(UI_CellPhone), "OnRenderIteration")]
        private static class Patch_UI_CellPhone_OnRenderIteration
        {
            private static void Postfix(UI_CellPhone __instance, SimulationIteration iteration)
            {
                if (!BoltNetwork.IsSinglePlayer || iteration == null) return;
                if (!IsPhoneOpen || __instance != _activePhone) return;

                var t = Traverse.Create(__instance);
                uint viewedPlayerId = t.Field("m_playerNetId").GetValue<uint>();
                var viewedPlayer = iteration.GetEntity<PlayerEntity>(viewedPlayerId);
                if (viewedPlayer != null)
                {
                    UpdatePhoneMetersForPlayer(__instance, iteration, viewedPlayer);
                }
            }
        }

        [HarmonyPatch(typeof(UI_CellPhone), nameof(UI_CellPhone.ButtonInput))]
        private static class Patch_UI_CellPhone_ButtonInput
        {
            private static bool Prefix(UI_CellPhone __instance, int playerID, PlayerInput input)
            {
                if (!BoltNetwork.IsSinglePlayer || !RCG2CompanionPlugin.CompanionActive) return true;
                if (!RCG2CompanionPlugin.AllowManualPhoneControl.Value) return true;
                if (_switchCooldown > 0f) return true;

                // Match RCG1: Heavy Attack (PlayerInput.Y / Triangle) + Select + LT/RT switch between P1 & AI phone!
                bool isSwitchButton = input == PlayerInput.Y
                    || input == PlayerInput.Select
                    || input == PlayerInput.LBumper2
                    || input == PlayerInput.RBumper2;

                if (isSwitchButton && TrySwitchPhoneCharacter(__instance))
                {
                    return false;
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(UI_CellPhone), nameof(UI_CellPhone.OnClose))]
        private static class Patch_UI_CellPhone_OnClose
        {
            private static void Postfix()
            {
                _activePhone = null;
                IsPhoneOpen = false;
                IsViewingAIPhone = false;
                ActivePhoneBadge = "";
                ActivePhoneHint = "";
            }
        }

        [HarmonyPatch(typeof(UI_HideoutScreen), nameof(UI_HideoutScreen.OnOpen))]
        private static class Patch_UI_HideoutScreen_OnOpen
        {
            private static void Postfix(UI_HideoutScreen __instance)
            {
                if (BoltNetwork.IsSinglePlayer)
                {
                    __instance.playerInputMask |= 1;
                }
            }
        }

        [HarmonyPatch(typeof(UI_Game_GameOver), nameof(UI_Game_GameOver.OnOpen))]
        private static class Patch_UI_Game_GameOver_OnOpen
        {
            private static void Postfix(UI_Game_GameOver __instance)
            {
                if (BoltNetwork.IsSinglePlayer)
                {
                    // Guarantee Player 1's controller can always select Continue / Hideout / Exit!
                    __instance.playerInputMask |= 1;
                }
            }
        }
    }
}
