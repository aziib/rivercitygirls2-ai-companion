using System.Collections.Generic;
using RCG;
using RCG.ResourceMaps;
using RCG.Rollback;
using RCG.Rollback.Components;
using RCG.Rollback.Components.Bosses;
using RCG.Rollback.Components.Bosses.Tsuiko;
using RCG.UI;
using Tools.BinaryRollback;
using TwoP5;
using UnityEngine;

namespace RCG2Companion
{
    /// <summary>
    /// Core RCG2 AI Companion Brain — ported with 100% feature parity from RCG1 CompanionBrain:
    /// - Lobby auto-confirm drop-in
    /// - Enemy grab escape (PlayerEntitySlaveIdle mash)
    /// - Map exit / Shop door following (HoldInteractOnly without air-punch cancellation + exact BoxIntersectSphere
    ///   alignment + simulation-side DoorEntry safety fallback)
    /// - Reviving downed human ally (stomp revive)
    /// - Boss priority tactics (prioritizing defeating the boss over following Player 1)
    /// - Zero-twitch 2-phase front-grab mercy recruiting (LoopAround -> WalkIn with run=false) into Slots 1 & 2
    /// - Dual Recruit Support Assists (LBumper2 / RBumper2) with toast notifications
    /// - Intentional groggy grabs + domino throws toward standing enemies
    /// - Pincer flanking (ChooseSide), Guarding downed enemies with hysteresis, and WouldHitHumanGrabbedEnemy
    ///   spatial protection so the AI NEVER hits an enemy grabbed by the human player
    /// - On-screen camera viewport enemy filtering so off-screen street mobs don't block close following
    /// </summary>
    public class CompanionBrain
    {
        private enum RecruitApproachPhase { LoopAround, WalkIn }

        public readonly Navigator Nav = new Navigator();
        public readonly CompanionItems Items = new CompanionItems();
        public readonly BossTactics Bosses = new BossTactics();

        private readonly List<EnemyNetworkEntity> _enemies = new List<EnemyNetworkEntity>(32);
        private static readonly System.Random Rng = new System.Random();

        // Combat & cooldown timers
        private float _lobbyConfirmTimer;
        private float _attackPulseTimer;
        private int _comboStep;
        private float _comboResetTimer;
        private float _retreatTimer;
        private float _specialCooldown;
        private float _recruitCooldown;
        private float _dodgeCooldown;
        private float _blockHoldTimer;
        private float _nextBlockRollTimer;
        private float _parryCooldown;
        private float _grabHoldTimer;
        private int _grabPummels;
        private float _weaponThrowCooldown;
        private float _dashAttackCooldown;
        private bool _escapePulse;

        // Target & pincer flanking state
        private uint _targetNetId;
        private int _targetSide = 1;
        private float _retargetTimer;
        private uint _grabDecisionNetId;
        private bool _wantGrabTarget;

        // Guarding downed enemies state (with hysteresis!)
        private uint _guardTargetNetId;
        private int _guardSide = 1;
        private bool _guardMoving;

        // 2-phase zero-twitch front-grab mercy recruiting state
        private uint _mercyTargetNetId;
        private RecruitApproachPhase _mercyPhase = RecruitApproachPhase.LoopAround;
        private int _mercyZDir = 1;
        private float _lastRecruitToastTimer;

        // Door exit tracking
        private uint _trackedDoorNetId;
        private Vector3 _humanDoorEntryPos;
        private bool _hasHumanDoorEntryPos;
        private float _doorHoldElapsed;

        // Follow-vs-combat hysteresis
        private bool _regrouping;
        private bool _following;
        private int _followZSide = 1;

        public string CurrentState { get; private set; } = "Idle";
        public string ActiveBoss => Bosses.ActiveBossName;

        /// <summary>
        /// Exposed for deterministic simulation-side fallback inside PlayerControllerEntity.EvaluateInput Postfix
        /// when the human has already entered a door and the AI has been holding interact at the door > 1.0s.
        /// </summary>
        public uint ActiveExitDoorNetId => _trackedDoorNetId;
        public float ActiveExitDoorHoldTime => _doorHoldElapsed;

        private static float Rand01 => (float)Rng.NextDouble();

        public void Reset()
        {
            Nav.Reset();
            Items.Reset();
            Bosses.Reset();
            _lobbyConfirmTimer = 0f;
            _attackPulseTimer = 0f;
            _comboStep = 0;
            _comboResetTimer = 0f;
            _retreatTimer = 0f;
            _specialCooldown = 0f;
            _recruitCooldown = 0f;
            _dodgeCooldown = 0f;
            _blockHoldTimer = 0f;
            _nextBlockRollTimer = 0f;
            _parryCooldown = 0f;
            _grabHoldTimer = 0f;
            _grabPummels = 0;
            _weaponThrowCooldown = 0f;
            _dashAttackCooldown = 0f;
            _targetNetId = 0u;
            _retargetTimer = 0f;
            _grabDecisionNetId = 0u;
            _wantGrabTarget = false;
            _guardTargetNetId = 0u;
            _guardMoving = false;
            _mercyTargetNetId = 0u;
            _mercyPhase = RecruitApproachPhase.LoopAround;
            _lastRecruitToastTimer = 0f;
            _trackedDoorNetId = 0u;
            _hasHumanDoorEntryPos = false;
            _doorHoldElapsed = 0f;
            _regrouping = false;
            _following = false;
            CurrentState = "Reset";
        }

