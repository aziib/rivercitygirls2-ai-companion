using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using RCG.Buffs.Actions;
using RCG.ResourceMaps;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.Rollback.Events;
using RCG.UI;
using RCG.UI.Screens;
using Tools.BinaryRollback;
using UnityEngine;

namespace RCG2Companion
{
    /// <summary>
    /// AI Companion item economy & survival (full parity with RCG1 CompanionItems):
    /// 1. Critical-HP auto-heal: consumes a healing food item from the AI's SaveSlot inventory
    ///    when HP falls below CriticalHealthThreshold (dispatching UseItem + SetCharacterInventory -1)
    ///    and shows a toast notification.
    /// 2. Optional Auto-Shop fallback (when AllowManualShopControl == false and AutoShopHealthItem == true):
    ///    on the AI's shop turn, automatically buys 1 random affordable health item (into pocket if space
    ///    available, or eats on the spot if hurt and pocket is full), then finishes shopping cleanly.
    /// </summary>
    public class CompanionItems
    {
        private enum AutoShopStep { Idle, WaitReady, WaitLeave, Done }

        private float _healCooldown;
        private readonly List<InventoryData> _expandedScratch = new List<InventoryData>(16);
        private static readonly System.Random Rng = new System.Random();

        private AutoShopStep _shopStep = AutoShopStep.Idle;
        private float _shopTimer;

        public string LastAction { get; private set; } = "";

        public void Reset()
        {
            _healCooldown = 0f;
            _shopStep = AutoShopStep.Idle;
            _shopTimer = 0f;
            LastAction = "";
        }

        public bool TryAutoHeal(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity aiPlayer,
            float dt,
            float thresholdOverride = -1f)
        {
            if (_healCooldown > 0f) _healCooldown -= dt;

            if (!RCG2CompanionPlugin.AutoConsumeHealthItem.Value) return false;
            if (_healCooldown > 0f) return false;
            if (iter == null || aiCtrl == null || aiPlayer == null) return false;
            if (!RCG2EntityUtil.IsPlayerAlive(iter, aiPlayer)) return false;
            if (aiPlayer.IsInDoor || aiCtrl.QuickItemDisabled) return false;

            float threshold = thresholdOverride > 0f
                ? thresholdOverride
                : Mathf.Clamp(RCG2CompanionPlugin.CriticalHealthThreshold.Value, 0.05f, 0.85f);

            float maxHp = aiPlayer.MaxStamina(iter);
            float curHp = aiPlayer.GetStamina(iter);
            if (maxHp <= 0f) return false;

            float pct = curHp / maxHp;
            if (pct > threshold) return false;

            var saveSlot = aiCtrl.SaveSlot(iter);
            var charDesc = aiPlayer.m_baseData?.CharacterDescription;
            if (saveSlot == null || charDesc == null) return false;

            var charData = saveSlot.GetCharacterData(charDesc.NameHash, create: false);
            if (charData == null || charData.m_inventory == null) return false;

            var db = ItemData_Database.Instance;
            if (db == null) return false;

            _expandedScratch.Clear();
            charData.m_inventory.ExpandInto(_expandedScratch, db);
            if (_expandedScratch.Count == 0) return false;

            float missingHp = Mathf.Max(1f, maxHp - curHp);
            ConsumableData bestItem = null;
            float bestScore = float.MinValue;

            for (int i = 0; i < _expandedScratch.Count; i++)
            {
                if (!(_expandedScratch[i] is ConsumableData cons)) continue;
                float healAmt = EstimateHealAmount(cons, maxHp);
                if (healAmt <= 0.5f) continue;

                float reliability = cons.m_SuccessRate / 100f;
                if (reliability <= 0.1f) continue;

                float effectiveHeal = healAmt * reliability;
                float score = pct < 0.18f
                    ? effectiveHeal
                    : (Mathf.Min(effectiveHeal, missingHp) - Mathf.Max(0f, effectiveHeal - missingHp) * 0.25f);

                if (cons.m_permanentStats != null && cons.m_permanentStats.Count > 0
                    && charData.m_firstItemUse != null && !charData.m_firstItemUse.Contains(cons.NameHash))
                {
                    score += 8f;
                }

                if (score > bestScore)
                {
                    bestScore = score;
                    bestItem = cons;
                }
            }

            if (bestItem == null) return false;

            BoltLinker.AddEvent(new UseItem
            {
                PlayerID = aiPlayer.NetID,
                ItemHash = bestItem.NameHash
            });
            BoltLinker.AddEvent(new SetCharacterInventory
            {
                ConnectionID = BoltLinker.MyConnectionID,
                CharacterHash = charDesc.NameHash,
                ItemHash = bestItem.NameHash,
                amountToAdd = -1
            });

            _healCooldown = 2.8f;
            string charName = RCG2EntityUtil.GetCharacterDisplayName(aiPlayer);
            LastAction = $"{charName} ate {bestItem.name} ({Mathf.RoundToInt(pct * 100f)}% HP)";
            RCG2CompanionPlugin.LogInfo("[AI Heal] " + LastAction);
            RCG2CompanionPlugin.ShowToast($"{charName} ate {bestItem.name}!");
            return true;
        }

