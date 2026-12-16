using System.Collections.Generic;
using RCG.Entities.Bosses.Ken;
using RCG.Entities.Bosses.Marian;
using RCG.Entities.Bosses.Primo;
using RCG.Rollback.Components;
using RCG.Rollback.Components.Bosses;
using RCG.Rollback.Components.Bosses.Blaire;
using RCG.Rollback.Components.Bosses.Helicopter;
using RCG.Rollback.Components.Bosses.Ken;
using RCG.Rollback.Components.Bosses.Ken.DragonTwins;
using RCG.Rollback.Components.Bosses.Ken.DragonTwins.States;
using RCG.Rollback.Components.Bosses.Marian;
using RCG.Rollback.Components.Bosses.Primo;
using RCG.Rollback.Components.Bosses.Provie;
using RCG.Rollback.Components.Bosses.Sabu;
using RCG.Rollback.Components.Bosses.Tsuiko;
using RCG.UI;
using RCG.UI.Screens.Widgets;
using Tools.BinaryRollback;
using UnityEngine;

namespace RCG2Companion
{
    /// <summary>
    /// Custom boss-focused AI combat patterns & hazard evasion for ALL 10 River City Girls 2 boss encounters,
    /// using the exact decompiled RCG2 boss state classes, arena entities, and hazard colliders:
    ///   1. Ken (Mall 1st Encounter): PanicFire shield cover behind Ken.x, JumpKick sidestep, LieHittable / Tired /
    ///      TornadoKickDizzy / PostDash burst, ShootingGallery & BlindFire Z-evade, Guard Crush vs block.
    ///   2. Marian (Subway): Toxic Wasted safe-platform jumping (TW_PlatformEntity), Weapon_MarianDebris / Projectile
    ///      Z-evade, CrasherFinal shockwave jump, KOCutter charge evade & KOCutter_HitWall burst, aerial hit-and-run.
    ///   3. Provie (Nightclub): BulletEntity_ProvieHeatWave floor-wave jumps, center laser sidestep, Backspin spacing,
    ///      Provie_Dizzy & Provie_Taunt full burst.
    ///   4. Blaire (Woods): Timed parry (RBumper) on BlaireD20_BulletEntityPhysics dice, clear Death zombies/LARPers
    ///      while D20 shield is active, dodge Magician / AppleTater / TeleportAndAttack, short-burst punishes.
    ///   5. Tsuiko (Technos): Active Picstaview retro stage clearing into TsuikoPicstaDoorEntity (HoldInteractOnly!),
    ///      TsuikoElectroFloor & TsuikoFirewallRow escape, TsuikoDronePunch retreat, TsuikoLaser & Crosshair evade,
    ///      clear C.A.T.S. bots while TsuikoShield is up, burst TsuikoState_CheckPhone & TsuikoStopAtStation.
    ///   6. Primo (Cooking Show): 3.2u standoff on PrimoState_Lie / PrimoState_ChickaCha_Base (wakeup spice!) /
    ///      PrimoState_KnifeSpin_Base, jump-strike him off PrimoState_Applause_Phase0/1/2, evade BackupDancer /
    ///      BoomMic / CameraCrew, jump ElFlamencoFuego flame waves.
    ///   7. Ken & The Dragon Twins (Rematch): Primary DPS strictly locked on Ken; dodges DragonTwin_Shurikentity,
    ///      twin slash lunges, and PanicFire lobbed grenades without tunnel-visioning Ryuichi & Ryuji.
    ///   8. Attack Helicopter ("Get Da Choppah!"): 5-priority grenade loop — evade missiles/falling bombs -> aim &
    ///      throw held "Grenade" at chopper -> rush & pick up dropped "Grenade" -> hunt grenade-carrying thug -> thin thugs.
    ///   9. Three Lab Reactors (Food / Magic / Tech): Direct WorldBreakableEntity targeting on BossOrbBreakableEntity,
    ///      evade BossOrbAttackWave & BossOrbBallAttack + telegraph discharges, peel crowding mobs.
    ///  10. Sabu (Final Boss): Hide behind strong KB_PillarEntity (!m_isWeakPillar) during Sabu_KiBlastState,
    ///      full burst on Sabu_KiBlastTired / Sabu_RagingMiss / Sabu_KiTaunt, escape Sabu_BlackholeActive & debris,
    ///      evade Sabu_RagingAdvance / Sabu_DivePunch / Sabu_BKDash / Sabu_GunState, ignore fake SabuCloneEntity decoys,
    ///      disciplined 2-hit bursts + Guard Crush, and elevated 40% critical auto-heal threshold.
    /// </summary>
    public class BossTactics
    {
        public string ActiveBossName { get; private set; } = "";
        public string CurrentAction { get; private set; } = "";
        public float RecommendedHealThreshold { get; private set; } = -1f;

        private float _actionPulseTimer;
        private float _grenadePickupLockTimer;

        public void Reset()
        {
            ActiveBossName = "";
            CurrentAction = "";
            RecommendedHealThreshold = -1f;
            _actionPulseTimer = 0f;
            _grenadePickupLockTimer = 0f;
        }

        /// <summary>
        /// True when a boss state looks like "Lie/Down" but is specifically designed as a hittable punish window
        /// (e.g., Ken faceplanting after a missed dive kick in KenState_LieHittable!).
        /// </summary>
        public static bool IsBossSpecialPunishable(EnemyNetworkEntity e)
        {
            if (e == null || e.StateMachine == null) return false;
            var sm = e.StateMachine;

            if (e is KentityNetworked)
            {
                return sm.GetCurrentStateAs<KenState_LieHittable>() != null
                    || sm.GetCurrentStateAs<KenState_Tired>() != null
                    || sm.GetCurrentStateAs<KenState_TornadoKickDizzy>() != null;
            }
            if (e is MarintityNetworked)
            {
                return sm.GetCurrentStateAs<Marian_KOCutter_HitWall>() != null
                    || sm.GetCurrentStateAs<Marian_Taunt>() != null;
            }
            if (e is ProvintityNetworked)
            {
                return sm.GetCurrentStateAs<Provie_Dizzy>() != null
                    || sm.GetCurrentStateAs<Provie_Taunt>() != null;
            }
            if (e is TsuikoNetworked)
            {
                return sm.GetCurrentStateAs<TsuikoState_CheckPhone>() != null
                    || sm.GetCurrentStateAs<TsuikoStopAtStation>() != null;
            }
            if (e is SabuntityNetworked)
            {
                return sm.GetCurrentStateAs<Sabu_KiBlastTired>() != null
                    || sm.GetCurrentStateAs<Sabu_RagingMiss>() != null
                    || sm.GetCurrentStateAs<Sabu_KiTaunt>() != null;
            }
            return false;
        }

        /// <summary>
        /// True when a boss/clone/sub-entity is currently invulnerable, off-stage, or a decoy that shouldn't be chased.
        /// </summary>
        public static bool ShouldSkipBossTarget(SimulationIteration iter, EnemyNetworkEntity e)
        {
            if (e == null || e.StateMachine == null) return true;
            if (e is SabuCloneEntity) return true;
            if (e is HelicopterEntityNetworked) return true; // Immune to melee; damaged only by thrown Grenades!

            var sm = e.StateMachine;
            if (e is KentityNetworked)
            {
                return sm.GetCurrentStateAs<KenState_PanicFire_CowerEnter>() != null
                    || sm.GetCurrentStateAs<KenState_PanicFire_CowerLoop>() != null
                    || sm.GetCurrentStateAs<KenState_FakeOutDeathLoop>() != null
                    || sm.GetCurrentStateAs<KenState_Empty>() != null;
            }
            if (e is MarintityNetworked)
            {
                return sm.GetCurrentStateAs<Marian_PhaseTransition>() != null
                    || sm.GetCurrentStateAs<Marian_Wait>() != null
                    || sm.GetCurrentStateAs<Marian_Empty>() != null
                    || e.Position.y > 3.2f;
            }
            if (e is ProvintityNetworked)
            {
                return sm.GetCurrentStateAs<Provie_PhaseChange>() != null;
            }
            if (e is BlaireNetworked)
            {
                return sm.GetCurrentStateAs<Blaire_PhaseChange>() != null
                    || sm.GetCurrentStateAs<BlaireGetUp_PhaseChange>() != null
                    || sm.GetCurrentStateAs<BlaireTeleportStartState>() != null;
            }
            if (e is TsuikoNetworked)
            {
                return sm.GetCurrentStateAs<Tsuiko_PicstaviewBase>() != null
                    || sm.GetCurrentStateAs<TsuikoState_LaserTeleportBase>() != null;
            }
            if (e is PrimoEntityNetworked)
            {
                return sm.GetCurrentStateAs<PrimoState_PhaseTransition>() != null;
            }
            if (e is SabuntityNetworked)
            {
                return sm.GetCurrentStateAs<Sabu_PhaseChange>() != null
                    || sm.GetCurrentStateAs<Sabu_JumpToPhaseChange>() != null
                    || sm.GetCurrentStateAs<Sabu_FakeOutKill>() != null;
            }
            return false;
        }