        public InputMasks Tick(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerControllerEntity humanCtrl,
            PlayerEntity aiPlayer,
            PlayerEntity humanPlayer,
            float dt)
        {
            var input = new InputBuilder();
            if (iter == null || aiCtrl == null)
            {
                CurrentState = "NoController";
                return input.Build();
            }

            // Tick timers
            if (_lobbyConfirmTimer > 0f) _lobbyConfirmTimer -= dt;
            if (_attackPulseTimer > 0f) _attackPulseTimer -= dt;
            if (_comboResetTimer > 0f) { _comboResetTimer -= dt; if (_comboResetTimer <= 0f) _comboStep = 0; }
            if (_retreatTimer > 0f) _retreatTimer -= dt;
            if (_specialCooldown > 0f) _specialCooldown -= dt;
            if (_recruitCooldown > 0f) _recruitCooldown -= dt;
            if (_dodgeCooldown > 0f) _dodgeCooldown -= dt;
            if (_blockHoldTimer > 0f) _blockHoldTimer -= dt;
            if (_nextBlockRollTimer > 0f) _nextBlockRollTimer -= dt;
            if (_parryCooldown > 0f) _parryCooldown -= dt;
            if (_weaponThrowCooldown > 0f) _weaponThrowCooldown -= dt;
            if (_dashAttackCooldown > 0f) _dashAttackCooldown -= dt;
            if (_retargetTimer > 0f) _retargetTimer -= dt;
            if (_lastRecruitToastTimer > 0f) _lastRecruitToastTimer -= dt;

            // 1. LobbyEntity -> auto-confirm to spawn partner character into the game!
            if (aiCtrl.Player(iter) is LobbyEntity)
            {
                CurrentState = "Lobby-Join";
                if (_lobbyConfirmTimer <= 0f)
                {
                    input.Press(InputManager.Confirm);
                    _lobbyConfirmTimer = 0.40f;
                }
                return input.Build();
            }

            if (aiPlayer == null || !RCG2EntityUtil.IsPlayerAlive(iter, aiPlayer))
            {
                _doorHoldElapsed = 0f;
                CurrentState = "Dead/Waiting";
                return input.Build();
            }

            // Track leader ladder state every tick!
            Nav.UpdateLeaderLadder(humanPlayer);

            // Notify Navigator if we fell into a pit so momentum-jump retry logic increments
            if (aiPlayer.StateMachine.GetCurrentStateAs<PlayerEntityFallIntoPit>() != null)
            {
                Nav.NotifyFellIntoPit();
                CurrentState = "FallIntoPit";
                return input.Build();
            }

            // Skip while in phone/shop/dialog/minigame UI or already inside a door
            if (aiCtrl.MenuType != UIMenu.None || aiPlayer.IsInDoor)
            {
                _doorHoldElapsed = 0f;
                CurrentState = aiPlayer.IsInDoor ? "InDoor" : "InMenu";
                return input.Build();
            }

            // Maintain jump button hold & navigator timers
            Nav.MaintainTimers(aiPlayer, dt, ref input);

            // Active ladder climb: finish climbing smoothly without combat/jump knocking us off!
            if (aiPlayer.IsClimbing)
            {
                Vector3 climbGoal = (_trackedDoorNetId != 0 && _hasHumanDoorEntryPos)
                    ? _humanDoorEntryPos
                    : (humanPlayer != null
                        ? (Nav.HasLeaderOnLadder ? Nav.GetLeaderLadderFollowGoal(humanPlayer) : humanPlayer.Position)
                        : aiPlayer.Position);
                Nav.TickActiveClimb(aiPlayer, climbGoal, ref input);
                CurrentState = Nav.Status;
                return input.Build();
            }

            // Critical-HP auto-heal
            Items.TryAutoHeal(iter, aiCtrl, aiPlayer, dt, Bosses.RecommendedHealThreshold);

            // 2. Grabbed by an enemy (PlayerEntitySlaveIdle) -> mash Left/Right + Light to break free!
            if (RCG2EntityUtil.IsPlayerGrabbedByEnemy(aiPlayer))
            {
                Nav.CancelMomentumJump();
                _escapePulse = !_escapePulse;
                input.MoveX(_escapePulse ? 1f : -1f, run: false);
                if (_escapePulse) input.Light();
                CurrentState = "Escape-Grab";
                return input.Build();
            }

            if (RCG2EntityUtil.IsPlayerBusyOrStunned(aiPlayer))
            {
                CurrentState = "Recovering";
                return input.Build();
            }

            // Gather on-screen enemies (plus any active boss in the room)
            GatherOnScreenEnemies(iter, aiPlayer, humanPlayer);

            // 3. MAP EXIT / SHOP DOOR FOLLOWING (CHECKED BEFORE MASTER GRAB & BOSS TACTICS!):
            //    If Player 1 enters a map exit or shop door, drop everything (even break a grab!) and leave together!
            if (RCG2CompanionPlugin.FollowMapExit.Value && humanPlayer != null
                && TryFollowHumanThroughDoor(iter, aiPlayer, humanPlayer, dt, ref input))
            {
                return input.Build();
            }
            _trackedDoorNetId = 0u;
            _hasHumanDoorEntryPos = false;
            _doorHoldElapsed = 0f;

            // 4. Holding an enemy in PlayerEntityMasterIdle:
            //    - ALWAYS accept mercy & recruit if begging!
            //    - Otherwise pummel 2-3 knees + domino throw!
            if (RCG2EntityUtil.IsPlayerInMasterIdle(aiPlayer))
            {
                Nav.CancelMomentumJump();
                HandleMasterGrab(iter, aiCtrl, aiPlayer, humanPlayer, dt, ref input);
                return input.Build();
            }
            else
            {
                _grabHoldTimer = 0f;
                _grabPummels = 0;
            }

            // 5. Revive downed human ally (stomp with X!)
            if (RCG2CompanionPlugin.RevivePlayer.Value && humanPlayer != null
                && RCG2EntityUtil.IsPlayerDownedRevivable(iter, humanPlayer))
            {
                if (!DodgeIncomingBullets(iter, aiPlayer, dt, ref input))
                {
                    float dx = humanPlayer.Position.x - aiPlayer.Position.x;
                    float dz = humanPlayer.Position.z - aiPlayer.Position.z;
                    if (Mathf.Abs(dx) <= 0.45f && Mathf.Abs(dz) <= 0.24f)
                    {
                        input.ClearMove();
                        if (_attackPulseTimer <= 0f)
                        {
                            input.Light();
                            _attackPulseTimer = 0.30f;
                        }
                        CurrentState = "Revive-Human";
                    }
                    else
                    {
                        Nav.MoveToward(iter, aiPlayer, humanPlayer.Position, dt, ref input, wantRun: true, arriveRadius: 0.32f);
                        CurrentState = "Approach-Revive";
                    }
                }
                return input.Build();
            }

            // 6. BOSS TACTICS PRIORITY:
            //    Prioritizes defeating the boss and running custom boss patterns over following Player 1!
            if (RCG2CompanionPlugin.PreferBossFocus.Value
                && Bosses.TryRunBossTactics(iter, aiCtrl, aiPlayer, humanPlayer, _enemies, Nav, this, dt, ref input))
            {
                CurrentState = $"Boss:{Bosses.ActiveBossName}({Bosses.CurrentAction})";
                return input.Build();
            }

            // Maintain active block hold briefly if triggered
            if (_blockHoldTimer > 0f && aiPlayer.IsGrounded)
            {
                input.BlockHold();
                CurrentState = "Blocking";
                return input.Build();
            }

            // 7. Bullet / projectile self-defense
            if (DodgeIncomingBullets(iter, aiPlayer, dt, ref input))
            {
                CurrentState = "Dodge-Bullet";
                return input.Build();
            }

            // 8. Regroup / Follow-vs-Combat Hysteresis (exact RCG1 tuning!):
            //    - Only follow closely when NO enemies are in sight (_enemies.Count == 0).
            //    - While enemies ARE in sight, only peel off to catch up when human gets noticeably far or climbs a ladder!
            bool hasEnemiesInSight = _enemies.Count > 0;
            float catchupStart = Mathf.Max(RCG2CompanionPlugin.ReturnDistance.Value + 2.0f, 7.0f);
            float catchupStop = Mathf.Max(2.8f, catchupStart * 0.55f);
            float effectiveLeash = Mathf.Min(RCG2CompanionPlugin.LeashDistance.Value, catchupStart - 1.2f);
            bool humanAlive = humanPlayer != null && RCG2EntityUtil.IsPlayerAlive(iter, humanPlayer);

            if (humanAlive)
            {
                Vector3 lp = humanPlayer.Position;
                Vector3 my = aiPlayer.Position;
                float sep = Mathf.Abs(lp.x - my.x) + 0.5f * Mathf.Abs(lp.z - my.z);

                if (!hasEnemiesInSight)
                {
                    _regrouping = false;
                }
                else
                {
                    bool diffFloor = Mathf.Abs(lp.y - my.y) > 2.2f && (humanPlayer.IsGrounded || Nav.HasLeaderOnLadder);
                    if (!_regrouping && (sep > catchupStart || Mathf.Abs(lp.x - my.x) > catchupStart - 0.5f || diffFloor))
                        _regrouping = true;
                    if (_regrouping && sep < catchupStop && Mathf.Abs(lp.y - my.y) < 1.2f && !Nav.HasLeaderOnLadder)
                        _regrouping = false;
                }

                if (_regrouping)
                {
                    _targetNetId = 0u;
                    _guardTargetNetId = 0u;
                    _comboStep = 0;
                    Vector3 regroupGoal = Nav.HasLeaderOnLadder ? Nav.GetLeaderLadderFollowGoal(humanPlayer) : lp;
                    Nav.MoveToward(iter, aiPlayer, regroupGoal, dt, ref input, wantRun: true, arriveRadius: 1.4f);
                    JumpUpToLeaderLedge(aiPlayer, humanPlayer, ref input);
                    CurrentState = "Regroup";
                    return input.Build();
                }
            }

            // 9. Close-range melee defense (block / parry / Z-dodge incoming enemy swings)
            if (TryDefendImmediateMelee(iter, aiPlayer, dt, ref input))
            {
                return input.Build();
            }

            // 10. MERCY RECRUITING: Accept mercy & front-grab begging enemies instead of finishing them!
            if (RCG2CompanionPlugin.RecruitBeggingEnemies.Value
                && TryRecruitBeggingEnemy(iter, aiCtrl, aiPlayer, humanPlayer, dt, ref input))
            {
                return input.Build();
            }
            _mercyTargetNetId = 0u;

            // 11. Target selection & Pincer Combat / Guarding Downed Enemies / Close Following
            EnemyNetworkEntity target = ResolveTarget(iter, aiPlayer, humanAlive ? humanPlayer : null, effectiveLeash);
            if (target != null)
            {
                _guardTargetNetId = 0u;
                if (aiPlayer.HeldWeapon(iter) != null)
                {
                    HandleHeldWeaponCombat(iter, aiPlayer, humanPlayer, target, dt, ref input);
                }
                else
                {
                    FightTarget(iter, aiCtrl, aiPlayer, humanAlive ? humanPlayer : null, target, dt, ref input);
                }
            }
            else if (hasEnemiesInSight)
            {
                // Enemies are still visible (knocked down or held by human):
                // Wait calmly guarding a downed enemy instead of running back and forth to Player 1!
                EnemyNetworkEntity downed = FindGuardableDownedEnemy(iter, aiPlayer, humanAlive ? humanPlayer : null, effectiveLeash);
                if (downed != null)
                {
                    GuardDownedEnemy(iter, aiPlayer, humanAlive ? humanPlayer : null, downed, dt, ref input);
                }
                else
                {
                    _guardTargetNetId = 0u;
                    HoldCombatReadyOrCatchUp(iter, aiPlayer, humanAlive ? humanPlayer : null, catchupStop, dt, ref input);
                }
            }
            else if (humanAlive)
            {
                _guardTargetNetId = 0u;
                FollowHumanClose(iter, aiPlayer, humanPlayer, dt, ref input);
                JumpUpToLeaderLedge(aiPlayer, humanPlayer, ref input);
            }
            else
            {
                CurrentState = "Standby";
            }

            return input.Build();
        }

