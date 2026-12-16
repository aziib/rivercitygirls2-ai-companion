using System.Collections.Generic;
using RCG;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.Rollback.Components.Bosses;
using RCG.Rollback.Systems;
using RCG.UI;
using Tools.BinaryRollback;
using UnityEngine;

namespace RCG2Companion
{
    /// <summary>
    /// Fluent builder for RCG2's deterministic rollback <see cref="InputMasks"/> struct
    /// plus shared entity inspection helpers.
    /// </summary>
    public struct InputBuilder
    {
        public int PressMask;
        public int HoldMask;
        public int DoublePressMask;
        public int DoublePressHoldMask;

        public void Press(PlayerInput btn)
        {
            int bit = 1 << (int)btn;
            PressMask |= bit;
            HoldMask |= bit;
        }

        public void Hold(PlayerInput btn)
        {
            HoldMask |= 1 << (int)btn;
        }

        public void DoublePress(PlayerInput btn)
        {
            int bit = 1 << (int)btn;
            DoublePressMask |= bit;
            DoublePressHoldMask |= bit;
            HoldMask |= bit;
        }

        public void DoubleHold(PlayerInput btn)
        {
            int bit = 1 << (int)btn;
            DoublePressHoldMask |= bit;
            HoldMask |= bit;
        }

        public void MoveX(float dirX, bool run = false)
        {
            if (Mathf.Abs(dirX) < 0.05f) return;
            PlayerInput btn = dirX < 0f ? PlayerInput.Left : PlayerInput.Right;
            if (run)
            {
                DoubleHold(btn);
                Press(PlayerInput.LeftStick);
            }
            else
            {
                Hold(btn);
            }
        }

        public void MoveZ(float dirZ)
        {
            if (Mathf.Abs(dirZ) < 0.05f) return;
            Hold(dirZ > 0f ? PlayerInput.Up : PlayerInput.Down);
        }

        public void Move(float dirX, float dirZ, bool run = false)
        {
            MoveX(dirX, run);
            MoveZ(dirZ);
        }

        public void ClearMove()
        {
            int moveBits = (1 << (int)PlayerInput.Left) | (1 << (int)PlayerInput.Right) |
                           (1 << (int)PlayerInput.Up) | (1 << (int)PlayerInput.Down) |
                           (1 << (int)PlayerInput.LeftStick);
            PressMask &= ~moveBits;
            HoldMask &= ~moveBits;
            DoublePressMask &= ~moveBits;
            DoublePressHoldMask &= ~moveBits;
        }

        public void FaceDir(float dx)
        {
            if (Mathf.Abs(dx) < 0.02f) return;
            Hold(dx < 0f ? PlayerInput.Left : PlayerInput.Right);
        }

        public void Jump(bool initialPress)
        {
            if (initialPress) Press(InputManager.Jump);
            else Hold(InputManager.Jump);
        }

        public void DodgeZ(int dirZ)
        {
            if (dirZ == 0) return;
            DoublePress(dirZ > 0 ? PlayerInput.Up : PlayerInput.Down);
        }

        public void Light() => Press(PlayerInput.X);

        /// <summary>
        /// Holds X WITHOUT setting PressMask!
        /// CRITICAL FOR DOORS: DoorEntityBase has RepeatInteractionOnHold = true.
        /// Holding X without PressMask fills the 0.5s door interaction bar continuously every frame
        /// WITHOUT triggering LookForAttackState (which only fires on DidPress(X) and would cancel
        /// CanInteractWith by entering PlayerEntityAttack!).
        /// </summary>
        public void HoldInteractOnly()
        {
            int bit = 1 << (int)PlayerInput.X;
            PressMask &= ~bit;
            HoldMask |= bit;
        }

        public void Heavy() => Press(PlayerInput.Y);
        public void Special() => Press(InputManager.Special);
        public void BlockHold() => Hold(PlayerInput.RBumper);
        public void ParryTap() => Press(PlayerInput.RBumper);
        public void Recruit1() => Press(PlayerInput.LBumper2);
        public void Recruit2() => Press(PlayerInput.RBumper2);