        public bool TryRunBossTactics(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            List<EnemyNetworkEntity> enemies,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            if (_actionPulseTimer > 0f) _actionPulseTimer -= dt;
            if (_grenadePickupLockTimer > 0f) _grenadePickupLockTimer -= dt;

            ActiveBossName = "";
            CurrentAction = "";
            RecommendedHealThreshold = -1f;

            if (iter == null || me == null) return false;

            // 1. Check Three Lab Reactors FIRST (BossOrbBreakableEntity is a WorldBreakableEntity!)
            BossOrbBreakableEntity activeOrb = FindActiveLabReactor(iter);
            if (activeOrb != null)
            {
                ActiveBossName = "LabReactor";
                HandleLabReactor(iter, aiCtrl, me, human, activeOrb, enemies, nav, brain, dt, ref input);
                return true;
            }

            // 2. Check active BossEntity encounters
            BossEntity activeBoss = FindActiveBoss(iter, enemies);
            if (activeBoss == null) return false;

            switch (activeBoss)
            {
                case KentityNetworked ken:
                    ActiveBossName = HasActiveDragonTwins(iter) ? "Ken+Twins" : "Ken";
                    HandleKenAndTwins(iter, aiCtrl, me, human, ken, enemies, nav, brain, dt, ref input);
                    return true;

                case MarintityNetworked marian:
                    ActiveBossName = "Marian";
                    HandleMarian(iter, aiCtrl, me, human, marian, enemies, nav, brain, dt, ref input);
                    return true;

                case ProvintityNetworked provie:
                    ActiveBossName = "Provie";
                    HandleProvie(iter, aiCtrl, me, human, provie, nav, brain, dt, ref input);
                    return true;

                case BlaireNetworked blaire:
                    ActiveBossName = "Blaire";
                    HandleBlaire(iter, aiCtrl, me, human, blaire, enemies, nav, brain, dt, ref input);
                    return true;

                case TsuikoNetworked tsuiko:
                    ActiveBossName = "Tsuiko";
                    HandleTsuiko(iter, aiCtrl, me, human, tsuiko, enemies, nav, brain, dt, ref input);
                    return true;

                case PrimoEntityNetworked primo:
                    ActiveBossName = "Primo";
                    HandlePrimo(iter, aiCtrl, me, human, primo, nav, brain, dt, ref input);
                    return true;

                case HelicopterEntityNetworked chopper:
                    ActiveBossName = "Helicopter";
                    HandleHelicopter(iter, aiCtrl, me, human, chopper, enemies, nav, brain, dt, ref input);
                    return true;

                case SabuntityNetworked sabu:
                    ActiveBossName = "Sabu";
                    RecommendedHealThreshold = Mathf.Max(0.40f, RCG2CompanionPlugin.CriticalHealthThreshold.Value);
                    HandleSabu(iter, aiCtrl, me, human, sabu, enemies, nav, brain, dt, ref input);
                    return true;

                default:
                    ActiveBossName = activeBoss.ClassName ?? "Boss";
                    HandleGenericBoss(iter, aiCtrl, me, human, activeBoss, nav, brain, dt, ref input);
                    return true;
            }
        }

        // =========================================================================
        // 1 & 7. KEN (MALL) & KEN + DRAGON TWINS (SANWAKAI TOWER REMATCH)
        // =========================================================================
        private void HandleKenAndTwins(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            KentityNetworked ken,
            List<EnemyNetworkEntity> enemies,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            var sm = ken.StateMachine;
            Vector3 myPos = me.Position;

            // Priority 1: SHIELD / FIRING SQUAD INTERMISSION (KenState_PanicFire_CowerEnter / CowerLoop)!
            // Stand directly in front of Ken's background shield X position and dodge any lobbed Twins grenades!
            if (sm?.GetCurrentStateAs<KenState_PanicFire_CowerEnter>() != null
                || sm?.GetCurrentStateAs<KenState_PanicFire_CowerLoop>() != null)
            {
                if (brain.DodgeIncomingBullets(iter, me, dt, ref input))
                {
                    CurrentAction = "Shield-DodgeGrenade";
                    return;
                }

                float safeZ = Mathf.Clamp(myPos.z, -4.2f, -1.6f);
                Vector3 shieldPocket = new Vector3(ken.Position.x, myPos.y, safeZ);
                if (Mathf.Abs(myPos.x - shieldPocket.x) > 0.42f)
                {
                    nav.MoveToward(iter, me, shieldPocket, dt, ref input, wantRun: Mathf.Abs(myPos.x - shieldPocket.x) > 1.8f, arriveRadius: 0.30f);
                    CurrentAction = "Hide-BehindShield!";
                }
                else
                {
                    brain.GuardOrParry(me, ken.Position.x, ref input, parryTap: false);
                    CurrentAction = "Cover-BehindShield";
                }
                return;
            }

            // Priority 2: Bait & sidestep Ken's post-shield Dive Kick (KenState_PanicFire_Exit / KenState_JumpKick)!
            if (sm?.GetCurrentStateAs<KenState_PanicFire_Exit>() != null
                || sm?.GetCurrentStateAs<KenState_JumpKick>() != null)
            {
                brain.EvadeAwayFrom(iter, me, ken.Position, 2.8f, dt, ref input, useDodgeZ: true);
                CurrentAction = "Sidestep-DiveKick";
                return;
            }

            // Priority 3: Dodge DragonTwin shurikens & Ken's horizontal bullets!
            if (DodgeTwinShurikens(iter, me, brain, dt, ref input))
            {
                CurrentAction = "Evade-Shuriken";
                return;
            }
            if (brain.DodgeIncomingBullets(iter, me, dt, ref input))
            {
                CurrentAction = "Evade-Gunfire";
                return;
            }

            // Priority 4: Ken Gunfire states (KenState_GunState / KenState_ShootingGallery / KenState_BlindFire)
            if (sm?.GetCurrentStateAs<KenState_GunState>() != null
                || sm?.GetCurrentStateAs<KenActivate_ShootingGallery>() != null
                || sm?.GetCurrentStateAs<KenActivate_BlindFire>() != null)
            {
                float dz = myPos.z - ken.Position.z;
                if (Mathf.Abs(dz) < 1.35f)
                {
                    float safeZ = nav.PickSafeSidestepZ(iter, myPos, dz >= 0f ? 1f : -1f);
                    if (Mathf.Abs(safeZ) > 0.5f)
                    {
                        input.Move(0f, safeZ, run: false);
                        CurrentAction = "Sidestep-GunLane";
                        return;
                    }
                }
                brain.GuardOrParry(me, ken.Position.x, ref input, parryTap: false);
                CurrentAction = "Guard-Gunfire";
                return;
            }

            // Priority 5: Active BodyguardEntity hazards (BGPState_PanicFire / BGPState_TornadoKick / BGPState_Escort)
            iter.GetEntities(out IRestrictedList<BodyguardEntity> guards);
            if (guards != null)
            {
                for (int i = 0; i < guards.RestrictedCount; i++)
                {
                    var bg = guards[i];
                    if (bg == null || bg.StateMachine == null) continue;
                    bool dangerous = bg.StateMachine.GetCurrentStateAs<BGPState_PanicFire>() != null
                        || bg.StateMachine.GetCurrentStateAs<BGPState_TornadoKick>() != null
                        || bg.StateMachine.GetCurrentStateAs<BGPState_Escort>() != null;
                    if (dangerous && Vector3.Distance(myPos, bg.Position) < 2.8f)
                    {
                        brain.EvadeAwayFrom(iter, me, bg.Position, 3.2f, dt, ref input, useDodgeZ: true);
                        CurrentAction = "Evade-Bodyguard";
                        return;
                    }
                }
            }

            // Priority 6: Dragon Twins (Ryuichi & Ryuji) — evade their jump/spin slashes, NEVER waste combos chasing them!
            iter.GetEntities(out IRestrictedList<DragonTwintityNetworked> twins);
            if (twins != null)
            {
                for (int i = 0; i < twins.RestrictedCount; i++)
                {
                    var twin = twins[i];
                    if (twin == null || twin.StateMachine == null) continue;
                    if (twin.StateMachine.GetCurrentStateAs<DragonTwin_Hidden>() != null) continue;

                    bool attacking = twin.StateMachine.GetCurrentStateAs<DragonTwin_AttackBase>() != null
                        || twin.StateMachine.GetCurrentStateAs<DragonTwin_SpinSlashAttack>() != null
                        || twin.StateMachine.GetCurrentStateAs<DragonTwin_JumpSlashAttack>() != null
                        || twin.StateMachine.GetCurrentStateAs<DragonTwin_JumpSlashIntro>() != null;

                    if (attacking && Vector3.Distance(myPos, twin.Position) < 2.6f && Mathf.Abs(myPos.z - twin.Position.z) < 0.90f)
                    {
                        brain.EvadeAwayFrom(iter, me, twin.Position, 3.0f, dt, ref input, useDodgeZ: true);
                        CurrentAction = "Evade-DragonTwin";
                        return;
                    }
                }
            }

            // Priority 7: HUGE PUNISH WINDOWS (LieHittable after missed dive kick, Tired, TornadoKickDizzy, PostDash, Groggy)!
            bool bigPunish = IsBossSpecialPunishable(ken)
                || RCG2EntityUtil.IsEnemyGroggy(ken)
                || sm?.GetCurrentStateAs<KenAnimation_PostDash>() != null;

            if (bigPunish)
            {
                brain.AttackTarget(iter, aiCtrl, me, ken, dt, ref input, maxCombo: 4, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0f, human: human);
                CurrentAction = "BURST-KenVulnerable!";
                return;
            }

            if (ShouldSkipBossTarget(iter, ken))
            {
                CurrentAction = "Wait-Ken";
                return;
            }

            // Priority 8: Focus primary DPS strictly on Ken!
            brain.AttackTarget(iter, aiCtrl, me, ken, dt, ref input, maxCombo: 3, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0.24f, human: human);
            CurrentAction = "Focus-Ken";
        }