        // ===================== PUBLIC COMBAT PRIMITIVES (SHARED WITH BOSS TACTICS) =====================

        public void AttackTarget(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            EnemyNetworkEntity target,
            float dt,
            ref InputBuilder input,
            int maxCombo = 4,
            bool useAerial = false,
            bool useSpecial = true,
            bool useRecruit = true,
            float retreatAfterCombo = 0f,
            float engageX = 1.35f,
            float engageZ = 0.34f,
            PlayerEntity human = null)
        {
            if (target == null) return;
            Vector3 myPos = me.Position;
            Vector3 tPos = target.Position;
            float dx = tPos.x - myPos.x;
            float dz = tPos.z - myPos.z;
            float absDx = Mathf.Abs(dx);
            float absDz = Mathf.Abs(dz);

            if (_retreatTimer > 0f)
            {
                EvadeAwayFrom(iter, me, tPos, 2.85f, dt, ref input, useDodgeZ: false);
                return;
            }

            if (RCG2EntityUtil.IsEnemyDown(target))
            {
                GuardDownedEnemy(iter, me, human, target, dt, ref input);
                return;
            }

            if (useRecruit && absDx < 5.5f && absDz < 2.2f)
            {
                if (CallRecruitAssistIfReady(iter, aiCtrl, me, ref input))
                    return;
            }

            bool inRange = absDx <= engageX && absDx >= 0.22f && absDz <= engageZ;
            if (!inRange)
            {
                int side = myPos.x >= tPos.x ? 1 : -1;
                Vector3 standPos = new Vector3(tPos.x + side * 0.95f, tPos.y, tPos.z);
                if (!Nav.IsPointSafe(iter, standPos, myPos.y) && Nav.IsPointSafe(iter, new Vector3(tPos.x - side * 0.95f, tPos.y, tPos.z), myPos.y))
                    standPos = new Vector3(tPos.x - side * 0.95f, tPos.y, tPos.z);

                Nav.MoveToward(iter, me, standPos, dt, ref input, wantRun: absDx > 3.1f, arriveRadius: 0.22f);

                if (useAerial && me.IsGrounded && absDx <= 2.25f && absDx >= 0.85f && absDz <= 0.55f)
                {
                    input.FaceDir(dx);
                    Nav.TriggerJump(ref input, 0.26f);
                }
                return;
            }

            // Face target before swinging
            int toTargetSign = dx >= 0f ? 1 : -1;
            int myFacingSign = me.FacingLeft ? -1 : 1;
            if (myFacingSign != toTargetSign)
            {
                input.FaceDir(dx);
                return;
            }

            // Spatial protection: NEVER swing if Player 1's grabbed enemy is right in front of our fist!
            if (human != null && RCG2EntityUtil.WouldHitHumanGrabbedEnemy(iter, me, human))
            {
                float safeZ = Nav.PickSafeSidestepZ(iter, myPos, myPos.z >= human.Position.z ? 1f : -1f);
                input.Move(0f, safeZ, run: false);
                return;
            }

            if (RCG2EntityUtil.IsPlayerInAir(me))
            {
                if (_attackPulseTimer <= 0f)
                {
                    if (_comboStep % 2 == 0) input.Light();
                    else input.Heavy();
                    _comboStep++;
                    _attackPulseTimer = 0.16f;
                }
                return;
            }

            if (useAerial && me.IsGrounded && _attackPulseTimer <= 0f && _comboStep == 0)
            {
                Nav.TriggerJump(ref input, 0.26f);
                _comboStep = 1;
                _comboResetTimer = 0.8f;
                _attackPulseTimer = 0.14f;
                return;
            }

            if (_attackPulseTimer > 0f) return;

            // Enemy is blocking? Break guard with Heavy / Guard Crush!
            if (RCG2EntityUtil.IsEnemyBlocking(target))
            {
                input.Heavy();
                _attackPulseTimer = 0.32f;
                _comboStep = 0;
                return;
            }

            // Special move (B)
            int nearby = CountNearbyStandingEnemies(iter, myPos, human, 2.5f);
            if (useSpecial && RCG2CompanionPlugin.UseSpecials.Value
                && _specialCooldown <= 0f
                && me.SpecialPercent(iter) >= RCG2CompanionPlugin.SpecialMeterThreshold.Value
                && (_comboStep >= 2 || target is BossEntity || nearby >= 2))
            {
                input.Special();
                _specialCooldown = target is BossEntity ? 2.6f : (3.5f + Rand01 * 1.5f);
                _attackPulseTimer = 0.36f;
                _comboStep = 0;
                if (retreatAfterCombo > 0f) _retreatTimer = retreatAfterCombo;
                return;
            }

            // Combo string: Light x (maxCombo-1) -> Heavy finisher!
            if (_comboStep < maxCombo - 1)
            {
                input.Light();
                _comboStep++;
                _comboResetTimer = 0.70f;
                _attackPulseTimer = RCG2CompanionPlugin.ComboInterval.Value + Rand01 * 0.04f;
            }
            else
            {
                input.Heavy();
                _comboStep = 0;
                _comboResetTimer = 0f;
                _attackPulseTimer = 0.35f;
                if (retreatAfterCombo > 0f)
                    _retreatTimer = retreatAfterCombo;
            }
        }

        public bool CallRecruitAssistIfReady(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            ref InputBuilder input)
        {
            if (!RCG2CompanionPlugin.UseRecruitSupport.Value) return false;
            if (_recruitCooldown > 0f || aiCtrl == null || me == null) return false;
            if (!me.IsGrounded || me.IsInDoor || RCG2EntityUtil.IsPlayerGrabbing(me)) return false;

            var pd = aiCtrl.m_playerData;
            bool slot1Ready = pd.m_recruit1Hash != 0 && pd.m_recruit1Health > 0 && pd.m_recruit1Cooldown <= 0f;
            bool slot2Ready = pd.m_recruit2Hash != 0 && pd.m_recruit2Health > 0 && pd.m_recruit2Cooldown <= 0f;

            if (!slot1Ready && !slot2Ready) return false;

            int usedHash;
            if (slot1Ready)
            {
                input.Recruit1();
                usedHash = pd.m_recruit1Hash;
            }
            else
            {
                input.Recruit2();
                usedHash = pd.m_recruit2Hash;
            }

            _recruitCooldown = 4.0f;
            string recruitName = LookupRecruitName(usedHash);
            string meName = RCG2EntityUtil.GetCharacterDisplayName(me);
            RCG2CompanionPlugin.LogInfo($"[AI] {meName} called recruited support: {recruitName}");
            RCG2CompanionPlugin.ShowToast($"{meName} called {recruitName}!");
            return true;
        }