        public InputMasks Build()
        {
            return new InputMasks
            {
                PressMask = PressMask,
                HoldMask = HoldMask,
                DoublePressMask = DoublePressMask,
                DoublePressHoldMask = DoublePressHoldMask,
                ButtonUpMask = 0
            };
        }
    }

    public static class RCG2EntityUtil
    {
        public static Camera GetGameplayCamera()
        {
            var gpCam = CameraSystem.active?.CurrentCamera;
            if (gpCam != null && gpCam.Camera != null) return gpCam.Camera;
            return Camera.main;
        }

        public static bool IsCutsceneOrOverlayBlocking(SimulationIteration iter)
        {
            if (iter == null) return true;
            if (iter.GetFirst<LoadingScreenEntity>() != null) return true;
            if (iter.GetFirst<CinematicEntity>() != null) return true;
            if (iter.GetFirst<BossVSEntity>() != null) return true;
            if (iter.GetFirst<PauseGameplayEntity>() != null) return true;
            if (iter.GetFirst<GameOverUIEntity>() != null) return true;
            if (iter.GetFirst<GameOverIrisEntity>() != null) return true;
            return false;
        }

        /// <summary>
        /// Exact spherical-vs-AABB overlap test used by RCG2's InteractableDetectionSystem!
        /// </summary>
        public static bool BoxIntersectSphere(Bounds box, Vector3 sphereCenter, double sphereRadiusSqr)
        {
            float cx = Mathf.Max(box.min.x, Mathf.Min(sphereCenter.x, box.max.x));
            float cy = Mathf.Max(box.min.y, Mathf.Min(sphereCenter.y, box.max.y));
            float cz = Mathf.Max(box.min.z, Mathf.Min(sphereCenter.z, box.max.z));
            double dSq = (double)((cx - sphereCenter.x) * (cx - sphereCenter.x) +
                                  (cy - sphereCenter.y) * (cy - sphereCenter.y) +
                                  (cz - sphereCenter.z) * (cz - sphereCenter.z));
            return dSq < sphereRadiusSqr;
        }

        public static bool IsPlayerAlive(SimulationIteration iter, PlayerEntity p)
        {
            if (p == null || iter == null) return false;
            if (p.IsDying) return false;
            var sm = p.StateMachine;
            if (sm == null) return false;
            if (sm.GetCurrentStateAs<PlayerEntityDead>() != null) return false;
            if (sm.GetCurrentStateAs<PlayerEntityFadeout>() != null) return false;
            if (sm.GetCurrentStateAs<PlayerEntityDeathLie>() != null) return false;
            if (sm.GetCurrentStateAs<PlayerEntityDeathLie_Down>() != null) return false;
            if (sm.GetCurrentStateAs<PlayerEntityDeathLie_BeginDeath>() != null) return false;
            return p.GetStamina(iter) > 0f;
        }

        public static bool IsPlayerDownedRevivable(SimulationIteration iter, PlayerEntity p)
        {
            if (p == null || iter == null) return false;
            var sm = p.StateMachine;
            if (sm == null) return false;
            return sm.GetCurrentStateAs<PlayerEntityDeathLie_Down>() != null
                || sm.GetCurrentStateAs<PlayerEntityDeathLie_GetHit>() != null;
        }

        public static bool IsPlayerInAir(PlayerEntity p)
        {
            if (p == null) return false;
            return !p.IsGrounded || p.StateMachine.GetCurrentStateAs<PlayerEntityJump>() != null
                || p.StateMachine.GetCurrentStateAs<PlayerEntityFall>() != null
                || p.StateMachine.GetCurrentStateAs<PlayerEntityJumpAttack>() != null;
        }

        public static bool IsPlayerGrabbing(PlayerEntity p)
        {
            return p != null && p.StateMachine.GetCurrentStateAs<IMaster>() != null;
        }

