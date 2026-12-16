using System;
using System.Collections.Generic;
using RCG;
using RCG.Rollback.Components;
using RCG.Rollback.Components.Bosses.Tsuiko;
using RCG.UI;
using Tools.BinaryRollback;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.SceneManagement;

namespace RCG2Companion
{
    /// <summary>
    /// Map-aware 2.5D navigation ported with full parity from RCG1 Navigator onto RCG2:
    /// - NavMesh + OffMeshLink pathing ("Walkable", "Jump", "Climb")
    /// - PitEntity, TsuikoPicstaPitEntity, floor-hazard, and 3D ground/wall/step raycasts
    /// - Authentic 3-phase momentum pit jump (BackUp -> RunUp in PlayerEntityRun >= 0.08s -> full-height Jump -> InAir)
    ///   with retry tracking and NeedsPitWarpFallback so Player 1 is never softlocked
    /// - Smooth wall/prop jumping (CanJumpOverObstacleX) and Z-lane obstacle detours
    /// - Leader-aware Climable ladder tracking & climbing (up and down)
    /// </summary>
    public class Navigator
    {
        private enum PitJumpStage { None, BackUp, RunUp, InAir }

        private readonly NavMeshPath _path = new NavMeshPath();
        private Vector3[] _corners = Array.Empty<Vector3>();
        private int _cornerIndex;
        private bool _hasValidPath;
        private float _repathTimer;
        private Vector3 _lastGoal;
        private string _lastScene = "";
        private int _navAreaMask = -1;
        private int _jumpArea = -1;
        private int _climbArea = -1;

        // Raycast buffer
        private readonly RaycastHit[] _rayHits = new RaycastHit[24];

        // Ladders & OffMeshLinks per scene
        private Climable[] _ladders = Array.Empty<Climable>();
        private OffMeshLink[] _offMeshLinks = Array.Empty<OffMeshLink>();
        private float _sceneCacheTimer;
        private Climable _leaderLadder;
        private int _leaderLadderDir; // +1 up, -1 down
        private Climable _activeLadder;
        private int _activeLadderDir;
        private float _ladderCommitTimer;

        // Short-term obstacle detour commitment (prevents twitching!)
        private int _steerZBias;
        private float _steerZTimer;
        private int _steerXBias;
        private float _steerXTimer;

        // Momentum pit-jump state machine
        private PitJumpStage _mjStage = PitJumpStage.None;
        private int _mjDirX;
        private float _mjEdgeX;
        private Vector3 _mjLandPos;
        private float _mjStageTimer;
        private float _mjTotalTimer;
        private float _mjRunTime;
        private float _mjCooldown;
        private int _mjFailCount;
        private Vector3 _mjLastGapAnchor;
        private bool _mjAllowDoorTriggers;

        // Continuous jump hold timer (PlayerEntityJump doubles gravity when A is released early!)
        private float _jumpHoldTimer;
        private bool _jumpInitialPress;
        private float _jumpCooldown;

        // Stuck detection
        private Vector3 _stuckRefPos;
        private float _stuckCheckTimer;
        private float _stuckAccum;
        private float _unstuckTimer;
        private int _unstuckZ;
        private int _unstuckX;

        public string Status { get; private set; } = "Idle";
        public bool IsJumpingPit => _mjStage != PitJumpStage.None;
        public bool IsUsingLadder => _activeLadder != null;
        public bool HasLeaderOnLadder => _leaderLadder != null;
        public bool NeedsPitWarpFallback => _mjFailCount >= 2;
        public bool NeedsStuckWarpFallback => _stuckAccum >= 3.3f;

        public void Reset()
        {
            _corners = Array.Empty<Vector3>();
            _cornerIndex = 0;
            _hasValidPath = false;
            _repathTimer = 0f;
            _steerZBias = 0;
            _steerZTimer = 0f;
            _steerXBias = 0;
            _steerXTimer = 0f;
            _leaderLadder = null;
            _leaderLadderDir = 0;
            _activeLadder = null;
            _activeLadderDir = 0;
            _ladderCommitTimer = 0f;
            CancelMomentumJump(resetFails: true);
            _jumpHoldTimer = 0f;
            _jumpInitialPress = false;
            _jumpCooldown = 0f;
            _stuckAccum = 0f;
            _stuckCheckTimer = 0f;
            _unstuckTimer = 0f;
            Status = "Reset";
        }

        public void CancelMomentumJump(bool resetFails = false)
        {
            _mjStage = PitJumpStage.None;
            _mjRunTime = 0f;
            if (resetFails) _mjFailCount = 0;
        }

        public void ClearWarpCounters()
        {
            _mjFailCount = 0;
            _stuckAccum = 0f;
        }

        public void NotifyFellIntoPit()
        {
            if (_mjStage != PitJumpStage.None)
            {
                _mjFailCount++;
                _mjCooldown = 0.55f;
                _mjStage = PitJumpStage.None;
            }
        }

        public void TriggerJump(ref InputBuilder input, float holdDuration = 0.36f)
        {
            if (_jumpCooldown > 0f && _mjStage == PitJumpStage.None) return;
            _jumpHoldTimer = Mathf.Max(_jumpHoldTimer, holdDuration);
            _jumpInitialPress = true;
            _jumpCooldown = 0.65f;
            input.Jump(initialPress: true);
        }

        public void MaintainTimers(PlayerEntity me, float dt, ref InputBuilder input)
        {
            if (_jumpCooldown > 0f) _jumpCooldown -= dt;
            if (_mjCooldown > 0f) _mjCooldown -= dt;
            if (_steerZTimer > 0f) _steerZTimer -= dt;
            if (_steerXTimer > 0f) _steerXTimer -= dt;

            if (_jumpHoldTimer > 0f)
            {
                _jumpHoldTimer -= dt;
                if (_jumpInitialPress)
                {
                    _jumpInitialPress = false;
                }
                else if (me != null && (!me.IsGrounded || me.Velocity.y > 0.1f))
                {
                    input.Jump(initialPress: false);
                }
            }
        }