        public void GuardOrParry(PlayerEntity me, float threatX, ref InputBuilder input, bool parryTap = false)
        {
            if (me == null) return;
            input.ClearMove();
            input.FaceDir(threatX - me.Position.x);
            if (parryTap && _parryCooldown <= 0f)
            {
                input.ParryTap();
                _parryCooldown = 0.30f;
                _blockHoldTimer = 0.15f;
            }
            else
            {
                input.BlockHold();
                _blockHoldTimer = 0.24f;
            }
        }

        public void EvadeAwayFrom(
            SimulationIteration iter,
            PlayerEntity me,
            Vector3 threatPos,
            float desiredDist,
            float dt,
            ref InputBuilder input,
            bool useDodgeZ = true)
        {
            Vector3 myPos = me.Position;
            float dx = myPos.x - threatPos.x;
            float dz = myPos.z - threatPos.z;
            float dist = Mathf.Sqrt(dx * dx + dz * dz);

            if (useDodgeZ && _dodgeCooldown <= 0f && me.IsGrounded && me.HeldWeapon(iter) == null && Mathf.Abs(dz) < 0.78f && dist < desiredDist)
            {
                float safeZ = Nav.PickSafeSidestepZ(iter, myPos, dz >= 0f ? 1f : -1f);
                if (Mathf.Abs(safeZ) > 0.5f)
                {
                    input.DodgeZ(safeZ > 0f ? 1 : -1);
                    _dodgeCooldown = 0.85f;
                    return;
                }
            }

            float safeX = Nav.PickSafeEvadeX(iter, myPos, threatPos.x);
            float safeZWalk = Mathf.Abs(dz) < 1.15f ? Nav.PickSafeSidestepZ(iter, myPos, dz >= 0f ? 1f : -1f) : 0f;
            bool runAway = dist < desiredDist * 0.78f && Mathf.Abs(safeX) > 0.5f;
            input.Move(safeX, safeZWalk, run: runAway);
        }

        public bool DodgeIncomingBullets(SimulationIteration iter, PlayerEntity me, float dt, ref InputBuilder input)
        {
            if (iter == null || me == null) return false;
            iter.GetEntities(out IRestrictedList<BulletEntity> bullets);
            if (bullets == null || bullets.RestrictedCount == 0) return false;

            Vector3 myPos = me.Position;
            for (int i = 0; i < bullets.RestrictedCount; i++)
            {
                var b = bullets[i];
                if (b == null || !b.ActiveAttack) continue;
                if ((b.Team(iter) & TeamType.PlayerTeam) != 0) continue;

                Vector3 bp = b.Position;
                Vector3 bv = b.Velocity;
                float dx = myPos.x - bp.x;
                float dz = myPos.z - bp.z;
                float distSq = dx * dx + dz * dz;
                bool headingToward = (bv.x * dx + bv.z * dz) > 0.1f;
                if (distSq > 14.0f || (!headingToward && distSq > 2.6f)) continue;

                if (bp.y < myPos.y + 0.70f && Mathf.Abs(bv.x) > 3.2f && Mathf.Abs(dz) < 0.90f && Mathf.Abs(dx) < 2.25f && me.IsGrounded)
                {
                    Nav.TriggerJump(ref input, 0.32f);
                    return true;
                }

                if (Mathf.Abs(dz) < 1.05f)
                {
                    EvadeAwayFrom(iter, me, bp, 2.5f, dt, ref input, useDodgeZ: true);
                    return true;
                }
            }
            return false;
        }

        // ===================== DOOR / AREA EXIT FOLLOWING (FIXED!) =====================

        private static bool IsTeamTransitionDoor(DoorEntityBase d)
        {
            // ONLY follow into real room/area exits, shops/dojos, and Tsuiko's Picsta retro stage doors!
            // NEVER interfere when Player 1 uses single-player HideoutCouch, BusStop, RecruitCloset, or StorageChest.
            return d is DoorEntity || d is ShopDoorEntity || d is TsuikoPicstaDoorEntity;
        }

        private bool TryFollowHumanThroughDoor(
            SimulationIteration iter,
            PlayerEntity me,
            PlayerEntity human,
            float dt,
            ref InputBuilder input)
        {
            DoorEntityBase targetDoor = null;
            bool humanAlreadyEntered = false;

            // 1. Check if human is already inside PlayerEntityEnterDoor (or Tsuiko_PlayerEnterDoor)!
            var enterDoorState = human.StateMachine.GetCurrentStateAs<PlayerEntityEnterDoor>();
            if (enterDoorState != null)
            {
                var d = enterDoorState.Door(iter);
                if (d != null && !d.Locked && IsTeamTransitionDoor(d))
                {
                    targetDoor = d;
                    humanAlreadyEntered = true;
                }
            }

            // 2. Also check ServerStateEntity.ActiveDoorHash while DoorCountdown >= 0f!
            if (targetDoor == null)
            {
                var sse = ServerStateEntity.Singleton(iter);
                if (sse != null && sse.m_serverData.DoorCountdown >= 0f && sse.m_serverData.ActiveDoorHash != 0)
                {
                    iter.GetEntities(out IRestrictedList<DoorEntityBase> allDoors);
                    if (allDoors != null)
                    {
                        for (int i = 0; i < allDoors.RestrictedCount; i++)
                        {
                            var d = allDoors[i];
                            if (d != null && d.NameHash == sse.m_serverData.ActiveDoorHash && !d.Locked && IsTeamTransitionDoor(d))
                            {
                                targetDoor = d;
                                humanAlreadyEntered = true;
                                break;
                            }
                        }
                    }
                }
            }

            // 3. Anticipation: human is actively holding X on a DoorEntity / ShopDoorEntity right now!
            if (targetDoor == null)
            {
                iter.GetEntities(out IRestrictedList<DoorEntityBase> doors);
                if (doors != null)
                {
                    for (int i = 0; i < doors.RestrictedCount; i++)
                    {
                        var d = doors[i];
                        if (d == null || !d.Enabled || d.Locked || !d.InteractionActive || !IsTeamTransitionDoor(d)) continue;
                        for (int k = 0; k < d.lockouts.Count; k++)
                        {
                            if (d.lockouts[k].ID == human.NetID && d.lockouts[k].percentFilled > 0.08f)
                            {
                                targetDoor = d;
                                humanAlreadyEntered = false;
                                break;
                            }
                        }
                        if (targetDoor != null) break;
                    }
                }
            }

            if (targetDoor == null) return false;

            // Latch the exact walkable ground spot where the human stood at the door!
            if (_trackedDoorNetId != targetDoor.NetID)
            {
                _trackedDoorNetId = targetDoor.NetID;
                _doorHoldElapsed = 0f;
                _hasHumanDoorEntryPos = false;
            }
            if (!human.IsInDoor || !_hasHumanDoorEntryPos)
            {
                // Clamp human's XZ slightly inside the door's ColliderBounds so it's guaranteed walkable AND inside DetectionBounds
                Bounds db = targetDoor.ColliderBounds;
                Vector3 hp = human.Position;
                float clampedX = Mathf.Clamp(hp.x, db.min.x + 0.10f, db.max.x - 0.10f);
                float clampedZ = Mathf.Clamp(hp.z, db.min.z - 0.35f, db.max.z + 0.20f);
                _humanDoorEntryPos = new Vector3(clampedX, hp.y, clampedZ);
                _hasHumanDoorEntryPos = true;
            }

            // If we are currently grabbing an enemy in PlayerEntityMasterIdle, press RBumper to drop them immediately!
            if (RCG2EntityUtil.IsPlayerInMasterIdle(me))
            {
                input.ParryTap(); // RBumper triggers BreakHold in PlayerEntityMasterIdle!
                CurrentState = "Door-ReleaseGrab";
                return true;
            }

            Vector3 goalPos = _hasHumanDoorEntryPos
                ? _humanDoorEntryPos
                : new Vector3(targetDoor.ColliderBounds.center.x, me.Position.y, targetDoor.ColliderBounds.min.z);

            // If human is still only holding X (hasn't entered yet), jog close to the door in anticipation
            if (!humanAlreadyEntered)
            {
                Nav.MoveToward(iter, me, goalPos, dt, ref input, wantRun: true, arriveRadius: 0.65f, allowDoorTriggers: true);
                CurrentState = "Exit-Anticipate";
                return true;
            }

            // Human HAS entered the door! Drop all combat state and enter the door!
            _targetNetId = 0u;
            _guardTargetNetId = 0u;
            _comboStep = 0;
            _blockHoldTimer = 0f;

            // Check exact InteractableDetectionSystem spherical overlap with door.DetectionBounds!
            Bounds detBounds = targetDoor.DetectionBounds.size.sqrMagnitude > 0.001f
                ? targetDoor.DetectionBounds
                : targetDoor.ColliderBounds;

            bool insideInteractSphere = RCG2EntityUtil.BoxIntersectSphere(detBounds, me.DetectionBounds.center, me.SphericalRadiusSqr * 0.90);
            bool deeplyCentered = RCG2EntityUtil.BoxIntersectSphere(detBounds, me.DetectionBounds.center, me.SphericalRadiusSqr * 0.45)
                                  || Vector2.Distance(new Vector2(me.Position.x, me.Position.z), new Vector2(goalPos.x, goalPos.z)) <= 0.32f;

            // Walk into the doorway until deeply centered (allowDoorTriggers: true so edge exits are never blocked by pit checks!)
            if (!deeplyCentered)
            {
                Nav.MoveToward(iter, me, goalPos, dt, ref input, wantRun: !insideInteractSphere, arriveRadius: 0.22f, allowDoorTriggers: true);
            }
            else
            {
                input.ClearMove();
            }

            // CRITICAL FIX: Hold X WITHOUT PressMask (HoldInteractOnly)!
            // Both PlayerEntityIdle and PlayerEntityWalk have CanInteractWith = InteractableMask.All,
            // and RepeatInteractionOnHold = true on DoorEntityBase fills percentFilled to 0.5s smoothly
            // WITHOUT triggering LookForAttackState (air punch)!
            if (insideInteractSphere || deeplyCentered)
            {
                input.HoldInteractOnly();
                _doorHoldElapsed += dt;
                CurrentState = "Enter-Door-Hold";
            }
            else
            {
                _doorHoldElapsed = 0f;
                CurrentState = "Follow-Door";
            }

            return true;
        }