        public static bool IsPlayerInMasterIdle(PlayerEntity p)
        {
            return p != null && p.StateMachine.GetCurrentStateAs<PlayerEntityMasterIdle>() != null;
        }

        public static bool IsPlayerGrabbedByEnemy(PlayerEntity p)
        {
            return p != null && p.StateMachine.GetCurrentStateAs<PlayerEntitySlaveIdle>() != null;
        }

        public static bool IsPlayerBusyOrStunned(PlayerEntity p)
        {
            if (p == null) return true;
            var sm = p.StateMachine;
            if (sm == null) return true;
            return p.IsDying || p.InKnockdown || p.IsLying || p.IsInDoor
                || sm.GetCurrentStateAs<PlayerEntityFallIntoPit>() != null
                || sm.GetCurrentStateAs<PlayerEntityGetHit>() != null
                || sm.GetCurrentStateAs<PlayerEntityGetHitBasic>() != null
                || sm.GetCurrentStateAs<PlayerEntityGroggy>() != null
                || sm.GetCurrentStateAs<PlayerEntityHeldhit>() != null
                || sm.GetCurrentStateAs<PlayerEntitySlaveThrow>() != null
                || sm.GetCurrentStateAs<PlayerEntityWallhit>() != null
                || sm.GetCurrentStateAs<PlayerEntityGetup>() != null
                || sm.GetCurrentStateAs<PlayerEntityResurrect>() != null
                || sm.GetCurrentStateAs<PlayerEntityClimbTopUp>() != null
                || sm.GetCurrentStateAs<PlayerEntityClimbTopDown>() != null;
        }

        public static bool IsEnemyTargetable(SimulationIteration iter, EnemyNetworkEntity e)
        {
            if (e == null || iter == null) return false;
            if (e.IsRecruit) return false;
            if ((e.Team(iter) & TeamType.PlayerTeam) != 0) return false;
            if (e.IsDying) return false;
            if (e.GetStamina(iter) <= 0f) return false;

            var sm = e.StateMachine;
            if (sm == null) return false;
            if (sm.GetCurrentStateAs<EnemyEntityHidden>() != null) return false;
            if (sm.GetCurrentStateAs<EnemyEntityPassiveIdle_Loop>() != null) return false;
            if (sm.GetCurrentStateAs<BossPassiveIdle_Loop>() != null) return false;
            if (sm.GetCurrentStateAs<BossDeath_Base>() != null) return false;
            if (sm.GetCurrentStateAs<EnemyEntityLie_DeadBlinkOut>() != null) return false;
            if (sm.GetCurrentStateAs<EnemyEntityLie_WaitDeathEvent>() != null) return false;
            if (sm.GetCurrentStateAs<EnemyEntityRecruit>() != null) return false;
            if (sm.GetCurrentStateAs<EnemyEntityRecruitJumpOffScreen>() != null) return false;
            if (sm.GetCurrentStateAs<EnemyEntitySpawnFromDoor_Wait>() != null) return false;
            if (sm.GetCurrentStateAs<EnemyEntityFallIntoPit>() != null) return false;
            return true;
        }

        public static bool IsEnemyDown(EnemyNetworkEntity e)
        {
            if (e == null) return false;
            if (BossTactics.IsBossSpecialPunishable(e)) return false;
            return e.IsLying || e.InKnockdown
                || e.StateMachine.GetCurrentStateAs<EnemyEntityLie>() != null
                || e.StateMachine.GetCurrentStateAs<BossState_Lie>() != null
                || e.StateMachine.GetCurrentStateAs<EnemyEntityGetup>() != null
                || e.StateMachine.GetCurrentStateAs<EnemyEntityKnockdownBounce>() != null
                || e.StateMachine.GetCurrentStateAs<EnemyEntityBlownback>() != null
                || e.StateMachine.GetCurrentStateAs<EnemyEntityGroundhit>() != null
                || e.StateMachine.GetCurrentStateAs<EnemyEntityWallhit>() != null;
        }