        public void TickAutoShopFallback(float unscaledDt)
        {
            if (!RCG2CompanionPlugin.CompanionActive
                || RCG2CompanionPlugin.AllowManualShopControl.Value
                || !RCG2CompanionPlugin.AutoShopHealthItem.Value
                || !BoltNetwork.IsSinglePlayer
                || !Singleton<ScreenManager>.HasInstance())
            {
                _shopStep = AutoShopStep.Idle;
                return;
            }

            var shop = Singleton<ScreenManager>.instance.Find<UI_Shop>(checkSub: true);
            if (shop == null || !shop.gameObject.activeInHierarchy)
            {
                _shopStep = AutoShopStep.Idle;
                return;
            }

            var tShop = Traverse.Create(shop);
            if (tShop.Field("PlayingIntro").GetValue<bool>() || tShop.Field("PlayingOutro").GetValue<bool>())
                return;

            int cur = tShop.Field("CurrentPlayer").GetValue<int>();
            var queue = tShop.Field("PlayerQueueCached").GetValue<IList>();
            if (queue == null || cur < 0 || cur >= queue.Count)
            {
                _shopStep = AutoShopStep.Idle;
                return;
            }

            var entry = Traverse.Create(queue[cur]);
            bool isLocal = entry.Field("m_localPlayer").GetValue<bool>();
            int localId = entry.Field("LocalPlayerID").GetValue<int>();
            if (!isLocal || localId != RCG2CompanionPlugin.AILocalSlot)
            {
                _shopStep = AutoShopStep.Idle;
                return;
            }

            switch (_shopStep)
            {
                case AutoShopStep.Idle:
                    _shopStep = AutoShopStep.WaitReady;
                    _shopTimer = 0.65f;
                    break;

                case AutoShopStep.WaitReady:
                    _shopTimer -= unscaledDt;
                    if (_shopTimer > 0f) return;
                    ExecuteRandomHealthPurchase(shop, tShop, entry);
                    _shopStep = AutoShopStep.WaitLeave;
                    _shopTimer = 0.65f;
                    break;

                case AutoShopStep.WaitLeave:
                    _shopTimer -= unscaledDt;
                    if (_shopTimer > 0f) return;
                    _shopStep = AutoShopStep.Done;
                    shop.OnBackPressed(localId);
                    break;
            }
        }

        private void ExecuteRandomHealthPurchase(UI_Shop shop, Traverse tShop, Traverse entry)
        {
            uint playerId = entry.Field("m_playerID").GetValue<uint>();
            int money = entry.Field("m_money").GetValue<int>();
            int invCount = entry.Field("m_inventoryCount").GetValue<int>();
            var slots = tShop.Field("m_slots").GetValue<List<UI_Store_Item>>();
            if (slots == null || slots.Count == 0) return;

            SimulationIteration iter = BoltLinker.OpenCurrentFrame();
            PlayerEntity aiPlayer = iter?.GetEntity<PlayerEntity>(playerId);
            float maxHp = aiPlayer != null && iter != null ? aiPlayer.MaxStamina(iter) : 100f;
            float hpPct = aiPlayer != null && iter != null ? aiPlayer.StaminaPercent(iter) : 1f;

            var candidates = new List<(UI_Store_Item slot, ConsumableData item, bool eatNow)>();
            for (int i = 0; i < slots.Count; i++)
            {
                var s = slots[i];
                if (s == null || !s.m_validPurchase || !(s.Data is ConsumableData cons)) continue;
                if (cons.m_itemPrice > money) continue;
                if (EstimateHealAmount(cons, maxHp) <= 0.5f || cons.m_SuccessRate < 50f) continue;

                if (invCount < 10)
                    candidates.Add((s, cons, false));
                else if (hpPct < 0.85f)
                    candidates.Add((s, cons, true));
            }

            if (candidates.Count == 0) return;

            var pick = candidates[Rng.Next(candidates.Count)];
            BoltLinker.AddEvent(new BuyStoreItem
            {
                m_playerID = playerId,
                m_itemHash = pick.item.NameHash,
                m_buyAction = pick.eatNow ? BuyStoreItem.BuyAction.USE : BuyStoreItem.BuyAction.GO_INVENTORY
            });
            pick.slot.DidPurchase();
            shop.PlaySFX("Confirm_Store");

            string charName = aiPlayer != null ? RCG2EntityUtil.GetCharacterDisplayName(aiPlayer) : "AI Partner";
            string verb = pick.eatNow ? "used" : "bought";
            RCG2CompanionPlugin.LogInfo($"[AI Shop] {charName} {verb} {pick.item.name} (${pick.item.m_itemPrice})");
            RCG2CompanionPlugin.ShowToast($"{charName} {verb} {pick.item.name}");
        }

        public static float EstimateHealAmount(ConsumableData cons, float maxHp)
        {
            if (cons == null || cons.m_actions == null) return 0f;
            float total = 0f;
            for (int i = 0; i < cons.m_actions.Count; i++)
            {
                var act = cons.m_actions[i];
                if (act == null) continue;
                if (act.m_stat == AddStatValue.StatType.Stamina && act.m_value > 0f)
                {
                    total += act.m_percentage ? (act.m_value / 100f) * maxHp : act.m_value;
                }
            }
            return total;
        }
    }
}