        // ===================== COMBAT, GUARD, RECRUIT & FOLLOW SUBSYSTEMS =====================

        private void GatherOnScreenEnemies(SimulationIteration iter, PlayerEntity me, PlayerEntity human)
        {
            _enemies.Clear();
            iter.GetEntities(out IRestrictedList<EnemyNetworkEntity> list);
            if (list == null) return;

            Camera cam = RCG2EntityUtil.GetGameplayCamera();
            Vector3 anchor = human != null && RCG2EntityUtil.IsPlayerAlive(iter, human) ? human.Position : me.Position;

            for (int i = 0; i < list.RestrictedCount; i++)
            {
                var e = list[i];
                if (!RCG2EntityUtil.IsEnemyTargetable(iter, e)) continue;

                bool isBoss = e is BossEntity;
                if (!isBoss)
                {
                    if (Mathf.Abs(e.Position.x - anchor.x) > 12.5f && Mathf.Abs(e.Position.x - me.Position.x) > 10.5f)
                        continue;

                    if (cam != null)
                    {
                        Vector2 proj = Global.ProjectPos(e.Position + Vector3.up * 0.8f);
                        Vector3 vp = cam.WorldToViewportPoint(new Vector3(proj.x, proj.y, 0f));
                        if (vp.z <= 0f || vp.x < -0.04f || vp.x > 1.04f)
                            continue;
                    }
                }

                _enemies.Add(e);
            }
        }

        private EnemyNetworkEntity ResolveTarget(SimulationIteration iter, PlayerEntity me, PlayerEntity human, float leashX)
        {
            EnemyNetworkEntity current = _targetNetId != 0 ? iter.GetEntity<EnemyNetworkEntity>(_targetNetId) : null;
            if (current != null)
            {
                bool invalid = !_enemies.Contains(current)
                    || RCG2EntityUtil.IsEnemyDown(current)
                    || BossTactics.ShouldSkipBossTarget(iter, current)
                    || RCG2EntityUtil.IsGrabbedBy(iter, current, human)
                    || (RCG2CompanionPlugin.RecruitBeggingEnemies.Value && RCG2EntityUtil.IsEnemyBegging(iter, current))
                    || (human != null && !(current is BossEntity) && Mathf.Abs(current.Position.x - human.Position.x) > leashX);

                if (invalid)
                {
                    current = null;
                    _targetNetId = 0u;
                    _comboStep = 0;
                }
            }

            if (current == null || _retargetTimer <= 0f)
            {
                _retargetTimer = 0.30f;
                EnemyNetworkEntity best = PickBestTarget(iter, me, human, leashX, current);
                if (best != current)
                {
                    current = best;
                    _targetNetId = best?.NetID ?? 0u;
                    _comboStep = 0;
                    if (best != null)
                        _targetSide = ChooseFlankSide(iter, me, best, human);
                }
            }

            return current;
        }

        private EnemyNetworkEntity PickBestTarget(
            SimulationIteration iter,
            PlayerEntity me,
            PlayerEntity human,
            float leashX,
            EnemyNetworkEntity stickyCurrent)
        {
            EnemyNetworkEntity best = null;
            float bestScore = float.MaxValue;
            Vector3 my = me.Position;

            for (int i = 0; i < _enemies.Count; i++)
            {
                var e = _enemies[i];
                if (RCG2EntityUtil.IsEnemyDown(e)) continue;
                if (BossTactics.ShouldSkipBossTarget(iter, e)) continue;
                if (RCG2EntityUtil.IsGrabbedBy(iter, e, human)) continue;
                if (RCG2CompanionPlugin.RecruitBeggingEnemies.Value && RCG2EntityUtil.IsEnemyBegging(iter, e)) continue;
                if (human != null && !(e is BossEntity) && Mathf.Abs(e.Position.x - human.Position.x) > leashX) continue;

                Vector3 p = e.Position;
                float score = Mathf.Abs(p.x - my.x) + 2.0f * Mathf.Abs(p.z - my.z);
                bool attacking = e.IsAboutToOrIsAttackingSomeone();

                if (human != null)
                {
                    var eTarget = e.m_enemyData?.m_target(iter);
                    float dHuman = Mathf.Abs(p.x - human.Position.x) + 2.0f * Mathf.Abs(p.z - human.Position.z);
                    if (eTarget == human) score -= 1.5f;
                    if (eTarget == human && attacking) score -= 2.8f;
                    if (dHuman < 2.5f) score -= 0.9f;
                    // Spread out when multiple enemies exist so we don't crowd the exact mob P1 is already comboing
                    if (_enemies.Count > 1 && dHuman < 1.2f && !attacking) score += 1.2f;
                }

                if (attacking) score -= 1.2f;
                if (RCG2EntityUtil.IsEnemyGroggy(e)) score -= 1.4f;
                if (e is BossEntity) score -= 2.5f;
                if (e == stickyCurrent) score -= 1.2f;

                if (score < bestScore)
                {
                    bestScore = score;
                    best = e;
                }
            }
            return best;
        }

        private int ChooseFlankSide(SimulationIteration iter, PlayerEntity me, EnemyNetworkEntity target, PlayerEntity human)
        {
            Vector3 tp = target.Position;
            Vector3 my = me.Position;
            int side = my.x >= tp.x ? 1 : -1;

            // Pincer: flank opposite side of Player 1 when close!
            if (human != null && Mathf.Abs(human.Position.x - tp.x) < 2.1f && Mathf.Abs(human.Position.z - tp.z) < 1.0f)
            {
                int humanSide = human.Position.x >= tp.x ? 1 : -1;
                if (humanSide == side) side = -side;
            }

            if (!Nav.IsPointSafe(iter, new Vector3(tp.x + side * 0.95f, my.y, tp.z), my.y)
                && Nav.IsPointSafe(iter, new Vector3(tp.x - side * 0.95f, my.y, tp.z), my.y))
            {
                side = -side;
            }
            return side;
        }