        public static bool IsEnemyBlocking(EnemyNetworkEntity e)
        {
            if (e == null) return false;
            return e.StateMachine.GetCurrentStateAs<EnemyEntityBlockBase>() != null
                || e.StateMachine.GetCurrentStateAs<BossState_BlockIdle>() != null;
        }

        public static bool IsEnemyGroggy(EnemyNetworkEntity e)
        {
            return e != null && e.StateMachine.GetCurrentStateAs<EnemyEntityGroggy>() != null;
        }

        public static bool IsEnemyBegging(SimulationIteration iter, EnemyNetworkEntity e)
        {
            if (e == null || iter == null || !e.CanBeRecruited()) return false;
            if (e.StateMachine.GetCurrentStateAs<EnemyEntityBegging>() != null
                || e.StateMachine.GetCurrentStateAs<EnemyEntityBeggingEnd>() != null)
                return true;

            iter.GetEntities(out IRestrictedList<BeggingIconEntity> begs);
            if (begs != null)
            {
                for (int i = 0; i < begs.RestrictedCount; i++)
                {
                    if (begs[i] != null && begs[i].m_enemy(iter) == e)
                        return true;
                }
            }
            return false;
        }

        public static bool IsGrabbedBy(SimulationIteration iter, EnemyNetworkEntity e, PlayerEntity holder)
        {
            if (e == null || holder == null || iter == null) return false;
            var slave = e.AsSlave;
            if (slave != null && slave.Master(iter) == holder) return true;
            if (holder.m_baseData.OtherGrabbed(iter) == e) return true;
            if (holder.m_baseData.SubGrabbed(iter) == e) return true;
            return false;
        }

        public static bool WouldHitHumanGrabbedEnemy(SimulationIteration iter, PlayerEntity me, PlayerEntity human)
        {
            if (iter == null || me == null || human == null || me == human) return false;
            if (!IsPlayerGrabbing(human)) return false;

            var grabbed = human.m_baseData.OtherGrabbed(iter) as CombatEntity;
            if (grabbed == null)
            {
                var master = human.StateMachine.GetCurrentStateAs<IMaster>();
                grabbed = master?.Slave(iter) as CombatEntity;
            }
            if (grabbed == null) return false;

            Vector3 my = me.Position;
            Vector3 sp = grabbed.Position;
            float dx = sp.x - my.x;
            float dz = Mathf.Abs(sp.z - my.z);
            int myFacingSign = me.FacingLeft ? -1 : 1;
            int dirSign = dx >= 0f ? 1 : -1;
            return dz <= 0.60f && Mathf.Abs(dx) <= 1.70f && dirSign == myFacingSign;
        }

        public static string GetCharacterDisplayName(PlayerEntity p)
        {
            if (p == null) return "Partner";
            string raw = p.PlayerCharacter.ToString();
            return string.IsNullOrEmpty(raw) || raw == "Count" ? "Partner" : raw.ToUpperInvariant();
        }

        public static void FindLocalControllers(
            SimulationIteration iter,
            int humanLocalSlot,
            int aiLocalSlot,
            out PlayerControllerEntity humanCtrl,
            out PlayerControllerEntity aiCtrl,
            out PlayerEntity humanPlayer,
            out PlayerEntity aiPlayer)
        {
            humanCtrl = null;
            aiCtrl = null;
            humanPlayer = null;
            aiPlayer = null;

            if (iter == null) return;
            iter.GetEntities(out IRestrictedList<PlayerControllerEntity> ctrls);
            if (ctrls == null) return;

            for (int i = 0; i < ctrls.RestrictedCount; i++)
            {
                var c = ctrls[i];
                if (c == null || !c.IsLocalPlayer(iter)) continue;
                int lid = c.m_playerData.m_localPlayerID;
                if (lid == humanLocalSlot)
                {
                    humanCtrl = c;
                    humanPlayer = c.Player(iter) as PlayerEntity;
                }
                else if (lid == aiLocalSlot)
                {
                    aiCtrl = c;
                    aiPlayer = c.Player(iter) as PlayerEntity;
                }
            }
        }
    }
}