        private bool DodgeTwinShurikens(SimulationIteration iter, PlayerEntity me, CompanionBrain brain, float dt, ref InputBuilder input)
        {
            iter.GetEntities(out IRestrictedList<DragonTwin_Shurikentity> shurikens);
            if (shurikens == null) return false;
            for (int i = 0; i < shurikens.RestrictedCount; i++)
            {
                var sh = shurikens[i];
                if (sh == null || !sh.ActiveAttack) continue;
                if (Mathf.Abs(me.Position.x - sh.Position.x) < 3.6f && Mathf.Abs(me.Position.z - sh.Position.z) < 0.95f)
                {
                    brain.EvadeAwayFrom(iter, me, sh.Position, 2.4f, dt, ref input, useDodgeZ: true);
                    return true;
                }
            }
            return false;
        }

        private static bool HasActiveDragonTwins(SimulationIteration iter)
        {
            iter.GetEntities(out IRestrictedList<DragonTwintityNetworked> twins);
            return twins != null && twins.RestrictedCount > 0;
        }

        // =========================================================================
        // 2. MARIAN (SUBWAY) — TOXIC WASTED PLATFORMS, DEBRIS, CRASHER, KO CUTTER
        // =========================================================================
        private void HandleMarian(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            MarintityNetworked marian,
            List<EnemyNetworkEntity> enemies,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            var sm = marian.StateMachine;

            // Priority 1: Toxic Wasted Acid Flood -> jump onto active TW_PlatformEntity safe platforms!
            var arenaData = iter.GetFirst<MarianArenaData>();
            if (arenaData != null && (arenaData.m_state & ArenaState.ToxicWasted) != 0)
            {
                HandleMarianToxicWasted(iter, me, nav, dt, ref input);
                return;
            }

            // Priority 2: Evade thrown debris (WeaponEntity / Projectile_MarianDebris) & bullets!
            if (EvadeMarianDebris(iter, me, nav, brain, dt, ref input))
            {
                CurrentAction = "Evade-Debris";
                return;
            }
            if (brain.DodgeIncomingBullets(iter, me, dt, ref input))
            {
                CurrentAction = "Evade-Shockwave";
                return;
            }

            // Priority 3: Jump Marian's CrasherFinal / ToxicWasted_Impact ground-pound shockwaves!
            bool groundSlam = sm?.GetCurrentStateAs<Marian_CrasherFinalDrop>() != null
                || sm?.GetCurrentStateAs<Marian_CrasherFinalImpact>() != null
                || sm?.GetCurrentStateAs<Marian_ToxicWasted_Impact>() != null;

            if (groundSlam && me.IsGrounded && Vector3.Distance(me.Position, marian.Position) < 5.5f)
            {
                nav.TriggerJump(ref input, 0.36f);
                CurrentAction = "Jump-CrasherWave";
                return;
            }

            // Priority 4: Evade Marian's armored KO Cutter homing charge / Elbow Piston / Special!
            bool armoredCharge = sm?.GetCurrentStateAs<Marian_KOCutter_ChargeStart>() != null
                || sm?.GetCurrentStateAs<Marian_KOCutter_ChargeLoop>() != null
                || sm?.GetCurrentStateAs<Marian_KOCutter_HomingAttack_Base>() != null
                || sm?.GetCurrentStateAs<Marian_ElbowPiston_AttackStart>() != null
                || sm?.GetCurrentStateAs<Marian_SpecialAttack>() != null;

            if (armoredCharge)
            {
                brain.EvadeAwayFrom(iter, me, marian.Position, 3.4f, dt, ref input, useDodgeZ: true);
                CurrentAction = "Evade-KOCutter!";
                return;
            }

            // Priority 5: HUGE PUNISH WINDOW when Marian smashes into the wall (Marian_KOCutter_HitWall) or Taunts!
            if (IsBossSpecialPunishable(marian) || RCG2EntityUtil.IsEnemyGroggy(marian))
            {
                brain.AttackTarget(iter, aiCtrl, me, marian, dt, ref input, maxCombo: 4, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0.25f, human: human);
                CurrentAction = "BURST-WallStun!";
                return;
            }

            if (ShouldSkipBossTarget(iter, marian))
            {
                CurrentAction = "Wait-MarianReturn";
                return;
            }

            // Priority 6: Respect close-range command grabs; use aerial jump-ins & short 2-hit hit-and-run!
            if (marian.IsAboutToOrIsAttackingSomeone() && Vector3.Distance(me.Position, marian.Position) < 2.2f)
            {
                brain.EvadeAwayFrom(iter, me, marian.Position, 2.9f, dt, ref input, useDodgeZ: true);
                CurrentAction = "Evade-MarianGrab";
                return;
            }

            brain.AttackTarget(
                iter, aiCtrl, me, marian, dt, ref input,
                maxCombo: 2,
                useAerial: true,
                useSpecial: true,
                useRecruit: true,
                retreatAfterCombo: 0.44f,
                human: human);
            CurrentAction = "Aerial-HitAndRun";
        }

        private void HandleMarianToxicWasted(
            SimulationIteration iter,
            PlayerEntity me,
            Navigator nav,
            float dt,
            ref InputBuilder input)
        {
            iter.GetEntities(out IRestrictedList<TW_PlatformEntity> plats);
            if (plats == null || plats.RestrictedCount == 0)
            {
                CurrentAction = "ToxicWasted-Wait";
                return;
            }

            TW_PlatformEntity bestPlat = null;
            float bestScore = float.MaxValue;
            Vector3 myPos = me.Position;

            for (int i = 0; i < plats.RestrictedCount; i++)
            {
                var p = plats[i];
                if (p == null || !p.Data.m_active) continue;
                float d = Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(p.GroundPoint.x, p.GroundPoint.z));
                if (!p.ActiveAttack) d -= 1.6f; // Prefer already-landed safe platforms
                if (d < bestScore)
                {
                    bestScore = d;
                    bestPlat = p;
                }
            }

            if (bestPlat == null)
            {
                CurrentAction = "ToxicWasted-Seek";
                return;
            }

            if (bestPlat.ActiveAttack && Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(bestPlat.GroundPoint.x, bestPlat.GroundPoint.z)) < 1.35f)
            {
                Vector3 side = bestPlat.GroundPoint + new Vector3(myPos.x >= bestPlat.GroundPoint.x ? 1.85f : -1.85f, 0f, 0f);
                nav.MoveToward(iter, me, side, dt, ref input, wantRun: true, arriveRadius: 0.35f, allowPitJump: false, allowLadders: false, allowDoorTriggers: true);
                CurrentAction = "Dodge-FallingPlat";
                return;
            }