        private void FightTarget(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            EnemyNetworkEntity target,
            float dt,
            ref InputBuilder input)
        {
            Vector3 my = me.Position;
            Vector3 tp = target.Position;
            float gapX = tp.x - my.x;
            float absGapX = Mathf.Abs(gapX);
            float dz = tp.z - my.z;

            // 1. Intentional groggy grab (65% chance on non-boss groggy enemies — walk in cleanly with run=false!)
            bool canGrabGroggy = RCG2EntityUtil.IsEnemyGroggy(target)
                && target.IsGrounded && !target.IsLying && target.CanBeGrabbed
                && !(target is BossEntity)
                && me.HeldWeapon(iter) == null
                && !RCG2EntityUtil.IsGrabbedBy(iter, target, human)
                && !RCG2EntityUtil.IsEnemyBegging(iter, target);

            if (canGrabGroggy)
            {
                if (_grabDecisionNetId != target.NetID)
                {
                    _grabDecisionNetId = target.NetID;
                    _wantGrabTarget = Rand01 < 0.65f;
                }
                if (_wantGrabTarget)
                {
                    // Must walk (run=false) when close because PlayerEntityWalk sets CanGrab = true!
                    Nav.MoveToward(iter, me, tp, dt, ref input, wantRun: absGapX >= 2.2f, arriveRadius: 0.12f);
                    CurrentState = "Grab-Groggy";
                    return;
                }
            }
            else if (_grabDecisionNetId == target.NetID)
            {
                _grabDecisionNetId = 0u;
                _wantGrabTarget = false;
            }

            // Adopt current side if target crossed over us
            int curSide = my.x >= tp.x ? 1 : -1;
            if (curSide != _targetSide && absGapX > 0.4f && absGapX < 2.0f)
            {
                if (Nav.IsPointSafe(iter, new Vector3(tp.x + curSide * 0.95f, my.y, tp.z), my.y))
                    _targetSide = curSide;
            }

            Vector3 desired = new Vector3(tp.x + _targetSide * 0.95f, tp.y, tp.z);
            if (!Nav.IsPointSafe(iter, desired, my.y))
            {
                Vector3 alt = new Vector3(tp.x - _targetSide * 0.95f, tp.y, tp.z);
                if (Nav.IsPointSafe(iter, alt, my.y))
                {
                    _targetSide = -_targetSide;
                    desired = alt;
                }
            }

            bool inX = absGapX <= 1.35f && absGapX >= 0.24f;
            bool inZ = Mathf.Abs(dz) <= 0.30f;

            if (!inX || !inZ)
            {
                bool runIn = absGapX > 3.1f;
                Nav.MoveToward(iter, me, desired, dt, ref input, wantRun: runIn, arriveRadius: 0.20f);

                // Dash attack when sprinting in on Z-line!
                int toTarget = gapX >= 0f ? 1 : -1;
                int myFacing = me.FacingLeft ? -1 : 1;
                if (me.StateMachine.GetCurrentStateAs<PlayerEntityRun>() != null
                    && inZ && absGapX < 2.5f && absGapX > 1.35f && myFacing == toTarget
                    && _dashAttackCooldown <= 0f && Nav.IsPointSafe(iter, tp, my.y)
                    && !RCG2EntityUtil.WouldHitHumanGrabbedEnemy(iter, me, human))
                {
                    _dashAttackCooldown = 2.4f;
                    if (Rand01 < 0.5f)
                    {
                        input.Light();
                        _attackPulseTimer = 0.40f;
                    }
                }
                CurrentState = "Approach-Enemy";
                return;
            }

            AttackTarget(iter, aiCtrl, me, target, dt, ref input, maxCombo: 4, human: human);
            CurrentState = "Fight";
        }

        private EnemyNetworkEntity FindGuardableDownedEnemy(SimulationIteration iter, PlayerEntity me, PlayerEntity human, float leashX)
        {
            if (_guardTargetNetId != 0)
            {
                var kept = iter.GetEntity<EnemyNetworkEntity>(_guardTargetNetId);
                if (kept != null && _enemies.Contains(kept) && RCG2EntityUtil.IsEnemyDown(kept)
                    && !RCG2EntityUtil.IsGrabbedBy(iter, kept, human)
                    && (human == null || Mathf.Abs(kept.Position.x - human.Position.x) <= leashX + 0.6f))
                {
                    return kept;
                }
            }

            EnemyNetworkEntity best = null;
            float bestD = float.MaxValue;
            Vector3 my = me.Position;
            for (int i = 0; i < _enemies.Count; i++)
            {
                var e = _enemies[i];
                if (!RCG2EntityUtil.IsEnemyDown(e) || RCG2EntityUtil.IsGrabbedBy(iter, e, human)) continue;
                if (human != null && Mathf.Abs(e.Position.x - human.Position.x) > leashX) continue;
                float d = Mathf.Abs(e.Position.x - my.x) + 2f * Mathf.Abs(e.Position.z - my.z);
                if (d < bestD) { bestD = d; best = e; }
            }
            return best;
        }

        private void GuardDownedEnemy(
            SimulationIteration iter,
            PlayerEntity me,
            PlayerEntity human,
            EnemyNetworkEntity downed,
            float dt,
            ref InputBuilder input)
        {
            Vector3 my = me.Position;
            Vector3 ep = downed.Position;

            if (_guardTargetNetId != downed.NetID)
            {
                _guardTargetNetId = downed.NetID;
                _guardSide = (human != null && Mathf.Abs(ep.x - human.Position.x) > 3.2f)
                    ? (human.Position.x >= ep.x ? 1 : -1)
                    : (my.x >= ep.x ? 1 : -1);

                Vector3 testSpot = new Vector3(ep.x + _guardSide * 1.55f, my.y, ep.z);
                if (!Nav.IsPointSafe(iter, testSpot, my.y)
                    && Nav.IsPointSafe(iter, new Vector3(ep.x - _guardSide * 1.55f, my.y, ep.z), my.y))
                {
                    _guardSide = -_guardSide;
                }
                _guardMoving = false;
            }

            Vector3 goal = new Vector3(ep.x + _guardSide * 1.55f, my.y, ep.z);
            float dx = goal.x - my.x;
            float dz = goal.z - my.z;

            if (!_guardMoving && (Mathf.Abs(dx) > 0.80f || Mathf.Abs(dz) > 0.40f)) _guardMoving = true;
            if (_guardMoving && Mathf.Abs(dx) < 0.22f && Mathf.Abs(dz) < 0.15f) _guardMoving = false;

            if (_guardMoving)
            {
                Nav.MoveToward(iter, me, goal, dt, ref input, wantRun: Mathf.Abs(dx) > 3.8f, arriveRadius: 0.20f);
            }
            else
            {
                int toEnemy = ep.x >= my.x ? 1 : -1;
                int myFacing = me.FacingLeft ? -1 : 1;
                if (myFacing != toEnemy) input.FaceDir(ep.x - my.x);
            }
            CurrentState = "Guard-Downed";
        }

        private void HoldCombatReadyOrCatchUp(
            SimulationIteration iter,
            PlayerEntity me,
            PlayerEntity human,
            float catchupRadius,
            float dt,
            ref InputBuilder input)
        {
            if (human == null)
            {
                _following = false;
                CurrentState = "Standby";
                return;
            }

            Vector3 lp = human.Position;
            Vector3 my = me.Position;
            float sep = Mathf.Abs(lp.x - my.x) + 0.5f * Mathf.Abs(lp.z - my.z);

            if (!_following && sep > catchupRadius + 0.8f) _following = true;
            if (_following && sep < Mathf.Max(2.2f, catchupRadius - 0.5f)) _following = false;

            if (_following)
            {
                int dir = lp.x >= my.x ? 1 : -1;
                Vector3 goal = new Vector3(lp.x - dir * 2.3f, lp.y, lp.z);
                if (!Nav.IsPointSafe(iter, goal, my.y)) goal = lp;
                Nav.MoveToward(iter, me, goal, dt, ref input, wantRun: sep > 4.2f, arriveRadius: 0.45f);
                CurrentState = "Combat-CatchUp";
                return;
            }

            CurrentState = "Combat-Ready";
        }