        public void UpdateLeaderLadder(PlayerEntity leader)
        {
            if (leader == null)
            {
                _leaderLadder = null;
                _leaderLadderDir = 0;
                return;
            }

            bool onClimbTopUp = leader.StateMachine?.GetCurrentStateAs<PlayerEntityClimbTopUp>() != null;
            bool onClimbTopDown = leader.StateMachine?.GetCurrentStateAs<PlayerEntityClimbTopDown>() != null;

            if ((leader.IsClimbing || onClimbTopUp || onClimbTopDown) && leader.CurrentClimable != null)
            {
                _leaderLadder = leader.CurrentClimable;
                if (onClimbTopUp) _leaderLadderDir = 1;
                else if (onClimbTopDown) _leaderLadderDir = -1;
                else if (Mathf.Abs(leader.Velocity.y) > 0.1f) _leaderLadderDir = leader.Velocity.y >= 0f ? 1 : -1;
                else if (_leaderLadderDir == 0) _leaderLadderDir = 1;
            }
            else if (!leader.IsClimbing)
            {
                _leaderLadder = null;
                _leaderLadderDir = 0;
            }
        }

        public Vector3 GetLeaderLadderFollowGoal(PlayerEntity leader)
        {
            Vector3 lp = leader.Position;
            if (_leaderLadder == null || _leaderLadder.meshCollider == null) return lp;
            Bounds b = _leaderLadder.meshCollider.bounds;
            if (_leaderLadderDir >= 0)
                return new Vector3(b.center.x, b.max.y + 0.05f, b.min.z + 0.20f);
            return new Vector3(b.center.x, b.min.y, b.min.z - 0.30f);
        }

        public void EnsureSceneCache(float dt)
        {
            if (_navAreaMask < 0)
            {
                int walk = NavMesh.GetAreaFromName("Walkable");
                _jumpArea = NavMesh.GetAreaFromName("Jump");
                _climbArea = NavMesh.GetAreaFromName("Climb");
                _navAreaMask = 0;
                if (walk >= 0) _navAreaMask |= 1 << walk;
                if (_jumpArea >= 0) _navAreaMask |= 1 << _jumpArea;
                if (_climbArea >= 0) _navAreaMask |= 1 << _climbArea;
                if (_navAreaMask == 0) _navAreaMask = NavMesh.AllAreas;
            }

            string sceneName = SceneManager.GetActiveScene().name;
            _sceneCacheTimer -= dt;
            if (sceneName != _lastScene || _sceneCacheTimer <= 0f)
            {
                if (sceneName != _lastScene)
                {
                    _lastScene = sceneName;
                    Reset();
                }
                _ladders = UnityEngine.Object.FindObjectsOfType<Climable>() ?? Array.Empty<Climable>();
                _offMeshLinks = UnityEngine.Object.FindObjectsOfType<OffMeshLink>() ?? Array.Empty<OffMeshLink>();
                _sceneCacheTimer = 3.5f;
            }
        }

        // ======================== SAFETY & COLLISION PROBES ========================

        public bool IsPointSafe(
            SimulationIteration iter,
            Vector3 probe,
            float referenceY,
            bool allowDoorTriggers = false,
            bool allowDropDown = false)
        {
            if (!RCG2CompanionPlugin.AvoidPitsAndWalls.Value)
                return true;

            if (!allowDoorTriggers && IsPointInPit(iter, probe))
                return false;

            if (IsPointInFloorHazard(iter, probe))
                return false;

            if (!allowDoorTriggers && !HasGroundBelow(probe, referenceY, allowDropDown))
                return false;

            return true;
        }