            Vector3 safeTop = bestPlat.RespawnPoint;
            float flatDist = Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(safeTop.x, safeTop.z));

            if (flatDist < 0.75f && myPos.y >= bestPlat.Position.y + 0.35f)
            {
                CurrentAction = "Safe-OnPlatform";
                return;
            }

            float dx = safeTop.x - myPos.x;
            float dz = safeTop.z - myPos.z;
            input.Move(Mathf.Abs(dx) > 0.18f ? Mathf.Sign(dx) : 0f, Mathf.Abs(dz) > 0.18f ? Mathf.Sign(dz) : 0f, run: flatDist > 2.2f);
            if (flatDist < 2.15f && me.IsGrounded && myPos.y < bestPlat.Position.y + 0.35f)
            {
                nav.TriggerJump(ref input, 0.38f);
                CurrentAction = "Jump-SafePlatform";
                return;
            }
            CurrentAction = "Rush-SafePlatform";
        }

        private bool EvadeMarianDebris(SimulationIteration iter, PlayerEntity me, Navigator nav, CompanionBrain brain, float dt, ref InputBuilder input)
        {
            iter.GetEntities(out IRestrictedList<WeaponEntity> weapons);
            if (weapons == null) return false;
            Vector3 myPos = me.Position;

            for (int i = 0; i < weapons.RestrictedCount; i++)
            {
                var w = weapons[i];
                if (w == null || !w.ActiveAttack) continue;
                if ((w.Team(iter) & TeamType.PlayerTeam) != 0) continue;

                float dx = Mathf.Abs(myPos.x - w.Position.x);
                float dz = Mathf.Abs(myPos.z - w.Position.z);
                if (dx < 2.9f && dz < 0.95f)
                {
                    if (me.IsGrounded && dx < 1.6f) nav.TriggerJump(ref input, 0.30f);
                    else brain.EvadeAwayFrom(iter, me, w.Position, 2.5f, dt, ref input, useDodgeZ: true);
                    return true;
                }
            }
            return false;
        }

        // =========================================================================
        // 3. PROVIE (NIGHTCLUB) — CENTER LASER, HEAT WAVES, BACKSPIN, DIZZY BURST
        // =========================================================================
        private void HandleProvie(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            ProvintityNetworked provie,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            // Priority 1: Jump over expanding BulletEntity_ProvieHeatWave floor fire waves!
            iter.GetEntities(out IRestrictedList<BulletEntity_ProvieHeatWave> waves);
            if (waves != null)
            {
                for (int i = 0; i < waves.RestrictedCount; i++)
                {
                    var w = waves[i];
                    if (w == null || !w.ActiveAttack) continue;
                    float dx = me.Position.x - w.Position.x;
                    bool approaching = (w.Velocity.x * dx) > -0.2f;
                    if (approaching && Mathf.Abs(dx) < 2.20f && Mathf.Abs(me.Position.z - w.Position.z) < 1.9f && me.IsGrounded)
                    {
                        nav.TriggerJump(ref input, 0.36f);
                        CurrentAction = "Jump-FireWave";
                        return;
                    }
                }
            }

            // Priority 2: Sidestep center-lane robot laser (BulletEntityKinemetic_Laser)
            iter.GetEntities(out IRestrictedList<BulletEntityKinemetic_Laser> lasers);
            if (lasers != null)
            {
                for (int i = 0; i < lasers.RestrictedCount; i++)
                {
                    var l = lasers[i];
                    if (l == null) continue;
                    if (Mathf.Abs(me.Position.z - l.Position.z) < 1.15f)
                    {
                        float safeZ = nav.PickSafeSidestepZ(iter, me.Position, me.Position.z >= l.Position.z ? 1f : -1f);
                        if (Mathf.Abs(safeZ) > 0.5f)
                        {
                            input.Move(0f, safeZ, run: false);
                            CurrentAction = "Evade-CenterLaser";
                            return;
                        }
                    }
                }
            }

            if (brain.DodgeIncomingBullets(iter, me, dt, ref input))
            {
                CurrentAction = "Evade-Projectile";
                return;
            }

            var sm = provie.StateMachine;

            // Priority 3: FULL BURST during Provie_Dizzy or Provie_Taunt!
            if (IsBossSpecialPunishable(provie) || RCG2EntityUtil.IsEnemyGroggy(provie))
            {
                brain.AttackTarget(iter, aiCtrl, me, provie, dt, ref input, maxCombo: 4, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0f, human: human);
                CurrentAction = "BURST-ProvieDizzy!";
                return;
            }

            // Priority 4: Space out Provie_BackspinBase / ActivateBackspin / SpecialAttack tornado spins!
            bool spinning = sm?.GetCurrentStateAs<Provie_BackspinBase>() != null
                || sm?.GetCurrentStateAs<Provie_ActivateBackspin>() != null
                || sm?.GetCurrentStateAs<Provie_SpecialAttack>() != null;

            if (spinning)
            {
                if (Vector3.Distance(me.Position, provie.Position) < 3.0f)
                {
                    brain.EvadeAwayFrom(iter, me, provie.Position, 3.25f, dt, ref input, useDodgeZ: true);
                    CurrentAction = "Evade-BreakdanceSpin";
                }
                else
                {
                    brain.GuardOrParry(me, provie.Position.x, ref input, parryTap: false);
                    CurrentAction = "Guard-Spin";
                }
                return;
            }

            if (ShouldSkipBossTarget(iter, provie))
            {
                CurrentAction = "Wait-PhaseChange";
                return;
            }

            brain.AttackTarget(iter, aiCtrl, me, provie, dt, ref input, maxCombo: 3, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0.22f, human: human);
            CurrentAction = "Fight-Provie";
        }

        // =========================================================================
        // 4. BLAIRE (THE WITCH) — PARRY D20 DICE, CLEAR DEATH ZOMBIES, DODGE TAROT
        // =========================================================================
        private void HandleBlaire(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            BlaireNetworked blaire,
            List<EnemyNetworkEntity> enemies,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            Vector3 myPos = me.Position;
            var sm = blaire.StateMachine;

            // Priority 1: TIMED PARRY incoming BlaireD20_BulletEntityPhysics dice back at Blaire!
            iter.GetEntities(out IRestrictedList<BlaireD20_BulletEntityPhysics> dice);
            if (dice != null && me.IsGrounded)
            {
                for (int i = 0; i < dice.RestrictedCount; i++)
                {
                    var d = dice[i];
                    if (d == null || !d.ActiveAttack) continue;
                    if ((d.Team(iter) & TeamType.PlayerTeam) != 0) continue;

                    float dx = d.Position.x - myPos.x;
                    float dz = d.Position.z - myPos.z;
                    float dist = Mathf.Sqrt(dx * dx + dz * dz);
                    bool comingAtMe = (d.Velocity.x * (-dx) + d.Velocity.z * (-dz)) > 0.05f;

                    if (comingAtMe && dist <= 1.75f && Mathf.Abs(dz) <= 0.85f)
                    {
                        brain.GuardOrParry(me, d.Position.x, ref input, parryTap: true);
                        CurrentAction = "PARRY-D20Die!";
                        return;
                    }
                }
            }

            // Priority 2: Evade Blaire teleport dive / Apple Tater bounces / Magician lightning / Tarot orbs!
            if ((sm?.GetCurrentStateAs<BlaireTeleportAndAttack>() != null || sm?.GetCurrentStateAs<BlaireJumpAttackTeleportToGround>() != null)
                && Vector3.Distance(myPos, blaire.Position) < 2.6f)
            {
                brain.EvadeAwayFrom(iter, me, blaire.Position, 3.1f, dt, ref input, useDodgeZ: true);
                CurrentAction = "Evade-TeleportStrike";
                return;
            }

            iter.GetEntities(out IRestrictedList<BulletEntityPhysics_BlaireAppleTater> taters);
            if (taters != null)
            {
                for (int i = 0; i < taters.RestrictedCount; i++)
                {
                    var t = taters[i];
                    if (t != null && t.ActiveAttack && Vector3.Distance(myPos, t.Position) < 2.2f)
                    {
                        brain.EvadeAwayFrom(iter, me, t.Position, 2.8f, dt, ref input, useDodgeZ: true);
                        CurrentAction = "Evade-AppleTater";
                        return;
                    }
                }
            }

            iter.GetEntities(out IRestrictedList<BulletEntityKinemetic_BlaireMagician> magics);
            if (magics != null)
            {
                for (int i = 0; i < magics.RestrictedCount; i++)
                {
                    var m = magics[i];
                    if (m != null && m.ActiveAttack && Vector3.Distance(myPos, m.Position) < 2.4f)
                    {
                        brain.EvadeAwayFrom(iter, me, m.Position, 2.9f, dt, ref input, useDodgeZ: true);
                        CurrentAction = "Evade-Magician";
                        return;
                    }
                }
            }

            if (brain.DodgeIncomingBullets(iter, me, dt, ref input))
            {
                CurrentAction = "Evade-Tarot";
                return;
            }

            // Priority 3: Clear Death zombies / LARPer minions while Blaire is shielded or phasing!
            bool blaireShielded = HasActiveBlaireShield(iter)
                || sm?.GetCurrentStateAs<Blaire_D20_Attack_Loop>() != null
                || ShouldSkipBossTarget(iter, blaire);

            EnemyNetworkEntity minion = FindNearestMinion(iter, enemies, blaire, human, myPos, maxRange: blaireShielded ? 12f : 2.8f);
            if (minion != null)
            {
                brain.AttackTarget(iter, aiCtrl, me, minion, dt, ref input, maxCombo: 3, useAerial: false, useSpecial: false, useRecruit: true, retreatAfterCombo: 0f, human: human);
                CurrentAction = "Clear-DeathMinions";
                return;
            }

            if (blaireShielded)
            {
                if (Vector3.Distance(myPos, blaire.Position) < 2.8f)
                    brain.EvadeAwayFrom(iter, me, blaire.Position, 3.6f, dt, ref input, useDodgeZ: false);
                else
                    input.FaceDir(blaire.Position.x - myPos.x);
                CurrentAction = "Ready-ParryDice";
                return;
            }

            // Priority 4: Short-burst punishes on Blaire
            brain.AttackTarget(iter, aiCtrl, me, blaire, dt, ref input, maxCombo: 3, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0.26f, human: human);
            CurrentAction = "Punish-Blaire";
        }

        private static bool HasActiveBlaireShield(SimulationIteration iter)
        {
            iter.GetEntities(out IRestrictedList<BlaireEnvironment_D20ShieldEntity> shields);
            if (shields == null) return false;
            for (int i = 0; i < shields.RestrictedCount; i++)
            {
                if (shields[i] != null && shields[i].m_health > 0f && shields[i].ActiveDefence)
                    return true;
            }
            return false;
        }

        // =========================================================================
        // 5. TSUIKO (TECHNOS) — PICSTAVIEW RETRO STAGE, ARMS, ELECTRO FLOOR, LASERS
        // =========================================================================
        private void HandleTsuiko(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            TsuikoNetworked tsuiko,
            List<EnemyNetworkEntity> enemies,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            var sm = tsuiko.StateMachine;

            // Priority 1: PICSTAVIEW RETRO MINI-GAME STAGE!
            if (sm?.GetCurrentStateAs<Tsuiko_PicstaviewBase>() != null)
            {
                HandleTsuikoPicstaStage(iter, me, human, nav, dt, ref input);
                return;
            }

            Vector3 myPos = me.Position;

            // Priority 2: Escape active TsuikoElectroFloor or TsuikoFirewallRow IMMEDIATELY!
            if (nav.IsPointInFloorHazard(iter, myPos))
            {
                Vector3 center = new Vector3(0f, myPos.y, -2.5f);
                nav.MoveToward(iter, me, center, dt, ref input, wantRun: true, arriveRadius: 0.4f, allowPitJump: false, allowLadders: false);
                CurrentAction = "Escape-ElectroFloor";
                return;
            }

            // Priority 3: Retreat from TsuikoDronePunch overhead slamming robotic arms!
            iter.GetEntities(out IRestrictedList<TsuikoDronePunch> punches);
            if (punches != null)
            {
                for (int i = 0; i < punches.RestrictedCount; i++)
                {
                    var dp = punches[i];
                    if (dp != null && Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(dp.Position.x, dp.Position.z)) < 2.85f)
                    {
                        brain.EvadeAwayFrom(iter, me, dp.Position, 3.4f, dt, ref input, useDodgeZ: true);
                        CurrentAction = "Retreat-RobotArm";
                        return;
                    }
                }
            }

            if (sm?.GetCurrentStateAs<TsuikoState_DroneRobotPunchSummon>() != null && Vector3.Distance(myPos, tsuiko.Position) < 3.0f)
            {
                brain.EvadeAwayFrom(iter, me, tsuiko.Position, 3.4f, dt, ref input, useDodgeZ: true);
                CurrentAction = "Retreat-ArmSummon";
                return;
            }

            // Priority 4: Sidestep TsuikoLaser beams & TsuikoCrosshairEntity sky lock-ons!
            iter.GetEntities(out IRestrictedList<TsuikoLaser> lasers);
            if (lasers != null)
            {
                for (int i = 0; i < lasers.RestrictedCount; i++)
                {
                    var lz = lasers[i];
                    if (lz == null) continue;
                    Bounds b = lz.AttackBounds;
                    if (b.size.sqrMagnitude > 0.01f)
                    {
                        b.Expand(0.75f);
                        if (b.Contains(myPos))
                        {
                            brain.EvadeAwayFrom(iter, me, b.center, 2.4f, dt, ref input, useDodgeZ: true);
                            CurrentAction = "Evade-Laser";
                            return;
                        }
                    }
                }
            }

            iter.GetEntities(out IRestrictedList<TsuikoCrosshairEntity> crosshairs);
            if (crosshairs != null)
            {
                for (int i = 0; i < crosshairs.RestrictedCount; i++)
                {
                    var ch = crosshairs[i];
                    if (ch != null && Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(ch.Position.x, ch.Position.z)) < 1.9f)
                    {
                        brain.EvadeAwayFrom(iter, me, ch.Position, 2.6f, dt, ref input, useDodgeZ: true);
                        CurrentAction = "Evade-SkyCrosshair";
                        return;
                    }
                }
            }

            if (brain.DodgeIncomingBullets(iter, me, dt, ref input))
            {
                CurrentAction = "Evade-TsuikoShot";
                return;
            }

            // Priority 5: Clear C.A.T.S. bots while TsuikoShield is active or she's teleporting!
            bool shielded = iter.GetFirst<TsuikoShield>() != null || ShouldSkipBossTarget(iter, tsuiko);
            EnemyNetworkEntity catBot = FindNearestMinion(iter, enemies, tsuiko, human, myPos, maxRange: shielded ? 12f : 2.5f);
            if (catBot != null)
            {
                brain.AttackTarget(iter, aiCtrl, me, catBot, dt, ref input, maxCombo: 3, useAerial: false, useSpecial: false, useRecruit: true, retreatAfterCombo: 0f, human: human);
                CurrentAction = "Clear-CATSBot";
                return;
            }

            if (shielded)
            {
                CurrentAction = "Wait-ShieldDrop";
                return;
            }

            // Priority 6: Full burst while Tsuiko checks her phone (TsuikoState_CheckPhone / TsuikoStopAtStation), else hit-and-run!
            bool checkingPhone = IsBossSpecialPunishable(tsuiko);
            brain.AttackTarget(
                iter, aiCtrl, me, tsuiko, dt, ref input,
                maxCombo: checkingPhone ? 4 : 3,
                useAerial: !checkingPhone,
                useSpecial: true,
                useRecruit: true,
                retreatAfterCombo: checkingPhone ? 0f : 0.30f,
                human: human);
            CurrentAction = checkingPhone ? "BURST-CheckPhone!" : "Strike-Tsuiko";
        }

        private void HandleTsuikoPicstaStage(
            SimulationIteration iter,
            PlayerEntity me,
            PlayerEntity human,
            Navigator nav,
            float dt,
            ref InputBuilder input)
        {
            if (me.StateMachine?.GetCurrentStateAs<Tsuiko_PlayerWaitForTransition>() != null
                || me.StateMachine?.GetCurrentStateAs<Tsuiko_PlayerEnterDoor>() != null)
            {
                CurrentAction = "Picsta-Cleared";
                return;
            }

            TsuikoPicstaDoorEntity door = iter.GetFirst<TsuikoPicstaDoorEntity>();
            if (door != null)
            {
                Bounds detBounds = door.DetectionBounds.size.sqrMagnitude > 0.001f ? door.DetectionBounds : door.ColliderBounds;
                Vector3 doorPos = new Vector3(door.ColliderBounds.center.x, me.Position.y, door.ColliderBounds.center.z);

                bool inDoorSphere = RCG2EntityUtil.BoxIntersectSphere(detBounds, me.DetectionBounds.center, me.SphericalRadiusSqr * 0.90);
                bool centered = RCG2EntityUtil.BoxIntersectSphere(detBounds, me.DetectionBounds.center, me.SphericalRadiusSqr * 0.45);

                if (inDoorSphere)
                {
                    if (!centered)
                        nav.MoveToward(iter, me, doorPos, dt, ref input, wantRun: false, arriveRadius: 0.20f, allowDoorTriggers: true);
                    else
                        input.ClearMove();

                    // HoldInteractOnly fills the 0.5s Picsta door bar without air-punching!
                    input.HoldInteractOnly();
                    CurrentAction = "Picsta-EnterDoor";
                    return;
                }

                // Clear any Picsta pawn directly blocking our path
                iter.GetEntities(out IRestrictedList<TsuikoPicstaPawnEntity> pawns);
                if (pawns != null)
                {
                    for (int i = 0; i < pawns.RestrictedCount; i++)
                    {
                        var pawn = pawns[i];
                        if (pawn == null || pawn.GetStamina(iter) <= 0f) continue;
                        if (Vector3.Distance(me.Position, pawn.Position) < 1.50f && Mathf.Abs(me.Position.z - pawn.Position.z) < 0.65f)
                        {
                            input.FaceDir(pawn.Position.x - me.Position.x);
                            if (_actionPulseTimer <= 0f)
                            {
                                input.Light();
                                _actionPulseTimer = 0.18f;
                            }
                            CurrentAction = "Picsta-HitPawn";
                            return;
                        }
                    }
                }

                nav.MoveToward(iter, me, doorPos, dt, ref input, wantRun: true, arriveRadius: 0.35f, allowPitJump: true, allowLadders: true);
                CurrentAction = "Picsta-ToDoor";
                return;
            }

            if (human != null)
            {
                nav.MoveToward(iter, me, human.Position, dt, ref input, wantRun: true, arriveRadius: 1.2f, allowPitJump: true, allowLadders: true);
                CurrentAction = "Picsta-Follow";
            }
        }

        // =========================================================================
        // 6. PRIMO (COOKING SHOW) — CHICKACHA WAKEUP SPICE, APPLAUSE SIGN, FLAMENCO
        // =========================================================================
        private void HandlePrimo(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            PrimoEntityNetworked primo,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            Vector3 myPos = me.Position;
            Vector3 pPos = primo.Position;
            var sm = primo.StateMachine;

            // Priority 1: Jump over horizontal flame waves & dodge explosive peppers!
            if (brain.DodgeIncomingBullets(iter, me, dt, ref input))
            {
                CurrentAction = "Dodge-Fire/Peppers";
                return;
            }

            // Priority 2: WAKEUP SPICE STANDOFF (PrimoState_Lie / PrimoState_ChickaCha_Base / PrimoState_KnifeSpin_Base)!
            bool wakeupDanger = RCG2EntityUtil.IsEnemyDown(primo)
                || sm?.GetCurrentStateAs<PrimoState_Lie>() != null
                || sm?.GetCurrentStateAs<PrimoState_ChickaCha_Base>() != null
                || sm?.GetCurrentStateAs<PrimoState_KnifeSpin_Base>() != null
                || sm?.GetCurrentStateAs<PrimoTransition_KnifeSpin_Start>() != null
                || sm?.GetCurrentStateAs<PrimoTransition_KnifeSpin_Jump>() != null;

            if (wakeupDanger)
            {
                if (Vector3.Distance(myPos, pPos) < 3.25f)
                {
                    brain.EvadeAwayFrom(iter, me, pPos, 3.45f, dt, ref input, useDodgeZ: true);
                    CurrentAction = "Bait-WakeupSpice!";
                }
                else
                {
                    input.FaceDir(pPos.x - myPos.x);
                    CurrentAction = "Wait-WakeupSpice";
                }
                return;
            }

            // Priority 3: Avoid Flamenco BackupDancerEntity, BoomMicEntity, and CameraCrewEntity!
            if (EvadePrimoStageHazards(iter, me, brain, dt, ref input))
            {
                CurrentAction = "Evade-StageCrew";
                return;
            }

            // Priority 4: APPLAUSE SIGN ANTI-AIR (PrimoState_Applause_Phase0 / Phase1 / Phase2)!
            bool onApplauseSign = sm?.GetCurrentStateAs<PrimoState_Applause_Phase0>() != null
                || sm?.GetCurrentStateAs<PrimoState_Applause_Phase1>() != null
                || sm?.GetCurrentStateAs<PrimoState_Applause_Phase2>() != null
                || sm?.GetCurrentStateAs<PrimoTransition_Applause_JumpUp>() != null
                || pPos.y > 0.85f;

            if (onApplauseSign)
            {
                float dx = pPos.x - myPos.x;
                float dz = pPos.z - myPos.z;
                if (Mathf.Abs(dx) <= 1.65f && Mathf.Abs(dz) <= 0.65f)
                {
                    input.FaceDir(dx);
                    if (me.IsGrounded)
                    {
                        nav.TriggerJump(ref input, 0.34f);
                    }
                    else if (_actionPulseTimer <= 0f)
                    {
                        input.Light();
                        _actionPulseTimer = 0.15f;
                    }
                    CurrentAction = "AntiAir-ApplauseSign!";
                    return;
                }

                Vector3 underSign = new Vector3(pPos.x, 0f, pPos.z);
                nav.MoveToward(iter, me, underSign, dt, ref input, wantRun: true, arriveRadius: 0.55f);
                CurrentAction = "Chase-ApplauseSign";
                return;
            }

            if (ShouldSkipBossTarget(iter, primo))
            {
                CurrentAction = "Wait-PhaseTransition";
                return;
            }

            brain.AttackTarget(iter, aiCtrl, me, primo, dt, ref input, maxCombo: 3, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0.25f, human: human);
            CurrentAction = "Fight-Primo";
        }

        private bool EvadePrimoStageHazards(SimulationIteration iter, PlayerEntity me, CompanionBrain brain, float dt, ref InputBuilder input)
        {
            Vector3 myPos = me.Position;

            iter.GetEntities(out IRestrictedList<BackupDancerEntity> dancers);
            if (dancers != null)
            {
                for (int i = 0; i < dancers.RestrictedCount; i++)
                {
                    var d = dancers[i];
                    if (d != null && Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(d.Position.x, d.Position.z)) < 1.65f)
                    {
                        brain.EvadeAwayFrom(iter, me, d.Position, 2.3f, dt, ref input, useDodgeZ: true);
                        return true;
                    }
                }
            }

            iter.GetEntities(out IRestrictedList<BoomMicEntity> mics);
            if (mics != null)
            {
                for (int i = 0; i < mics.RestrictedCount; i++)
                {
                    var m = mics[i];
                    if (m != null && Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(m.Position.x, m.Position.z)) < 1.75f)
                    {
                        brain.EvadeAwayFrom(iter, me, m.Position, 2.4f, dt, ref input, useDodgeZ: true);
                        return true;
                    }
                }
            }

            iter.GetEntities(out IRestrictedList<CameraCrewEntity> crew);
            if (crew != null)
            {
                for (int i = 0; i < crew.RestrictedCount; i++)
                {
                    var c = crew[i];
                    if (c != null && Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(c.Position.x, c.Position.z)) < 1.65f)
                    {
                        brain.EvadeAwayFrom(iter, me, c.Position, 2.3f, dt, ref input, useDodgeZ: true);
                        return true;
                    }
                }
            }
            return false;
        }

        // =========================================================================
        // 8. ATTACK HELICOPTER ("GET DA CHOPPAH!") — 5-PRIORITY GRENADE LOOP
        // =========================================================================
        private void HandleHelicopter(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            HelicopterEntityNetworked chopper,
            List<EnemyNetworkEntity> enemies,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            Vector3 myPos = me.Position;

            // PRIORITY 1: Evade HelicopterBulletEntity_MissileAcross homing missiles & falling bombs!
            iter.GetEntities(out IRestrictedList<HelicopterBulletEntity_MissileAcross> missiles);
            if (missiles != null)
            {
                for (int i = 0; i < missiles.RestrictedCount; i++)
                {
                    var m = missiles[i];
                    if (m != null && m.ActiveAttack && Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(m.Position.x, m.Position.z)) < 3.2f)
                    {
                        brain.EvadeAwayFrom(iter, me, m.Position, 3.6f, dt, ref input, useDodgeZ: true);
                        CurrentAction = "Evade-Missile";
                        return;
                    }
                }
            }
            if (brain.DodgeIncomingBullets(iter, me, dt, ref input))
            {
                CurrentAction = "Evade-Bomb";
                return;
            }

            // PRIORITY 2: Holding a Grenade -> immediately align Z & THROW IT AT THE CHOPPER (PlayerInput.Y)!
            var held = me.HeldWeapon(iter) as WeaponEntity;
            if (held != null)
            {
                if (held.WeaponName == "Grenade")
                {
                    Vector3 chopPos = chopper.Position;
                    float dx = chopPos.x - myPos.x;
                    float dz = chopPos.z - myPos.z;

                    if (Mathf.Abs(dz) > 1.2f && _grenadePickupLockTimer <= 0f)
                    {
                        input.Move(0f, Mathf.Sign(dz), run: false);
                        CurrentAction = "Aim-Grenade";
                        return;
                    }

                    input.FaceDir(dx);
                    if (_actionPulseTimer <= 0f)
                    {
                        input.Heavy();
                        _actionPulseTimer = 0.28f;
                    }
                    CurrentAction = "THROW-Grenade!";
                    return;
                }
                else
                {
                    input.Heavy();
                    CurrentAction = "Drop-NonGrenade";
                    return;
                }
            }

            // PRIORITY 3: Rush & pick up any dropped ground Grenade!
            WeaponEntity groundGrenade = FindGroundGrenade(iter, myPos);
            if (groundGrenade != null)
            {
                float d = Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(groundGrenade.Position.x, groundGrenade.Position.z));
                if (d <= 0.75f)
                {
                    input.ClearMove();
                    if (_actionPulseTimer <= 0f)
                    {
                        input.Light();
                        _actionPulseTimer = 0.22f;
                        _grenadePickupLockTimer = 0.15f;
                    }
                    CurrentAction = "Pickup-Grenade!";
                    return;
                }

                nav.MoveToward(iter, me, groundGrenade.Position, dt, ref input, wantRun: true, arriveRadius: 0.45f);
                CurrentAction = "Rush-Grenade";
                return;
            }

            // PRIORITY 4: Knock the grenade out of the grenade-carrying thug's hands!
            EnemyNetworkEntity grenadeThug = FindGrenadeCarryingThug(iter, enemies, human);
            if (grenadeThug != null)
            {
                brain.AttackTarget(iter, aiCtrl, me, grenadeThug, dt, ref input, maxCombo: 2, useAerial: false, useSpecial: false, useRecruit: false, retreatAfterCombo: 0f, human: human);
                CurrentAction = "Hunt-GrenadeThug";
                return;
            }

            // PRIORITY 5: Thin regular thugs so the room stays clear for grenade throws!
            EnemyNetworkEntity regularThug = FindNearestMinion(iter, enemies, chopper, human, myPos, maxRange: 14f);
            if (regularThug != null)
            {
                brain.AttackTarget(iter, aiCtrl, me, regularThug, dt, ref input, maxCombo: 3, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0f, human: human);
                CurrentAction = "Clear-Thugs";
                return;
            }

            Vector3 center = new Vector3(chopper.Position.x, myPos.y, -2.5f);
            if (Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(center.x, center.z)) > 2.2f)
                nav.MoveToward(iter, me, center, dt, ref input, wantRun: false, arriveRadius: 1.5f);
            CurrentAction = "Wait-NextWave";
        }

        private static WeaponEntity FindGroundGrenade(SimulationIteration iter, Vector3 myPos)
        {
            iter.GetEntities(out IRestrictedList<WeaponEntity> weapons);
            if (weapons == null) return null;

            WeaponEntity best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < weapons.RestrictedCount; i++)
            {
                var w = weapons[i];
                if (w == null || w.WeaponName != "Grenade") continue;
                var sm = w.StateMachine;
                bool onGround = sm?.GetCurrentStateAs<WeaponEntity.WeaponGroundIdle>() != null
                    || sm?.GetCurrentStateAs<WeaponEntity.WeaponDrop>() != null
                    || sm?.GetCurrentStateAs<WeaponEntity.WeaponFallBounce>() != null;
                if (!onGround) continue;

                float d = (w.Position - myPos).sqrMagnitude;
                if (d < bestDist)
                {
                    bestDist = d;
                    best = w;
                }
            }
            return best;
        }

        private static EnemyNetworkEntity FindGrenadeCarryingThug(SimulationIteration iter, List<EnemyNetworkEntity> enemies, PlayerEntity human)
        {
            for (int i = 0; i < enemies.Count; i++)
            {
                var e = enemies[i];
                if (e is BossEntity || RCG2EntityUtil.IsGrabbedBy(iter, e, human)) continue;
                if (e.HeldWeapon(iter) is WeaponEntity we && we.WeaponName == "Grenade")
                    return e;
            }
            return null;
        }

        // =========================================================================
        // 9. THREE LAB REACTORS (FOOD / MAGIC / TECH) — BossOrbBreakableEntity
        // =========================================================================
        private void HandleLabReactor(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            BossOrbBreakableEntity orb,
            List<EnemyNetworkEntity> enemies,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            Vector3 myPos = me.Position;
            Vector3 orbPos = orb.Position;

            // Priority 1: Evade BossOrbAttackWave (fire lanes / poison waves / electric rings)
            iter.GetEntities(out IRestrictedList<BossOrbAttackWave> waves);
            if (waves != null)
            {
                for (int i = 0; i < waves.RestrictedCount; i++)
                {
                    var w = waves[i];
                    if (w == null || !w.ActiveAttack) continue;
                    Bounds b = w.AttackBounds;
                    if (b.size.sqrMagnitude > 0.01f)
                    {
                        b.Expand(0.85f);
                        if (b.Contains(myPos))
                        {
                            brain.EvadeAwayFrom(iter, me, b.center, 2.8f, dt, ref input, useDodgeZ: true);
                            CurrentAction = "Evade-OrbWave";
                            return;
                        }
                    }
                }
            }

            // Priority 2: Evade BossOrbBallAttack projectiles
            iter.GetEntities(out IRestrictedList<BossOrbBallAttack> balls);
            if (balls != null)
            {
                for (int i = 0; i < balls.RestrictedCount; i++)
                {
                    var ball = balls[i];
                    if (ball == null || !ball.ActiveAttack) continue;
                    Bounds b = ball.AttackBounds;
                    if (b.size.sqrMagnitude > 0.01f)
                    {
                        b.Expand(0.85f);
                        if (b.Contains(myPos))
                        {
                            brain.EvadeAwayFrom(iter, me, b.center, 2.6f, dt, ref input, useDodgeZ: true);
                            CurrentAction = "Evade-OrbBall";
                            return;
                        }
                    }
                }
            }

            // Priority 3: Back off briefly on Reactor peak telegraph pulse!
            float distOrb = Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(orbPos.x, orbPos.z));
            if (orb.m_telegraphStage >= 2 && distOrb < 2.25f)
            {
                brain.EvadeAwayFrom(iter, me, orbPos, 3.0f, dt, ref input, useDodgeZ: false);
                CurrentAction = "Retreat-PulseTelegraph";
                return;
            }

            // Priority 4: Peel enemies crowding right onto us!
            EnemyNetworkEntity closeMob = FindNearestMinion(iter, enemies, null, human, myPos, maxRange: 1.95f);
            if (closeMob != null && distOrb > 1.95f)
            {
                brain.AttackTarget(iter, aiCtrl, me, closeMob, dt, ref input, maxCombo: 3, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0f, human: human);
                CurrentAction = "Peel-LabMobs";
                return;
            }

            // Priority 5: Focus heavy DPS & AoE Specials directly onto the Reactor!
            Bounds defB = orb.DefenceBounds;
            Vector3 hitCenter = defB.size.sqrMagnitude > 0.01f ? defB.center : orbPos;
            float side = myPos.x >= hitCenter.x ? 1f : -1f;
            float standDist = Mathf.Max(1.05f, defB.extents.x + 0.55f);
            Vector3 attackSpot = new Vector3(hitCenter.x + side * standDist, myPos.y, hitCenter.z);

            float dx = hitCenter.x - myPos.x;
            float dz = hitCenter.z - myPos.z;
            if (Mathf.Abs(dx) <= standDist + 0.55f && Mathf.Abs(dz) <= 0.65f)
            {
                input.FaceDir(dx);
                if (brain.CallRecruitAssistIfReady(iter, aiCtrl, me, ref input))
                {
                    CurrentAction = "Assist-Reactor";
                    return;
                }
                if (_actionPulseTimer <= 0f)
                {
                    if (RCG2CompanionPlugin.UseSpecials.Value && me.SpecialPercent(iter) >= RCG2CompanionPlugin.SpecialMeterThreshold.Value)
                    {
                        input.Special();
                        _actionPulseTimer = 0.35f;
                    }
                    else
                    {
                        input.Light();
                        _actionPulseTimer = 0.16f;
                    }
                }
                CurrentAction = "DPS-Reactor!";
                return;
            }

            nav.MoveToward(iter, me, attackSpot, dt, ref input, wantRun: true, arriveRadius: 0.35f);
            CurrentAction = "Approach-Reactor";
        }

        // =========================================================================
        // 10. SABU (FINAL BOSS) — SAFETY PILLARS, BLACK HOLE, RAGING GRAB, CLONES
        // =========================================================================
        private void HandleSabu(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            SabuntityNetworked sabu,
            List<EnemyNetworkEntity> enemies,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            Vector3 myPos = me.Position;
            Vector3 sPos = sabu.Position;
            var sm = sabu.StateMachine;

            // PRIORITY 1: SABU KI BLAST — HIDE BEHIND STRONG KB_PillarEntity (!m_isWeakPillar)!
            bool kiBlastActive = sm?.GetCurrentStateAs<Sabu_KiBlastState>() != null
                || sm?.GetCurrentStateAs<Sabu_ActivateKiBlast>() != null
                || iter.GetFirst<SabuKiBlastEntity>() != null;

            if (kiBlastActive && sm?.GetCurrentStateAs<Sabu_KiBlastTired>() == null)
            {
                if (HideBehindSabuSafetyPillar(iter, me, sabu, nav, dt, ref input))
                    return;
            }

            // PRIORITY 2: HUGE PUNISH WINDOWS (Sabu_KiBlastTired / Sabu_RagingMiss / Sabu_KiTaunt / Groggy)!
            if (IsBossSpecialPunishable(sabu) || RCG2EntityUtil.IsEnemyGroggy(sabu))
            {
                brain.AttackTarget(iter, aiCtrl, me, sabu, dt, ref input, maxCombo: 4, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0f, human: human);
                CurrentAction = "BURST-SabuVulnerable!";
                return;
            }

            // PRIORITY 3: BLACK HOLE VORTEX (Sabu_BlackholeIntro / Active + SabuBlackholeHazard)!
            if (sm?.GetCurrentStateAs<Sabu_BlackholeIntro>() != null
                || sm?.GetCurrentStateAs<Sabu_BlackholeActive>() != null
                || sm?.GetCurrentStateAs<Sabu_ActivateBlackhole>() != null)
            {
                iter.GetEntities(out IRestrictedList<SabuBlackholeHazard> debris);
                if (debris != null)
                {
                    for (int i = 0; i < debris.RestrictedCount; i++)
                    {
                        var d = debris[i];
                        if (d != null && d.ActiveAttack && Vector3.Distance(myPos, d.Position) < 2.05f)
                        {
                            brain.EvadeAwayFrom(iter, me, d.Position, 2.8f, dt, ref input, useDodgeZ: true);
                            CurrentAction = "Dodge-VortexDebris";
                            return;
                        }
                    }
                }
                brain.EvadeAwayFrom(iter, me, sPos, 5.2f, dt, ref input, useDodgeZ: false);
                CurrentAction = "Escape-BlackHole";
                return;
            }

            // PRIORITY 4: RAGING GRAB / DIVE PUNCH / RED TELEPORT / SPECIAL TELEGRAPHS!
            bool highThreat = sm?.GetCurrentStateAs<Sabu_RagingActivate>() != null
                || sm?.GetCurrentStateAs<Sabu_RagingAdvance>() != null
                || sm?.GetCurrentStateAs<Sabu_JumpToRaging>() != null
                || sm?.GetCurrentStateAs<Sabu_DivePunch>() != null
                || sm?.GetCurrentStateAs<Sabu_BKPrep>() != null
                || sm?.GetCurrentStateAs<Sabu_BKDash>() != null
                || sm?.GetCurrentStateAs<Sabu_BKAttack>() != null
                || sm?.GetCurrentStateAs<Sabu_SpecialAttack>() != null;

            if (highThreat)
            {
                brain.EvadeAwayFrom(iter, me, sPos, 3.85f, dt, ref input, useDodgeZ: true);
                CurrentAction = "Evade-SabuRedAttack!";
                return;
            }

            // Rapid Pistol Sweeps (Sabu_GunState / Sabu_GunDownActivate / bullets) -> Z-sidestep off firing line!
            if (sm?.GetCurrentStateAs<Sabu_GunState>() != null
                || sm?.GetCurrentStateAs<Sabu_GunDownActivate>() != null
                || brain.DodgeIncomingBullets(iter, me, dt, ref input))
            {
                if (Mathf.Abs(myPos.z - sPos.z) < 1.35f)
                    brain.EvadeAwayFrom(iter, me, sPos, 3.2f, dt, ref input, useDodgeZ: true);
                else
                    brain.GuardOrParry(me, sPos.x, ref input, parryTap: false);
                CurrentAction = "Evade-SabuPistol";
                return;
            }

            // Avoid SabuDroneEntity lasers/shots
            iter.GetEntities(out IRestrictedList<SabuDroneEntity> drones);
            if (drones != null)
            {
                for (int i = 0; i < drones.RestrictedCount; i++)
                {
                    var dr = drones[i];
                    if (dr != null && dr.ActiveAttack && Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(dr.Position.x, dr.Position.z)) < 2.2f)
                    {
                        brain.EvadeAwayFrom(iter, me, dr.Position, 2.9f, dt, ref input, useDodgeZ: true);
                        CurrentAction = "Evade-SabuDrone";
                        return;
                    }
                }
            }

            // Sidestep crowding fake SabuCloneEntity decoys without wasting combos on them!
            for (int i = 0; i < enemies.Count; i++)
            {
                if (enemies[i] is SabuCloneEntity clone && Vector3.Distance(myPos, clone.Position) < 1.6f && clone.IsAboutToOrIsAttackingSomeone())
                {
                    brain.EvadeAwayFrom(iter, me, clone.Position, 2.4f, dt, ref input, useDodgeZ: true);
                    CurrentAction = "Sidestep-CloneDecoy";
                    return;
                }
            }

            if (ShouldSkipBossTarget(iter, sabu))
            {
                CurrentAction = "Wait-SabuPhase";
                return;
            }

            // PRIORITY 5: Disciplined 2-hit bursts + Guard Crush vs block on REAL Sabu!
            brain.AttackTarget(
                iter, aiCtrl, me, sabu, dt, ref input,
                maxCombo: 2,
                useAerial: false,
                useSpecial: true,
                useRecruit: true,
                retreatAfterCombo: 0.45f,
                human: human);
            CurrentAction = "Disciplined-Sabu";
        }

        private bool HideBehindSabuSafetyPillar(
            SimulationIteration iter,
            PlayerEntity me,
            SabuntityNetworked sabu,
            Navigator nav,
            float dt,
            ref InputBuilder input)
        {
            iter.GetEntities(out IRestrictedList<KB_PillarEntity> pillars);
            if (pillars == null || pillars.RestrictedCount == 0) return false;

            Vector3 myPos = me.Position;
            Vector3 sabuPos = sabu.Position;

            for (int i = 0; i < pillars.RestrictedCount; i++)
            {
                var p = pillars[i];
                if (p != null && p.ActiveAttack && Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(p.GroundPoint.x, p.GroundPoint.z)) < 1.25f)
                {
                    Vector3 sidestep = p.GroundPoint + new Vector3(myPos.x >= p.GroundPoint.x ? 1.75f : -1.75f, 0f, 0f);
                    nav.MoveToward(iter, me, sidestep, dt, ref input, wantRun: true, arriveRadius: 0.35f, allowPitJump: false, allowLadders: false);
                    CurrentAction = "Dodge-FallingPillar";
                    return true;
                }
            }

            KB_PillarEntity strongPillar = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < pillars.RestrictedCount; i++)
            {
                var p = pillars[i];
                if (p == null || !p.ActiveSelf || p.Data.m_isWeakPillar) continue;
                float d = Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(p.GroundPoint.x, p.GroundPoint.z));
                if (d < bestDist)
                {
                    bestDist = d;
                    strongPillar = p;
                }
            }

            if (strongPillar == null) return false;

            float awayDirX = strongPillar.GroundPoint.x >= sabuPos.x ? 1f : -1f;
            Vector3 shelter = new Vector3(strongPillar.GroundPoint.x + awayDirX * 1.05f, myPos.y, strongPillar.GroundPoint.z);

            if (Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(shelter.x, shelter.z)) > 0.42f)
            {
                nav.MoveToward(iter, me, shelter, dt, ref input, wantRun: true, arriveRadius: 0.30f, allowPitJump: false, allowLadders: false);
                CurrentAction = "Run-SafetyPillar!";
            }
            else
            {
                input.FaceDir(sabuPos.x - myPos.x);
                input.BlockHold();
                CurrentAction = "Cover-SafetyPillar";
            }
            return true;
        }

        // =========================================================================
        // GENERIC BOSS FALLBACK & ENTITY SCANNERS
        // =========================================================================
        private void HandleGenericBoss(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            BossEntity boss,
            Navigator nav,
            CompanionBrain brain,
            float dt,
            ref InputBuilder input)
        {
            if (brain.DodgeIncomingBullets(iter, me, dt, ref input))
            {
                CurrentAction = "Dodge-Bullet";
                return;
            }
            brain.AttackTarget(iter, aiCtrl, me, boss, dt, ref input, maxCombo: 3, useAerial: false, useSpecial: true, useRecruit: true, retreatAfterCombo: 0.25f, human: human);
            CurrentAction = "Focus-Boss";
        }

        private static BossEntity FindActiveBoss(SimulationIteration iter, List<EnemyNetworkEntity> enemies)
        {
            for (int i = 0; i < enemies.Count; i++)
            {
                if (enemies[i] is BossEntity b && b.GetStamina(iter) > 0f && b.StateMachine?.GetCurrentStateAs<BossPassiveIdle_Loop>() == null)
                    return b;
            }

            iter.GetEntities(out IRestrictedList<BossEntity> bosses);
            if (bosses != null)
            {
                for (int i = 0; i < bosses.RestrictedCount; i++)
                {
                    var b = bosses[i];
                    if (b == null || b.IsDying || b.GetStamina(iter) <= 0f) continue;
                    if (b.StateMachine?.GetCurrentStateAs<BossPassiveIdle_Loop>() != null) continue;
                    if (b.StateMachine?.GetCurrentStateAs<BossDeath_Base>() != null) continue;
                    return b;
                }
            }
            return null;
        }

        private static BossOrbBreakableEntity FindActiveLabReactor(SimulationIteration iter)
        {
            iter.GetEntities(out IRestrictedList<BossOrbBreakableEntity> orbs);
            if (orbs == null) return null;
            for (int i = 0; i < orbs.RestrictedCount; i++)
            {
                var o = orbs[i];
                if (o != null && o.m_health > 0f && o.ActiveDefence && o.GetBossUIState(iter) != UI_Game_BossBar.State.None)
                    return o;
            }
            return null;
        }

        private static EnemyNetworkEntity FindNearestMinion(
            SimulationIteration iter,
            List<EnemyNetworkEntity> enemies,
            BossEntity excludeBoss,
            PlayerEntity human,
            Vector3 myPos,
            float maxRange)
        {
            EnemyNetworkEntity best = null;
            float bestSq = maxRange * maxRange;
            for (int i = 0; i < enemies.Count; i++)
            {
                var e = enemies[i];
                if (e == null || e == excludeBoss || e is BossEntity || e is SabuCloneEntity) continue;
                if (RCG2EntityUtil.IsGrabbedBy(iter, e, human)) continue;
                float sq = (e.Position - myPos).sqrMagnitude;
                if (sq < bestSq)
                {
                    bestSq = sq;
                    best = e;
                }
            }
            return best;
        }
    }
}