        private bool TryRecruitBeggingEnemy(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            float dt,
            ref InputBuilder input)
        {
            EnemyNetworkEntity begging = null;
            float bestD = float.MaxValue;
            Vector3 my = me.Position;

            for (int i = 0; i < _enemies.Count; i++)
            {
                var e = _enemies[i];
                if (!RCG2EntityUtil.IsEnemyBegging(iter, e)) continue;
                if (RCG2EntityUtil.IsGrabbedBy(iter, e, human)) continue;
                if (e.AsSlave != null) continue;
                if (human != null && Mathf.Abs(e.Position.x - human.Position.x) > RCG2CompanionPlugin.LeashDistance.Value) continue;

                float d = Mathf.Abs(e.Position.x - my.x) + 2f * Mathf.Abs(e.Position.z - my.z);
                if (d < bestD)
                {
                    bestD = d;
                    begging = e;
                }
            }

            if (begging == null) return false;

            // Drop weapon first so PlayerEntityWalk.OnEnter sets CanGrab = true!
            if (me.HeldWeapon(iter) != null)
            {
                if (_weaponThrowCooldown <= 0f)
                {
                    input.FaceDir(-(begging.Position.x - my.x));
                    input.Heavy();
                    _weaponThrowCooldown = 0.5f;
                }
                CurrentState = "Mercy-DropWeapon";
                return true;
            }

            ApproachBeggingFrontGrab(iter, me, begging, dt, ref input);
            CurrentState = "Mercy-Approach";
            return true;
        }

        /// <summary>
        /// Zero-twitch 2-phase front-grab approach ported directly from RCG1:
        /// Phase 1 (LoopAround): glide around to a safe staging spot in FRONT of the begging enemy.
        /// Phase 2 (WalkIn): align Z cleanly, then WALK steadily (run=false, required for CanGrab == true!)
        /// straight into the begging enemy's front without oscillating.
        /// </summary>
        private void ApproachBeggingFrontGrab(
            SimulationIteration iter,
            PlayerEntity me,
            EnemyNetworkEntity begging,
            float dt,
            ref InputBuilder input)
        {
            Vector3 my = me.Position;
            Vector3 bp = begging.Position;
            int frontSide = begging.FacingLeft ? -1 : 1; // +1 = faces right -> front is +X
            float signedX = (my.x - bp.x) * frontSide;   // > 0 means we are in front of them
            float dz = bp.z - my.z;
            float absDz = Mathf.Abs(dz);

            if (_mercyTargetNetId != begging.NetID)
            {
                _mercyTargetNetId = begging.NetID;
                _mercyZDir = my.z >= bp.z ? 1 : -1;
                Vector3 testBypass = new Vector3(bp.x + frontSide * 0.95f, bp.y, bp.z + _mercyZDir * 0.55f);
                if (!Nav.IsPointSafe(iter, testBypass, my.y))
                {
                    Vector3 altBypass = new Vector3(bp.x + frontSide * 0.95f, bp.y, bp.z - _mercyZDir * 0.55f);
                    if (Nav.IsPointSafe(iter, altBypass, my.y))
                        _mercyZDir = -_mercyZDir;
                }
                _mercyPhase = signedX >= 0.45f ? RecruitApproachPhase.WalkIn : RecruitApproachPhase.LoopAround;
            }

            if (_mercyPhase == RecruitApproachPhase.LoopAround)
            {
                if (signedX >= 0.65f || (signedX >= 0.35f && me.IsCollidingWithWall))
                    _mercyPhase = RecruitApproachPhase.WalkIn;
            }
            else if (signedX < -0.15f)
            {
                _mercyPhase = RecruitApproachPhase.LoopAround;
            }

            if (_mercyPhase == RecruitApproachPhase.LoopAround)
            {
                Vector3 aroundGoal = new Vector3(bp.x + frontSide * 0.95f, bp.y, bp.z + _mercyZDir * 0.55f);
                if (!Nav.IsPointSafe(iter, aroundGoal, my.y))
                    aroundGoal = new Vector3(bp.x + frontSide * 0.78f, bp.y, bp.z);
                Nav.MoveToward(iter, me, aroundGoal, dt, ref input, wantRun: Vector3.Distance(my, aroundGoal) > 3.0f, arriveRadius: 0.18f);
                return;
            }

            // Phase 2: WalkIn (MUST walk with run=false so PlayerEntityWalk sets CanGrab = true!)
            if (absDz > 0.22f)
            {
                int vz = dz >= 0f ? 1 : -1;
                int hx = signedX > 1.35f ? -frontSide : 0;
                if (hx != 0 && !Nav.IsPointSafe(iter, my + new Vector3(hx * 0.5f, 0f, 0f), my.y)) hx = 0;
                if (!Nav.IsPointSafe(iter, my + new Vector3(0f, 0f, vz * 0.4f), my.y)) vz = 0;
                input.Move(hx, vz, run: false);
                return;
            }

            int walkH = -frontSide;
            int walkV = absDz > 0.10f ? (dz >= 0f ? 1 : -1) : 0;
            if (!Nav.IsPointSafe(iter, my + new Vector3(walkH * 0.45f, 0f, walkV * 0.35f), my.y))
            {
                Nav.MoveToward(iter, me, bp, dt, ref input, wantRun: false, arriveRadius: 0.10f);
                return;
            }
            input.Move(walkH, walkV, run: false);
        }

        private void HandleMasterGrab(
            SimulationIteration iter,
            PlayerControllerEntity aiCtrl,
            PlayerEntity me,
            PlayerEntity human,
            float dt,
            ref InputBuilder input)
        {
            _grabHoldTimer += dt;
            var master = me.StateMachine.GetCurrentStateAs<PlayerEntityMasterIdle>();
            var slave = master?.Slave(iter) as EnemyNetworkEntity;

            // Accept mercy & recruit begging enemy into Slot 1 or Slot 2!
            if (RCG2CompanionPlugin.RecruitBeggingEnemies.Value
                && slave != null && RCG2EntityUtil.IsEnemyBegging(iter, slave))
            {
                var pd = aiCtrl.m_playerData;
                bool useSlot1 = pd.m_recruit1Hash == 0 || pd.m_recruit1Health == 0
                    || (pd.m_recruit2Hash != 0 && pd.m_recruit2Health > 0 && pd.m_recruit1Health <= pd.m_recruit2Health);

                if (useSlot1) input.Recruit1();
                else input.Recruit2();

                if (_lastRecruitToastTimer <= 0f)
                {
                    _lastRecruitToastTimer = 1.6f;
                    string meName = RCG2EntityUtil.GetCharacterDisplayName(me);
                    string enemyName = slave.m_enemyData?.m_recruitData != null
                        ? slave.m_enemyData.m_recruitData.name.Replace("RecruitData_", "").Replace("Recruit_", "")
                        : "Enemy";
                    RCG2CompanionPlugin.LogInfo($"[AI] {meName} accepted mercy & recruited {enemyName}!");
                    RCG2CompanionPlugin.ShowToast($"{meName} recruited {enemyName}!");
                }
                CurrentState = useSlot1 ? "Recruit-Slot1" : "Recruit-Slot2";
                return;
            }

            // Normal grabbed enemy: 2-3 knees + domino throw toward another standing enemy!
            if (_attackPulseTimer <= 0f)
            {
                if (_grabPummels < 3 && _grabHoldTimer < 0.85f)
                {
                    input.Light();
                    _grabPummels++;
                    _attackPulseTimer = 0.22f;
                    CurrentState = "Grab-Pummel";
                }
                else
                {
                    int throwDir = PickDominoThrowDir(iter, me, slave, human);
                    input.MoveX(throwDir, run: false);
                    input.Heavy();
                    _attackPulseTimer = 0.35f;
                    CurrentState = "Grab-Throw";
                }
            }
        }