        public bool IsPointInPit(SimulationIteration iter, Vector3 probe)
        {
            if (iter == null) return false;

            iter.GetEntities(out IRestrictedList<PitEntity> pits);
            if (pits != null)
            {
                for (int i = 0; i < pits.RestrictedCount; i++)
                {
                    var pit = pits[i];
                    if (pit == null) continue;
                    Bounds b = pit.DetectionBounds;
                    if (b.size.sqrMagnitude < 0.001f) continue;
                    if (probe.x >= b.min.x - 0.30f && probe.x <= b.max.x + 0.30f &&
                        probe.z >= b.min.z - 0.26f && probe.z <= b.max.z + 0.26f &&
                        Mathf.Abs(probe.y - b.center.y) < 3.5f)
                    {
                        return true;
                    }
                }
            }

            iter.GetEntities(out IRestrictedList<TsuikoPicstaPitEntity> picstaPits);
            if (picstaPits != null)
            {
                for (int i = 0; i < picstaPits.RestrictedCount; i++)
                {
                    var pp = picstaPits[i];
                    if (pp == null) continue;
                    Bounds b = pp.DetectionBounds;
                    if (b.size.sqrMagnitude < 0.001f) continue;
                    if (probe.x >= b.min.x - 0.28f && probe.x <= b.max.x + 0.28f &&
                        probe.z >= b.min.z - 0.24f && probe.z <= b.max.z + 0.24f)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public bool IsPointInFloorHazard(SimulationIteration iter, Vector3 probe)
        {
            if (iter == null) return false;

            iter.GetEntities(out IRestrictedList<TsuikoElectroFloor> electro);
            if (electro != null)
            {
                for (int i = 0; i < electro.RestrictedCount; i++)
                {
                    var ef = electro[i];
                    if (ef == null) continue;
                    Bounds b = ef.AttackBounds;
                    if (b.size.sqrMagnitude < 0.001f) continue;
                    if (probe.x >= b.min.x - 0.25f && probe.x <= b.max.x + 0.25f &&
                        probe.z >= b.min.z - 0.25f && probe.z <= b.max.z + 0.25f)
                    {
                        return true;
                    }
                }
            }

            iter.GetEntities(out IRestrictedList<TsuikoFirewallRow> firewalls);
            if (firewalls != null)
            {
                for (int i = 0; i < firewalls.RestrictedCount; i++)
                {
                    var fw = firewalls[i];
                    if (fw == null || !fw.ActiveAttack) continue;
                    Bounds b = fw.AttackBounds;
                    if (b.size.sqrMagnitude < 0.001f || b.center.x > 5000f) continue;
                    if (probe.x >= b.min.x - 0.25f && probe.x <= b.max.x + 0.25f &&
                        probe.z >= b.min.z - 0.25f && probe.z <= b.max.z + 0.25f)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public bool HasGroundBelow(Vector3 pos, float referenceY, bool allowDropDown = false)
        {
            int mask = GameSettingsData.instance != null
                ? (int)GameSettingsData.instance.m_GeometryLayers
                : Physics.DefaultRaycastLayers;

            float maxDrop = allowDropDown ? 5.0f : 1.45f;
            Vector3 origin = new Vector3(pos.x, referenceY + 0.85f, pos.z);
            int hits = Physics.RaycastNonAlloc(origin, Vector3.down, _rayHits, maxDrop + 1.0f, mask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits; i++)
            {
                var h = _rayHits[i];
                if (h.collider != null && Vector3.Angle(Vector3.up, h.normal) <= 48f)
                {
                    float drop = referenceY - h.point.y;
                    if (drop <= maxDrop) return true;
                }
            }

            if (NavMesh.SamplePosition(new Vector3(pos.x, referenceY, pos.z), out NavMeshHit nh, 0.95f, _navAreaMask > 0 ? _navAreaMask : NavMesh.AllAreas))
            {
                if (referenceY - nh.position.y <= maxDrop)
                    return true;
            }

            return false;
        }

        public bool IsWallAheadX(PlayerEntity me, Vector3 my, int dirX)
        {
            int mask = GameSettingsData.instance != null
                ? (int)GameSettingsData.instance.m_GeometryLayers
                : Physics.DefaultRaycastLayers;
            float extX = me != null ? Mathf.Max(0.25f, me.WorldColliderBounds.extents.x) : 0.30f;
            Vector3 origin = new Vector3(my.x, my.y + 0.60f, my.z);
            int hits = Physics.RaycastNonAlloc(origin, new Vector3(dirX, 0f, 0f), _rayHits, extX + 0.38f, mask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits; i++)
            {
                if (_rayHits[i].collider != null && Vector3.Angle(Vector3.up, _rayHits[i].normal) > 52f)
                    return true;
            }
            return false;
        }

        public bool IsWallAheadZ(PlayerEntity me, Vector3 my, int dirZ)
        {
            int mask = GameSettingsData.instance != null
                ? (int)GameSettingsData.instance.m_GeometryLayers
                : Physics.DefaultRaycastLayers;
            float extZ = me != null ? Mathf.Max(0.20f, me.WorldColliderBounds.extents.z) : 0.25f;
            Vector3 origin = new Vector3(my.x, my.y + 0.60f, my.z);
            int hits = Physics.RaycastNonAlloc(origin, new Vector3(0f, 0f, dirZ), _rayHits, extZ + 0.34f, mask, QueryTriggerInteraction.Ignore);
            for (int i = 0; i < hits; i++)
            {
                if (_rayHits[i].collider != null && Vector3.Angle(Vector3.up, _rayHits[i].normal) > 52f)
                    return true;
            }
            return false;
        }

        private bool CanJumpOverObstacleX(SimulationIteration iter, Vector3 my, int dirX, bool allowDoorTriggers)
        {
            int mask = GameSettingsData.instance != null
                ? (int)GameSettingsData.instance.m_GeometryLayers
                : Physics.DefaultRaycastLayers;
            Vector3 highOrigin = new Vector3(my.x, my.y + 1.55f, my.z);
            if (Physics.Raycast(highOrigin, new Vector3(dirX, 0f, 0f), 1.15f, mask, QueryTriggerInteraction.Ignore))
                return false;

            Vector3 landProbe = new Vector3(my.x + dirX * 0.95f, my.y + 1.25f, my.z);
            return IsPointSafe(iter, landProbe, my.y + 1.1f, allowDoorTriggers, allowDropDown: true);
        }

        // ======================== MAIN NAVIGATION ENTRY POINT ========================

        public bool MoveToward(
            SimulationIteration iter,
            PlayerEntity me,
            Vector3 goal,
            float dt,
            ref InputBuilder input,
            bool wantRun = false,
            float arriveRadius = 0.42f,
            bool allowPitJump = true,
            bool allowLadders = true,
            bool allowDoorTriggers = false)
        {
            EnsureSceneCache(dt);
            Vector3 myPos = me.Position;

            // 1. Active climbing always takes top priority (never press Jump on a ladder!)
            if (me.IsClimbing)
            {
                TickActiveClimb(me, goal, ref input);
                _stuckAccum = 0f;
                return true;
            }

            // 2. Continue active 3-phase momentum pit jump
            if (_mjStage != PitJumpStage.None)
            {
                if (TickMomentumJump(iter, me, goal, dt, ref input))
                {
                    _stuckAccum = 0f;
                    return true;
                }
            }

            // 3. Check arrival
            float directDx = goal.x - myPos.x;
            float directDz = goal.z - myPos.z;
            float directDy = goal.y - myPos.y;
            float flatDist = Mathf.Sqrt(directDx * directDx + directDz * directDz);

            if (flatDist <= arriveRadius && Mathf.Abs(directDy) <= 1.0f && !HasLeaderOnLadder)
            {
                Status = "Arrived";
                return false;
            }

            // 4. Explicit ladder / Climable routing when goal is on another vertical level or leader is on a ladder
            if (allowLadders && TryNavigateLadder(iter, me, myPos, goal, dt, allowDoorTriggers, ref input))
            {
                _stuckAccum = 0f;
                return true;
            }
            _activeLadder = null;
            _activeLadderDir = 0;

            // 5. Stuck detector & safe sidestep recovery
            UpdateStuckDetector(iter, me, myPos, flatDist, dt, allowDoorTriggers, ref input);
            if (_unstuckTimer > 0f)
            {
                _unstuckTimer -= dt;
                input.Move(_unstuckX, _unstuckZ, run: false);
                Status = "Unstuck";
                return true;
            }

            // 6. Compute NavMesh waypoint + OffMeshLink jump/climb hints
            bool wantLinkJump = false;
            bool wantLinkClimb = false;
            Vector3 waypoint = ComputeWaypoint(myPos, goal, dt, ref wantLinkJump, ref wantLinkClimb);

            // Touching a climbable when link or height says climb?
            if (allowLadders && me.CurrentClimable != null && (wantLinkClimb || Mathf.Abs(directDy) > 0.85f))
            {
                float h = me.WorldColliderBounds.extents.y * 2f;
                bool atTop = me.CurrentClimable.IsAtTop(myPos.y, h);
                if (directDy > 0.65f && !atTop)
                {
                    input.Hold(PlayerInput.Up);
                    Status = "Climb-MountUp";
                    return true;
                }
                if (directDy < -0.65f && atTop)
                {
                    input.Hold(PlayerInput.Down);
                    Status = "Climb-MountDown";
                    return true;
                }
            }

            bool isFinalCorner = !_hasValidPath || _cornerIndex >= _corners.Length - 1;
            float tolX = isFinalCorner ? Mathf.Max(0.18f, arriveRadius * 0.55f) : 0.22f;
            float tolZ = isFinalCorner ? Mathf.Max(0.14f, arriveRadius * 0.45f) : 0.16f;

            float dx = waypoint.x - myPos.x;
            float dz = waypoint.z - myPos.z;
            int outX = Mathf.Abs(dx) > tolX ? Sign(dx) : 0;
            int outZ = Mathf.Abs(dz) > tolZ ? Sign(dz) : 0;
            bool doRun = wantRun && outX != 0 && Mathf.Abs(directDx) > 2.1f && me.IsGrounded;

            // OffMeshLink jump across gap!
            if (allowPitJump && wantLinkJump && me.IsGrounded)
            {
                if (outX != 0 && TryStartMomentumJump(iter, me, myPos, outX, goal, allowDoorTriggers, ref input))
                    return true;
                TriggerJump(ref input, 0.38f);
            }

            // 7. Apply pit, drop-off, wall & obstacle filter (also auto-triggers momentum jump over pits!)
            if (RCG2CompanionPlugin.AvoidPitsAndWalls.Value)
            {
                if (FilterMovementAndPitJump(iter, me, myPos, goal, dt, allowPitJump, allowDoorTriggers, ref outX, ref outZ, ref doRun, ref input))
                    return true; // Momentum jump took control!
            }

            input.Move(outX, outZ, run: doRun);
            Status = doRun ? "RunToGoal" : (outX != 0 || outZ != 0 ? "WalkToGoal" : "Hold");
            return outX != 0 || outZ != 0;
        }

        private bool FilterMovementAndPitJump(
            SimulationIteration iter,
            PlayerEntity me,
            Vector3 my,
            Vector3 goal,
            float dt,
            bool allowPitJump,
            bool allowDoorTriggers,
            ref int h,
            ref int v,
            ref bool run,
            ref InputBuilder input)
        {
            bool grounded = me.IsGrounded;
            bool allowDropDown = goal.y < my.y - 0.85f;

            // Honor active obstacle-detour bias so we don't oscillate left/right or up/down!
            if (_steerZTimer > 0f && _steerZBias != 0)
            {
                if (IsPointSafe(iter, my + new Vector3(0f, 0f, _steerZBias * 0.55f), my.y, allowDoorTriggers, allowDropDown)
                    && !IsWallAheadZ(me, my, _steerZBias))
                    v = _steerZBias;
                else
                    _steerZTimer = 0f;
            }
            if (_steerXTimer > 0f && _steerXBias != 0)
            {
                if (IsPointSafe(iter, my + new Vector3(_steerXBias * 0.60f, 0f, 0f), my.y, allowDoorTriggers, allowDropDown)
                    && !IsWallAheadX(me, my, _steerXBias))
                    h = _steerXBias;
                else
                    _steerXTimer = 0f;
            }

            if (h == 0 && v == 0) return false;

            // 1. Z wall check -> detour in X if blocked
            if (v != 0 && IsWallAheadZ(me, my, v))
            {
                v = 0;
                if (h == 0 && Mathf.Abs(goal.z - my.z) > 0.45f)
                {
                    int tryX = (int)PickSafeEvadeX(iter, my, my.x - Sign(goal.x - my.x));
                    if (tryX != 0 && !IsWallAheadX(me, my, tryX))
                    {
                        h = tryX;
                        _steerXBias = tryX;
                        _steerXTimer = 0.35f;
                    }
                }
            }

            // 2. X wall / prop / step check -> jump low ledges or detour in Z around cars/props!
            if (h != 0 && (me.IsCollidingWithWall || IsWallAheadX(me, my, h)))
            {
                if (grounded && CanJumpOverObstacleX(iter, my, h, allowDoorTriggers))
                {
                    TriggerJump(ref input, 0.34f);
                }
                else
                {
                    int detourZ = PickClearZDetour(iter, me, my, h, goal, allowDoorTriggers, allowDropDown);
                    if (detourZ != 0)
                    {
                        v = detourZ;
                        _steerZBias = detourZ;
                        _steerZTimer = 0.45f;
                        run = false;
                    }
                    else if (!allowDoorTriggers)
                    {
                        h = 0;
                        run = false;
                    }
                }
            }

            // 3. Pit & Drop-off safety + Momentum Pit Jump initiation!
            if (grounded && (h != 0 || v != 0))
            {
                float lookX = run ? 0.90f : 0.60f;
                float lookZ = 0.45f;

                bool hSafe = h == 0 || IsPointSafe(iter, my + new Vector3(h * lookX, 0f, 0f), my.y, allowDoorTriggers, allowDropDown);
                bool vSafe = v == 0 || IsPointSafe(iter, my + new Vector3(0f, 0f, v * lookZ), my.y, allowDoorTriggers, allowDropDown);
                bool diagSafe = (h == 0 || v == 0) || IsPointSafe(iter, my + new Vector3(h * lookX, 0f, v * lookZ), my.y, allowDoorTriggers, allowDropDown);

                // Running toward a pit just ahead? Start momentum jump right now while carrying speed!
                if (allowPitJump && run && h != 0 && hSafe
                    && !IsPointSafe(iter, my + new Vector3(h * 1.45f, 0f, v * 0.40f), my.y, allowDoorTriggers, allowDropDown))
                {
                    if (TryStartMomentumJump(iter, me, my, h, goal, allowDoorTriggers, ref input))
                        return true;
                    run = false;
                }

                if (!hSafe)
                {
                    int blockedH = h;
                    if (allowPitJump && TryStartMomentumJump(iter, me, my, blockedH, goal, allowDoorTriggers, ref input))
                        return true;

                    h = 0;
                    run = false;
                    if (v == 0)
                    {
                        int detourZ = PickClearZDetour(iter, me, my, blockedH, goal, allowDoorTriggers, allowDropDown);
                        if (detourZ != 0)
                        {
                            v = detourZ;
                            _steerZBias = detourZ;
                            _steerZTimer = 0.42f;
                        }
                    }
                }

                if (!vSafe) v = 0;

                if (h != 0 && v != 0 && !diagSafe)
                {
                    if (Mathf.Abs(goal.x - my.x) >= Mathf.Abs(goal.z - my.z)) v = 0;
                    else h = 0;
                    run = false;
                }
            }

            return false;
        }

        // ======================== 3-PHASE MOMENTUM PIT JUMP ========================

        private bool TryStartMomentumJump(
            SimulationIteration iter,
            PlayerEntity me,
            Vector3 my,
            int dirX,
            Vector3 goal,
            bool allowDoorTriggers,
            ref InputBuilder input)
        {
            if (_mjCooldown > 0f || !me.IsGrounded) return false;
            if (Sign(goal.x - my.x) != dirX || Mathf.Abs(goal.x - my.x) < 1.1f) return false;

            // 1. Find exact pit lip X
            float edgeX = my.x;
            bool foundEdge = false;
            for (float d = 0.15f; d <= 1.80f; d += 0.15f)
            {
                if (!IsPointSafe(iter, my + new Vector3(dirX * d, 0f, 0f), my.y, allowDoorTriggers: false, allowDropDown: false))
                {
                    edgeX = my.x + dirX * (d - 0.15f);
                    foundEdge = true;
                    break;
                }
            }
            if (!foundEdge) return false;

            // 2. Scan across the pit (1.0u to 7.8u) across candidate Z lanes to find solid landing ground!
            float[] candidateZs = { goal.z, my.z, (goal.z + my.z) * 0.5f, my.z + 0.6f, my.z - 0.6f, goal.z + 0.6f, goal.z - 0.6f };
            bool foundLand = false;
            Vector3 bestLand = Vector3.zero;
            float bestScore = float.MaxValue;
            float refY = Mathf.Max(my.y, goal.y);

            for (int zi = 0; zi < candidateZs.Length; zi++)
            {
                float tz = candidateZs[zi];
                for (float gap = 1.0f; gap <= 7.8f; gap += 0.45f)
                {
                    Vector3 p1 = new Vector3(edgeX + dirX * gap, refY, tz);
                    Vector3 p2 = new Vector3(edgeX + dirX * (gap + 0.40f), refY, tz);
                    if (IsPointSafe(iter, p1, refY, allowDoorTriggers: false, allowDropDown: true)
                        && IsPointSafe(iter, p2, refY, allowDoorTriggers: false, allowDropDown: true))
                    {
                        float score = gap + Mathf.Abs(tz - goal.z) * 0.4f;
                        if (score < bestScore)
                        {
                            bestScore = score;
                            bestLand = new Vector3(edgeX + dirX * (gap + 0.35f), my.y, tz);
                            foundLand = true;
                        }
                        break;
                    }
                }
            }

            if (!foundLand && Mathf.Abs(goal.x - edgeX) <= 8.0f
                && IsPointSafe(iter, goal, refY, allowDoorTriggers: true, allowDropDown: true))
            {
                foundLand = true;
                bestLand = goal;
            }

            if (!foundLand) return false;

            if (Vector3.Distance(_mjLastGapAnchor, new Vector3(edgeX, my.y, my.z)) > 3.0f)
                _mjFailCount = 0;
            _mjLastGapAnchor = new Vector3(edgeX, my.y, my.z);

            _mjDirX = dirX;
            _mjEdgeX = edgeX;
            _mjLandPos = bestLand;
            _mjAllowDoorTriggers = allowDoorTriggers;
            _mjTotalTimer = 0f;
            _mjStageTimer = 0f;
            _mjRunTime = 0f;

            bool isRunning = me.StateMachine?.GetCurrentStateAs<PlayerEntityRun>() != null;
            float distBehind = (edgeX - my.x) * dirX;
            bool zAligned = Mathf.Abs(bestLand.z - my.z) <= 0.45f;

            if (isRunning && distBehind >= 0.65f && zAligned)
            {
                _mjStage = PitJumpStage.RunUp;
                _mjRunTime = 0.09f;
                input.Move(dirX, 0f, run: true);
                Status = "PitJump-RunUp";
            }
            else if (distBehind >= 1.35f && zAligned)
            {
                _mjStage = PitJumpStage.RunUp;
                input.Move(dirX, 0f, run: true);
                Status = "PitJump-RunUp";
            }
            else
            {
                _mjStage = PitJumpStage.BackUp;
                input.Move(-dirX, 0f, run: false);
                Status = "PitJump-BackUp";
            }
            return true;
        }

        private bool TickMomentumJump(
            SimulationIteration iter,
            PlayerEntity me,
            Vector3 activeGoal,
            float dt,
            ref InputBuilder input)
        {
            _mjTotalTimer += dt;
            _mjStageTimer += dt;
            Vector3 my = me.Position;

            if (me.StateMachine?.GetCurrentStateAs<PlayerEntityFallIntoPit>() != null)
            {
                NotifyFellIntoPit();
                return false;
            }

            if (_mjTotalTimer > 4.2f)
            {
                _mjFailCount++;
                _mjCooldown = 0.55f;
                CancelMomentumJump();
                return false;
            }

            // Abort if goal returned to our side of the pit before takeoff
            if (_mjStage != PitJumpStage.InAir && me.IsGrounded
                && Sign(activeGoal.x - my.x) != _mjDirX && Mathf.Abs(activeGoal.x - my.x) > 1.0f)
            {
                CancelMomentumJump(resetFails: true);
                return false;
            }

            float distBehindEdge = (_mjEdgeX - my.x) * _mjDirX;

            switch (_mjStage)
            {
                case PitJumpStage.BackUp:
                {
                    Status = "PitJump-BackUp";
                    float wantedRunup = _mjFailCount > 0 ? 2.10f : 1.65f;
                    int backDir = -_mjDirX;
                    bool blockedBehind = IsWallAheadX(me, my, backDir)
                        || !IsPointSafe(iter, my + new Vector3(backDir * 0.55f, 0f, 0f), my.y, _mjAllowDoorTriggers, allowDropDown: false);
                    bool zAligned = Mathf.Abs(_mjLandPos.z - my.z) <= 0.35f;

                    if ((distBehindEdge >= wantedRunup && zAligned) || blockedBehind || _mjStageTimer > 0.95f)
                    {
                        _mjStage = PitJumpStage.RunUp;
                        _mjStageTimer = 0f;
                        _mjRunTime = 0f;
                        input.Move(_mjDirX, 0f, run: true);
                        return true;
                    }

                    float mx = distBehindEdge < wantedRunup ? backDir : 0f;
                    float mz = 0f;
                    if (Mathf.Abs(_mjLandPos.z - my.z) > 0.18f)
                    {
                        int zDir = Sign(_mjLandPos.z - my.z);
                        if (!IsWallAheadZ(me, my, zDir) && IsPointSafe(iter, my + new Vector3(0f, 0f, zDir * 0.45f), my.y, _mjAllowDoorTriggers, allowDropDown: false))
                            mz = zDir;
                    }
                    input.Move(mx, mz, run: false);
                    return true;
                }

                case PitJumpStage.RunUp:
                {
                    Status = "PitJump-RunUp";
                    float mz = 0f;
                    if (distBehindEdge > 0.75f && Mathf.Abs(_mjLandPos.z - my.z) > 0.25f)
                    {
                        int zDir = Sign(_mjLandPos.z - my.z);
                        if (!IsWallAheadZ(me, my, zDir) && IsPointSafe(iter, my + new Vector3(0f, 0f, zDir * 0.45f), my.y, _mjAllowDoorTriggers, allowDropDown: false))
                            mz = zDir;
                    }
                    input.Move(_mjDirX, mz, run: true);

                    bool isRunning = me.StateMachine?.GetCurrentStateAs<PlayerEntityRun>() != null;
                    if (isRunning) _mjRunTime += dt;

                    bool pitJustAhead = !IsPointSafe(iter, my + new Vector3(_mjDirX * 0.60f, 0f, 0f), my.y, _mjAllowDoorTriggers, allowDropDown: false);
                    bool atTakeoffLip = distBehindEdge <= 0.62f || pitJustAhead;

                    // Wait >= 0.08s in PlayerEntityRun so PlayerEntityRun.SpecialInput launches lockedX=true at full RunSpeed!
                    if (me.IsGrounded && atTakeoffLip && (_mjRunTime >= 0.08f || distBehindEdge <= 0.25f))
                    {
                        TriggerJump(ref input, holdDuration: 0.55f); // Full-height jump hold!
                        _mjStage = PitJumpStage.InAir;
                        _mjStageTimer = 0f;
                        return true;
                    }

                    if (!me.IsGrounded)
                    {
                        _mjStage = PitJumpStage.InAir;
                        _mjStageTimer = 0f;
                        return true;
                    }

                    if (_mjStageTimer > 1.5f)
                    {
                        _mjFailCount++;
                        _mjCooldown = 0.5f;
                        CancelMomentumJump();
                        return false;
                    }
                    return true;
                }

                case PitJumpStage.InAir:
                {
                    Status = "PitJump-InAir";
                    float mz = Mathf.Abs(_mjLandPos.z - my.z) > 0.25f ? Sign(_mjLandPos.z - my.z) : 0f;
                    input.Move(_mjDirX, mz, run: false);
                    if (!me.IsGrounded && me.Velocity.y > -0.5f)
                    {
                        input.Jump(initialPress: false);
                    }

                    if (_mjStageTimer > 0.18f && me.IsGrounded)
                    {
                        bool crossed = (my.x - _mjEdgeX) * _mjDirX > 0.35f;
                        if (crossed)
                        {
                            _mjFailCount = 0;
                            _mjCooldown = 0.35f;
                        }
                        else
                        {
                            _mjFailCount++;
                            _mjCooldown = 0.50f;
                        }
                        CancelMomentumJump();
                        return false;
                    }

                    if (_mjStageTimer > 1.8f)
                    {
                        _mjFailCount++;
                        CancelMomentumJump();
                        return false;
                    }
                    return true;
                }
            }

            CancelMomentumJump();
            return false;
        }

        // ======================== CLIMABLE LADDER NAVIGATION ========================

        public void TickActiveClimb(PlayerEntity me, Vector3 goal, ref InputBuilder input)
        {
            Vector3 my = me.Position;
            Climable c = me.CurrentClimable;

            int dirV;
            if (_activeLadder != null && _activeLadder == c && _activeLadderDir != 0)
            {
                dirV = _activeLadderDir;
                if (dirV > 0 && goal.y < my.y - 1.35f) { dirV = -1; _activeLadderDir = -1; }
                else if (dirV < 0 && goal.y > my.y + 1.35f) { dirV = 1; _activeLadderDir = 1; }
            }
            else
            {
                dirV = goal.y >= my.y - 0.35f ? 1 : -1;
                _activeLadder = c;
                _activeLadderDir = dirV;
            }

            input.ClearMove();
            input.Hold(dirV > 0 ? PlayerInput.Up : PlayerInput.Down);

            if (c != null && !c.LockPlayerX && c.meshCollider != null)
            {
                Bounds b = c.meshCollider.bounds;
                float clampedX = Mathf.Clamp(goal.x, b.min.x + 0.35f, b.max.x - 0.35f);
                if (Mathf.Abs(clampedX - my.x) > 0.35f)
                    input.MoveX(Sign(clampedX - my.x), run: false);
            }
            Status = dirV > 0 ? "Climb-Up" : "Climb-Down";
        }

        private bool TryNavigateLadder(
            SimulationIteration iter,
            PlayerEntity me,
            Vector3 my,
            Vector3 goal,
            float dt,
            bool allowDoorTriggers,
            ref InputBuilder input)
        {
            if (_ladders == null || _ladders.Length == 0 || me.WeighedDown) return false;

            float dy = goal.y - my.y;
            bool leaderOnLadder = _leaderLadder != null && _leaderLadder.gameObject.activeInHierarchy && _leaderLadder.meshCollider != null;

            int wantDir = 0;
            if (dy > 0.90f) wantDir = 1;
            else if (dy < -0.95f) wantDir = -1;
            else if (leaderOnLadder)
            {
                Bounds lb = _leaderLadder.meshCollider.bounds;
                if (_leaderLadderDir >= 0 && my.y < lb.max.y - 0.8f) wantDir = 1;
                else if (_leaderLadderDir < 0 && my.y > lb.min.y + 0.8f) wantDir = -1;
            }

            if (wantDir == 0) return false;

            if (_activeLadder != null) _ladderCommitTimer -= dt;
            Climable ladder = (_activeLadder != null && _ladderCommitTimer > 0f && _activeLadderDir == wantDir && IsValidLadder(_activeLadder, my, goal, wantDir))
                ? _activeLadder
                : FindBestLadder(my, goal, wantDir);

            if (ladder == null) return false;

            _activeLadder = ladder;
            _activeLadderDir = wantDir;
            _ladderCommitTimer = 5.0f;

            Bounds b = ladder.meshCollider.bounds;
            float playerHeight = me.WorldColliderBounds.extents.y * 2f;
            float mountX = ladder.LockPlayerX
                ? b.center.x
                : Mathf.Clamp(goal.x, b.min.x + 0.25f, b.max.x - 0.25f);

            // Already detected on me.CurrentClimable -> latch directly!
            if (me.CurrentClimable == ladder)
            {
                bool atTop = ladder.IsAtTop(my.y, playerHeight);
                if (wantDir > 0 && !atTop)
                {
                    input.Hold(PlayerInput.Up);
                    Status = "Ladder-MountUp";
                    return true;
                }
                if (wantDir < 0 && atTop)
                {
                    input.Hold(PlayerInput.Down);
                    Status = "Ladder-MountDown";
                    return true;
                }
            }

            float dxMount = mountX - my.x;
            float absDxMount = Mathf.Abs(dxMount);
            bool alignedX = ladder.LockPlayerX
                ? absDxMount <= 0.42f
                : (my.x >= b.min.x + 0.15f && my.x <= b.max.x - 0.15f);

            if (wantDir > 0)
            {
                float frontZ = b.min.z - 0.26f;
                if (!alignedX)
                {
                    Vector3 foot = new Vector3(mountX, my.y, frontZ);
                    if (!IsPointSafe(iter, foot, my.y, allowDoorTriggers, allowDropDown: false))
                        foot = new Vector3(mountX, my.y, my.z);
                    SteerDirectSafe(iter, me, my, foot, dt, allowDoorTriggers, ref input);
                    Status = "Ladder-ToFoot";
                    return true;
                }

                // Walk straight INTO the ladder (+Z toward b.min.z) without Z-wall blocking!
                float dzLadder = b.min.z - my.z;
                int hx = absDxMount > 0.16f ? Sign(dxMount) : 0;
                int vz = dzLadder >= -0.25f ? 1 : -1;
                input.Move(hx, vz, run: false);

                // Hanging ladder whose bottom starts above ground -> jump + hold Up!
                if (b.min.y > my.y + 0.45f && Mathf.Abs(dzLadder) < 0.75f && me.IsGrounded)
                {
                    TriggerJump(ref input, 0.35f);
                    input.Hold(PlayerInput.Up);
                }
                Status = "Ladder-StepInUp";
                return true;
            }
            else
            {
                float topZ = b.min.z + 0.15f;
                if (!alignedX)
                {
                    Vector3 topSpot = new Vector3(mountX, my.y, topZ + 0.25f);
                    if (!IsPointSafe(iter, topSpot, my.y, allowDoorTriggers, allowDropDown: false))
                        topSpot = new Vector3(mountX, my.y, my.z);
                    SteerDirectSafe(iter, me, my, topSpot, dt, allowDoorTriggers, ref input);
                    Status = "Ladder-ToTop";
                    return true;
                }

                float dzTop = topZ - my.z;
                int hx = absDxMount > 0.16f ? Sign(dxMount) : 0;
                int vz = Mathf.Abs(dzTop) > 0.12f ? Sign(dzTop) : -1;
                input.Move(hx, vz, run: false);
                Status = "Ladder-StepInDown";
                return true;
            }
        }

        private void SteerDirectSafe(
            SimulationIteration iter,
            PlayerEntity me,
            Vector3 my,
            Vector3 spot,
            float dt,
            bool allowDoorTriggers,
            ref InputBuilder input)
        {
            float dx = spot.x - my.x;
            float dz = spot.z - my.z;
            int h = Mathf.Abs(dx) > 0.18f ? Sign(dx) : 0;
            int v = Mathf.Abs(dz) > 0.16f ? Sign(dz) : 0;
            bool run = h != 0 && Mathf.Abs(dx) > 2.6f && me.IsGrounded;
            if (!FilterMovementAndPitJump(iter, me, my, spot, dt, allowPitJump: true, allowDoorTriggers, ref h, ref v, ref run, ref input))
            {
                input.Move(h, v, run);
            }
        }

        private bool IsValidLadder(Climable c, Vector3 my, Vector3 goal, int dir)
        {
            if (c == null || !c.gameObject.activeInHierarchy || c.meshCollider == null) return false;
            Bounds b = c.meshCollider.bounds;
            if (b.size.y < 0.5f) return false;

            if (dir > 0)
            {
                if (b.min.y > my.y + 1.5f) return false;
                if (b.max.y < my.y + 0.8f) return false;
                if (c != _leaderLadder && b.max.y > goal.y + 3.5f) return false;
                return true;
            }
            else
            {
                if (Mathf.Abs(b.max.y - my.y) > 1.4f) return false;
                if (b.min.y > my.y - 0.75f) return false;
                return true;
            }
        }

        private Climable FindBestLadder(Vector3 my, Vector3 goal, int dir)
        {
            Climable best = null;
            float bestScore = float.MaxValue;
            for (int i = 0; i < _ladders.Length; i++)
            {
                var c = _ladders[i];
                if (!IsValidLadder(c, my, goal, dir)) continue;
                Bounds b = c.meshCollider.bounds;
                float cx = c.LockPlayerX ? b.center.x : Mathf.Clamp(my.x, b.min.x, b.max.x);
                float distToMe = Mathf.Abs(cx - my.x) + Mathf.Abs(b.min.z - my.z) * 0.5f;
                if (distToMe > 18f && c != _leaderLadder) continue;

                float score = distToMe + Mathf.Abs(cx - goal.x) * 0.6f;
                if (c == _leaderLadder) score -= 8.5f; // Strongly prefer the exact ladder the human is climbing!
                if (score < bestScore)
                {
                    bestScore = score;
                    best = c;
                }
            }
            return best;
        }

        // ======================== NAVMESH & DETOUR HELPERS ========================

        public float PickSafeSidestepZ(SimulationIteration iter, Vector3 fromPos, float preferredSign, bool allowDoorTriggers = false)
        {
            int s1 = preferredSign >= 0f ? 1 : -1;
            int s2 = -s1;
            if (IsPointSafe(iter, fromPos + new Vector3(0f, 0f, s1 * 0.90f), fromPos.y, allowDoorTriggers) && !IsWallAheadZ(null, fromPos, s1))
                return s1;
            if (IsPointSafe(iter, fromPos + new Vector3(0f, 0f, s2 * 0.90f), fromPos.y, allowDoorTriggers) && !IsWallAheadZ(null, fromPos, s2))
                return s2;
            return 0f;
        }

        public float PickSafeEvadeX(SimulationIteration iter, Vector3 fromPos, float awayFromX, bool allowDoorTriggers = false)
        {
            int s1 = fromPos.x >= awayFromX ? 1 : -1;
            int s2 = -s1;
            if (IsPointSafe(iter, fromPos + new Vector3(s1 * 1.0f, 0f, 0f), fromPos.y, allowDoorTriggers) && !IsWallAheadX(null, fromPos, s1))
                return s1;
            if (IsPointSafe(iter, fromPos + new Vector3(s2 * 1.0f, 0f, 0f), fromPos.y, allowDoorTriggers) && !IsWallAheadX(null, fromPos, s2))
                return s2;
            return 0f;
        }

        private int PickClearZDetour(SimulationIteration iter, PlayerEntity me, Vector3 my, int blockedDirX, Vector3 goal, bool allowDoorTriggers, bool allowDropDown)
        {
            int prefZ = goal.z >= my.z ? 1 : -1;
            float sPlus = ScoreZLane(iter, me, my, blockedDirX, 1, allowDoorTriggers, allowDropDown) + (prefZ == 1 ? 0.35f : 0f);
            float sMinus = ScoreZLane(iter, me, my, blockedDirX, -1, allowDoorTriggers, allowDropDown) + (prefZ == -1 ? 0.35f : 0f);
            if (sPlus <= 0f && sMinus <= 0f) return 0;
            return sPlus >= sMinus ? 1 : -1;
        }

        private float ScoreZLane(SimulationIteration iter, PlayerEntity me, Vector3 my, int blockedDirX, int zDir, bool allowDoorTriggers, bool allowDropDown)
        {
            if (IsWallAheadZ(me, my, zDir)) return -1f;
            if (!IsPointSafe(iter, my + new Vector3(0f, 0f, zDir * 0.50f), my.y, allowDoorTriggers, allowDropDown)) return -1f;

            float score = 0.5f;
            for (float dz = 0.75f; dz <= 2.1f; dz += 0.65f)
            {
                Vector3 shifted = my + new Vector3(0f, 0f, zDir * dz);
                if (!IsPointSafe(iter, shifted, my.y, allowDoorTriggers, allowDropDown)) break;
                score += 0.25f;
                Vector3 fwd = shifted + new Vector3(blockedDirX * 0.85f, 0f, 0f);
                if (IsPointSafe(iter, fwd, my.y, allowDoorTriggers, allowDropDown) && !IsWallAheadX(me, shifted, blockedDirX))
                {
                    score += 2.0f / dz;
                    break;
                }
            }
            return score;
        }

        private Vector3 ComputeWaypoint(Vector3 myPos, Vector3 goal, float dt, ref bool wantJump, ref bool wantClimb)
        {
            _repathTimer -= dt;
            bool goalMoved = (goal - _lastGoal).sqrMagnitude > 0.40f;
            int areaMask = _navAreaMask > 0 ? _navAreaMask : NavMesh.AllAreas;

            if (_repathTimer <= 0f || goalMoved || !_hasValidPath)
            {
                _repathTimer = 0.22f;
                _lastGoal = goal;

                Vector3 startSample = myPos;
                Vector3 endSample = goal;
                if (NavMesh.SamplePosition(myPos, out NavMeshHit sh, 2.2f, areaMask))
                    startSample = sh.position;
                if (NavMesh.SamplePosition(goal, out NavMeshHit eh, 2.8f, areaMask))
                    endSample = eh.position;

                if (NavMesh.CalculatePath(startSample, endSample, areaMask, _path)
                    && _path.corners != null && _path.corners.Length >= 2)
                {
                    _corners = _path.corners;
                    _cornerIndex = 1;
                    _hasValidPath = true;
                }
                else
                {
                    _corners = Array.Empty<Vector3>();
                    _cornerIndex = 0;
                    _hasValidPath = false;
                }
            }

            if (!_hasValidPath || _corners.Length == 0)
                return goal;

            while (_cornerIndex < _corners.Length - 1)
            {
                Vector3 cur = _corners[_cornerIndex];
                if (Mathf.Abs(myPos.x - cur.x) <= 0.35f && Mathf.Abs(myPos.z - cur.z) <= 0.28f && Mathf.Abs(myPos.y - cur.y) <= 0.65f)
                {
                    Vector3 next = _corners[_cornerIndex + 1];
                    int linkArea = FindOffMeshLinkArea(cur, next);
                    if (linkArea >= 0)
                    {
                        if (linkArea == _jumpArea) wantJump = true;
                        else if (linkArea == _climbArea) wantClimb = true;
                    }
                    else if (next.y - cur.y > 0.45f)
                    {
                        wantJump = true;
                    }
                    _cornerIndex++;
                }
                else
                {
                    break;
                }
            }

            return _cornerIndex < _corners.Length ? _corners[_cornerIndex] : goal;
        }

        private int FindOffMeshLinkArea(Vector3 a, Vector3 b)
        {
            if (_offMeshLinks == null) return -1;
            for (int i = 0; i < _offMeshLinks.Length; i++)
            {
                var link = _offMeshLinks[i];
                if (link == null || !link.activated || link.startTransform == null || link.endTransform == null) continue;
                Vector3 s = link.startTransform.position;
                Vector3 e = link.endTransform.position;
                if ((CloseXZ(s, a, 0.35f) && CloseXZ(e, b, 0.35f)) ||
                    (link.biDirectional && CloseXZ(e, a, 0.35f) && CloseXZ(s, b, 0.35f)))
                {
                    return link.area;
                }
            }
            return -1;
        }

        private static bool CloseXZ(Vector3 a, Vector3 b, float tol) =>
            Mathf.Abs(a.x - b.x) <= tol && Mathf.Abs(a.z - b.z) <= tol;

        private void UpdateStuckDetector(
            SimulationIteration iter,
            PlayerEntity me,
            Vector3 myPos,
            float distToGoal,
            float dt,
            bool allowDoorTriggers,
            ref InputBuilder input)
        {
            if (distToGoal < 0.85f || _mjStage != PitJumpStage.None || _activeLadder != null || me.IsClimbing || !me.IsGrounded)
            {
                _stuckAccum = 0f;
                _stuckCheckTimer = 0f;
                _stuckRefPos = myPos;
                return;
            }

            _stuckCheckTimer += dt;
            if (_stuckCheckTimer >= 0.55f)
            {
                float moved = Vector2.Distance(new Vector2(myPos.x, myPos.z), new Vector2(_stuckRefPos.x, _stuckRefPos.z));
                if (moved < 0.10f)
                    _stuckAccum += 0.55f;
                else
                    _stuckAccum = 0f;

                _stuckRefPos = myPos;
                _stuckCheckTimer = 0f;

                if (_stuckAccum >= 1.1f && _unstuckTimer <= 0f)
                {
                    int safeZ = (int)PickSafeSidestepZ(iter, myPos, (_stuckAccum > 2.0f ? -1f : 1f), allowDoorTriggers);
                    _unstuckZ = safeZ;
                    _unstuckX = safeZ == 0 ? (int)PickSafeEvadeX(iter, myPos, myPos.x - 1f, allowDoorTriggers) : 0;
                    _unstuckTimer = 0.42f;
                    if (!allowDoorTriggers) TriggerJump(ref input, 0.26f);
                }
            }
        }

        private static int Sign(float v) => v >= 0f ? 1 : -1;
    }
}