        private int PickDominoThrowDir(SimulationIteration iter, PlayerEntity me, EnemyNetworkEntity grabbed, PlayerEntity human)
        {
            Vector3 my = me.Position;
            float bestD = float.MaxValue;
            int bestDir = 0;

            for (int i = 0; i < _enemies.Count; i++)
            {
                var e = _enemies[i];
                if (e == null || e == grabbed || RCG2EntityUtil.IsEnemyDown(e) || RCG2EntityUtil.IsGrabbedBy(iter, e, human)) continue;
                if (Mathf.Abs(e.Position.z - my.z) > 1.2f) continue;
                float dx = Mathf.Abs(e.Position.x - my.x);
                if (dx > 0.5f && dx < bestD)
                {
                    bestD = dx;
                    bestDir = e.Position.x >= my.x ? 1 : -1;
                }
            }
            if (bestDir != 0) return bestDir;
            return me.FacingLeft ? -1 : 1;
        }

        private bool TryDefendImmediateMelee(SimulationIteration iter, PlayerEntity me, float dt, ref InputBuilder input)
        {
            if (!me.IsGrounded || _nextBlockRollTimer > 0f) return false;
            Vector3 myPos = me.Position;

            for (int i = 0; i < _enemies.Count; i++)
            {
                var e = _enemies[i];
                if (!e.IsAboutToOrIsAttackingSomeone()) continue;

                float dx = e.Position.x - myPos.x;
                float dz = e.Position.z - myPos.z;
                if (Mathf.Abs(dx) > 2.15f || Mathf.Abs(dz) > 0.62f) continue;

                bool enemyFacingUs = (e.FacingLeft && dx > 0f) || (!e.FacingLeft && dx < 0f);
                if (!enemyFacingUs) continue;

                _nextBlockRollTimer = 0.50f;

                if (_dodgeCooldown <= 0f && me.HeldWeapon(iter) == null && (me.StaminaPercent(iter) < 0.35f || Rand01 < 0.35f))
                {
                    float safeZ = Nav.PickSafeSidestepZ(iter, myPos, myPos.z >= e.Position.z ? 1f : -1f);
                    if (Mathf.Abs(safeZ) > 0.5f)
                    {
                        input.DodgeZ(safeZ > 0f ? 1 : -1);
                        _dodgeCooldown = 0.95f;
                        CurrentState = "Dodge-Melee";
                        return true;
                    }
                }

                if (Rand01 < RCG2CompanionPlugin.BlockSkill.Value)
                {
                    GuardOrParry(me, e.Position.x, ref input, parryTap: true);
                    CurrentState = "Parry-Melee";
                    return true;
                }
            }
            return false;
        }

        private void HandleHeldWeaponCombat(
            SimulationIteration iter,
            PlayerEntity me,
            PlayerEntity human,
            EnemyNetworkEntity target,
            float dt,
            ref InputBuilder input)
        {
            var weapon = me.HeldWeapon(iter);
            if (weapon == null || target == null) return;

            Vector3 myPos = me.Position;
            Vector3 tPos = target.Position;
            float dx = tPos.x - myPos.x;
            float dz = tPos.z - myPos.z;

            if (human != null && RCG2EntityUtil.WouldHitHumanGrabbedEnemy(iter, me, human))
            {
                float safeZ = Nav.PickSafeSidestepZ(iter, myPos, myPos.z >= human.Position.z ? 1f : -1f);
                input.Move(0f, safeZ, run: false);
                CurrentState = "Avoid-P1Grab";
                return;
            }

            if (weapon.CanThrow && Mathf.Abs(dx) > 2.2f && Mathf.Abs(dx) < 6.5f && Mathf.Abs(dz) < 0.65f && _weaponThrowCooldown <= 0f)
            {
                input.FaceDir(dx);
                input.Heavy();
                _weaponThrowCooldown = 0.5f;
                CurrentState = "Weapon-Throw";
                return;
            }

            if (weapon.CanSwing && Mathf.Abs(dx) <= 1.65f && Mathf.Abs(dz) <= 0.55f)
            {
                input.FaceDir(dx);
                if (_attackPulseTimer <= 0f)
                {
                    input.Light();
                    _attackPulseTimer = 0.22f;
                }
                CurrentState = "Weapon-Swing";
                return;
            }

            Nav.MoveToward(iter, me, tPos, dt, ref input, wantRun: Mathf.Abs(dx) > 3.4f, arriveRadius: 1.0f);
            CurrentState = "Weapon-Approach";
        }

        private void FollowHumanClose(
            SimulationIteration iter,
            PlayerEntity me,
            PlayerEntity human,
            float dt,
            ref InputBuilder input)
        {
            Vector3 lp = human.Position;
            Vector3 my = me.Position;

            if (Nav.HasLeaderOnLadder)
            {
                _following = true;
                Vector3 ladderGoal = Nav.GetLeaderLadderFollowGoal(human);
                Nav.MoveToward(iter, me, ladderGoal, dt, ref input, wantRun: true, arriveRadius: 0.25f);
                CurrentState = "Follow-Ladder";
                return;
            }

            int behind = human.FacingLeft ? 1 : -1;
            if (Mathf.Abs(my.z - lp.z) > 0.30f)
                _followZSide = my.z > lp.z ? 1 : -1;

            float followDist = RCG2CompanionPlugin.FollowDistance.Value;
            Vector3 goal = new Vector3(lp.x + behind * followDist, lp.y, lp.z + _followZSide * 0.42f);
            if (!Nav.IsPointSafe(iter, goal, my.y))
            {
                Vector3 alt = new Vector3(lp.x - behind * followDist * 0.7f, lp.y, lp.z);
                goal = Nav.IsPointSafe(iter, alt, my.y) ? alt : lp;
            }

            float dx = goal.x - my.x;
            float dz = goal.z - my.z;
            float dy = Mathf.Abs(goal.y - my.y);
            float dist = Mathf.Abs(dx) + Mathf.Abs(dz) + dy;

            if (!_following && (dist > 1.10f || dy > 0.85f)) _following = true;
            if (_following && dist < 0.35f && dy < 0.40f) _following = false;

            if (_following)
            {
                bool leaderRunning = human.StateMachine.GetCurrentStateAs<PlayerEntityRun>() != null;
                bool wantRun = leaderRunning ? Mathf.Abs(dx) > 1.9f : Mathf.Abs(dx) > 3.6f;
                Nav.MoveToward(iter, me, goal, dt, ref input, wantRun: wantRun, arriveRadius: 0.25f);
                CurrentState = Nav.Status;
            }
            else
            {
                CurrentState = "Follow-Idle";
            }
        }

        private void JumpUpToLeaderLedge(PlayerEntity me, PlayerEntity human, ref InputBuilder input)
        {
            if (human == null || Nav.IsJumpingPit || Nav.IsUsingLadder || Nav.HasLeaderOnLadder || me.IsClimbing || !me.IsGrounded)
                return;
            Vector3 lp = human.Position;
            Vector3 my = me.Position;
            if (lp.y - my.y > 0.85f && human.IsGrounded && Mathf.Abs(lp.x - my.x) < 3.0f && Mathf.Abs(lp.z - my.z) < 1.8f)
            {
                Nav.TriggerJump(ref input, 0.42f);
                input.MoveX(lp.x >= my.x ? 1f : -1f, run: false);
            }
        }

        private int CountNearbyStandingEnemies(SimulationIteration iter, Vector3 pos, PlayerEntity human, float radius)
        {
            int count = 0;
            float rSq = radius * radius;
            for (int i = 0; i < _enemies.Count; i++)
            {
                var e = _enemies[i];
                if (RCG2EntityUtil.IsEnemyDown(e) || RCG2EntityUtil.IsGrabbedBy(iter, e, human)) continue;
                Vector3 d = e.Position - pos;
                if (d.x * d.x + d.z * d.z <= rSq) count++;
            }
            return count;
        }

        private static string LookupRecruitName(int hash)
        {
            try
            {
                var data = DatabaseMap.Instance?.GetNow<RecruitDataMap>(DatabaseType.Recruits)?.GetNow<RecruitData>(hash);
                if (data != null && !string.IsNullOrEmpty(data.name))
                    return data.name.Replace("RecruitData_", "").Replace("Recruit_", "");
            }
            catch { }
            return "Support";
        }
    }
}
