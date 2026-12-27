using Client.Main.Controllers;
using Client.Main.Controls;
using Client.Main.Core.Utilities;
using Client.Main.Graphics;
using Client.Main.Models;
using Client.Main.Objects.Monsters;
using Client.Main.Objects.Player;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace Client.Main.Objects
{
    public abstract class WalkerObject : ModelObject
    {
        protected override bool RequiresPerFrameAnimation => true;

        // Fields: rotation and movement
        private Vector3 _targetAngle;
        private Direction _direction;
        private Vector2 _location;
        private Vector3 _cachedTargetPosition;
        private bool _targetPositionDirty = true;
        private bool _pendingTerrainSnap;
        protected Queue<Vector2> _currentPath;   // FIFO – cheaper removal than List.RemoveAt(0)
        private const int ServerWalkStepLimit = 15;
        private List<Vector2> _remainingPath;
        private int _nextSegmentOffset;
        private bool _awaitingPath;
        private uint _moveRequestVersion;
        internal uint MoveRequestVersion => _moveRequestVersion;
        private CancellationTokenSource _pathRequestCancellation;

        public static int LastPathLength { get; private set; }
        public static double LastPathApplyMs { get; private set; }
        public static double LastPathQueueMs { get; private set; }
        public static double LastPathFacingMs { get; private set; }
        public static double LastPathBuildDirectionsMs { get; private set; }
        public static double LastPathSendScheduleMs { get; private set; }

    private readonly MainPlayerCameraController _mainPlayerCameraController = new();
    /// <summary>Showcase camera (inventory open in a safe zone), see <see cref="MainPlayerCameraController.Showcase"/>.</summary>
    public bool CameraShowcase
    {
        get => _mainPlayerCameraController.Showcase;
        set => _mainPlayerCameraController.Showcase = value;
    }

    public bool MouseScrollToZoom
    {
        get => _mainPlayerCameraController.MouseScrollToZoom;
        set => _mainPlayerCameraController.MouseScrollToZoom = value;
    }


        private const float RotationSpeed = 10f;
        private const float RotationEase = 14f;
        // How far before a tile's centre a walker turns towards the next tile of its path (tiles are 100 wide).
        private const float PathCornerRadius = 45f;
        // How fast the walking direction may turn (rad/s): at walking speed this bends corners into ~40 unit arcs.
        private const float PathTurnRate = 7.5f;
        private Vector2 _walkDirection;

        private static Vector2 TurnTowards(Vector2 from, Vector2 to, float maxAngle)
        {
            float a = MathF.Atan2(from.Y, from.X);
            float b = MathF.Atan2(to.Y, to.X);
            float diff = MathHelper.WrapAngle(b - a);
            // A reversal (new order behind the walker) turns at once instead of circling.
            if (MathF.Abs(diff) > MathHelper.PiOver2 + 0.3f)
                return to;
            float angle = a + MathHelper.Clamp(diff, -maxAngle, maxAngle);
            return new Vector2(MathF.Cos(angle), MathF.Sin(angle));
        }
        private int _previousActionForSound = -1;
        private bool _serverControlledAnimation = false;
        private const byte DebuffPoison = 55;
        private const byte DebuffFreeze = 56;
        private static readonly Color DebuffTintNone = Color.White;
        private static readonly Color DebuffTintIce = new Color(150, 175, 220, 255);
        private static readonly Color DebuffTintPoison = new Color(145, 205, 145, 255);
        private Color _activeDebuffTint = DebuffTintNone;
        private Color _temporaryDebuffTint = DebuffTintNone;
        private double _temporaryDebuffTintUntilMs;
        private double _nextDebuffTintCheckMs;
        private const double DebuffTintCheckIntervalMs = 100d;

        // Properties
        public bool IsMainWalker => World is WalkableWorldControl walkableWorld && walkableWorld.Walker == this;

        public Vector2 Location
        {
            get => _location;
            set
            {
                // An absolute position update (ObjectMoved) supersedes a queued walk.
                if (_movementIntent || value != _location)
                    CancelMovement();
                OnLocationChanged(_location, value);
            }
        }

        public float ExtraHeight { get; set; }

        public Direction Direction
        {
            get => _direction;
            set
            {
                if (_direction != value)
                {
                    _direction = value;
                    OnDirectionChanged();
                }
            }
        }

        public Vector3 TargetPosition
        {
            get
            {
                if (!_targetPositionDirty)
                    return _cachedTargetPosition;

                var x = Location.X * Constants.TERRAIN_SCALE + 0.5f * Constants.TERRAIN_SCALE;
                var y = Location.Y * Constants.TERRAIN_SCALE + 0.5f * Constants.TERRAIN_SCALE;
                var z = World is null ? 0 : World.Terrain.RequestTerrainHeight(x, y);
                _cachedTargetPosition = new Vector3(x, y, z);
                _targetPositionDirty = false;
                return _cachedTargetPosition;
            }
        }

        public Vector3 MoveTargetPosition { get; set; }

        // A server relocation is not a walk onto a gate in the current world.
        internal void SetServerLocation(Vector2 location, Direction direction)
        {
            CancelMovement();
            _location = location;
            Direction = direction;
            SnapFacingToDirection();
            InvalidateTerrainTarget();
        }

        /// <summary>
        /// Invalidates the cached world-space target. The cache depends on the current
        /// terrain and must not survive a world transition even when the tile coordinates
        /// stay unchanged.
        /// </summary>
        internal void InvalidateTerrainTarget()
        {
            _targetPositionDirty = true;
            _pendingTerrainSnap = true;
        }

        /// <summary>
        /// Snaps the walker to the current world's terrain immediately. Teleports and map
        /// changes must not use the interpolation path because the previous world's Z value
        /// can otherwise remain visible until the first movement update.
        /// </summary>
        internal void SnapToTerrainHeight(bool updateCamera = true)
        {
            if (World == null)
            {
                _targetPositionDirty = true;
                _pendingTerrainSnap = true;
                return;
            }

            // Preview/cinematic worlds place walkers directly in world space. Applying the
            // tile-based terrain position there moves actors (for example character selection)
            // away from their authored display position on the first update.
            if (World is not WalkableWorldControl walkableWorld)
            {
                _pendingTerrainSnap = false;
                return;
            }

            if (walkableWorld.Terrain?.Status != GameControlStatus.Ready)
            {
                _targetPositionDirty = true;
                _pendingTerrainSnap = true;
                return;
            }

            _targetPositionDirty = true;
            _pendingTerrainSnap = false;
            Vector3 terrainTarget = TargetPosition;
            float heightOffset = ExtraHeight + walkableWorld.ExtraHeight;

            MoveTargetPosition = terrainTarget;
            _walkDirection = Vector2.Zero;
            Position = new Vector3(terrainTarget.X, terrainTarget.Y, terrainTarget.Z + heightOffset);

            if (updateCamera && IsMainWalker)
                _mainPlayerCameraController.Apply(MoveTargetPosition);
        }

        public float MoveSpeed { get; set; } = Constants.MOVE_SPEED;
        public bool IsMoving => Vector3.DistanceSquared(MoveTargetPosition, TargetPosition) > 0.0001f;

        protected internal override bool AnimateEveryFrame => IsMainWalker || base.AnimateEveryFrame;

        internal int ResolvePoseStride(Camera camera, bool crowded)
        {
            if (IsMainWalker || IsMouseHover || IsOneShotPlaying)
                return 1;

            // Focus distance protects characters next to the hero, even when the
            // camera is zoomed out. Keep large silhouettes smooth when zoomed in.
            var offset = WorldPosition.Translation - camera.Target;
            float distanceSq = offset.X * offset.X + offset.Y * offset.Y;
            float tileSq = Constants.TERRAIN_SCALE * Constants.TERRAIN_SCALE;
            float nearTiles = crowded ? 3f : 5f;
            if (distanceSq <= nearTiles * nearTiles * tileSq ||
                !IsSmallOnScreen(camera, (crowded ? 185f : 140f) + (AnimationUpdateStride > 1 ? 15f : 0f)))
                return 1;

            if (distanceSq > 14f * 14f * tileSq) return 6;
            return distanceSq > 8f * 8f * tileSq ? 4 : 2;
        }
        public new ushort NetworkId { get; set; }
        internal Client.Main.Core.Models.ScopeObject ScopeEntry { get; set; }

        public ushort idanim = 0;

        // Public Methods
        protected readonly AnimationController _animationController;
        private double _lastAnimControllerTotalSeconds; // TotalGameTime at last AnimationController update

        public bool IsOneShotPlaying => _animationController?.IsOneShotPlaying ?? false;

        public bool IsAttackOrSkillAnimationPlaying()
        {
            if (!IsOneShotPlaying)
                return false;

            var type = _animationController.GetAnimationType((ushort)CurrentAction);
            return type == AnimationType.Attack || type == AnimationType.Skill;
        }

        internal void NotifyOneShotAnimationCompleted()
        {
            _animationController.NotifyAnimationCompleted();
        }

        protected WalkerObject()
        {
            _animationController = new AnimationController(this);
            UseSunLight = false; // Characters (players/NPCs/monsters) rely on dynamic lights only, no sun-tint
            RenderShadow = true; // All walkers (players, NPCs, monsters) should cast shadows
            BoundingBoxLocal = new BoundingBox(new Vector3(-40, -40, 0), new Vector3(40, 40, 180));
        }

        public new virtual async Task Load()
        {
            MoveTargetPosition = Vector3.Zero;
            _walkDirection = Vector2.Zero;
            _targetPositionDirty = true;
            _mainPlayerCameraController.Initialize();

            await base.Load();
        }

        public void Reset()
        {
            CancelMovement();
            MoveTargetPosition = Vector3.Zero;
            _walkDirection = Vector2.Zero;
            _targetPositionDirty = true;
            _nextDebuffTintCheckMs = 0d;

            // Reset animation state to clear any stuck death animations
            _animationController?.Reset();
        }

        /// <summary>
        /// Immediately stops any ongoing movement for this walker.
        /// Clears the current path and locks the movement target to the
        /// current world position so the object stays exactly where it is.
        /// The logical <see cref="Location"/> is also synchronized without
        /// triggering direction changes.
        /// </summary>
        public void StopMovement()
        {
            CancelMovement();

            // Both movement targets must agree, even when stopped between tile centres.
            float heightOffset = ExtraHeight + (World is WalkableWorldControl world ? world.ExtraHeight : 0f);
            MoveTargetPosition = Position - Vector3.UnitZ * heightOffset;
            _cachedTargetPosition = MoveTargetPosition;
            _targetPositionDirty = false;
            _walkDirection = Vector2.Zero;

            // Update the logical tile position without invoking OnLocationChanged
            _location = new Vector2(
                (int)(Position.X / Constants.TERRAIN_SCALE),
                (int)(Position.Y / Constants.TERRAIN_SCALE));

            // Align target angle with current rotation to prevent snapping
            _targetAngle = Angle;
        }

        public void OnDirectionChanged()
        {
            if (World is WalkableWorldControl)
            {
                // While walking the facing follows the actual walking direction; the tile direction (one of 8) would
                // pull it a few degrees aside at every tile.
                if (_walkDirection != Vector2.Zero && Constants.SMOOTH_PATH_CORNERS)
                    return;
                _targetAngle = _direction.ToAngle();
            }
            else
                Angle = _direction.ToAngle();
        }

        public override void Update(GameTime gameTime)
        {
            if (_pendingTerrainSnap && World?.Terrain?.Status == GameControlStatus.Ready)
                SnapToTerrainHeight(updateCamera: false);

            if (Status != GameControlStatus.Ready || World == null || !Visible)
            {
                base.Update(gameTime);
                return;
            }

            UpdateDebuffTint(gameTime.TotalGameTime.TotalMilliseconds);
            base.Update(gameTime);

            float controllerDelta;
            double totalSeconds = gameTime.TotalGameTime.TotalSeconds;
            if (_lastAnimControllerTotalSeconds > 0)
                controllerDelta = (float)(totalSeconds - _lastAnimControllerTotalSeconds);
            else
                controllerDelta = (float)gameTime.ElapsedGameTime.TotalSeconds;
            _lastAnimControllerTotalSeconds = totalSeconds;

            _animationController?.Update(controllerDelta);

            // --- animation test ---
            // if (IsMainWalker)
            // {
            //     KeyboardState currentKeyboardState = Keyboard.GetState();
            //     if (currentKeyboardState.IsKeyDown(Keys.A) && _previousKeyboardState_WalkerTest.IsKeyUp(Keys.A))
            //     {
            //         idanim += 1;
            //         Debug.WriteLine($"[WALKER_ANIM_TEST] Key 'A' pressed. Changing animation to ID: {idanim}");
            //         PlayAction((ushort)idanim);
            //     }

            //     if (currentKeyboardState.IsKeyDown(Keys.B) && _previousKeyboardState_WalkerTest.IsKeyUp(Keys.B)) 
            //     {
            //         idanim -= 1;
            //         Debug.WriteLine($"[WALKER_ANIM_TEST] Key 'A' pressed. Changing animation to ID: {idanim}");
            //         PlayAction((ushort)idanim);
            //     }
            //     _previousKeyboardState_WalkerTest = currentKeyboardState;
            // }
            // -----------------------------------------


            if (IsMainWalker)
                HandleMouseInput();

            AdvanceMovement(gameTime);

            if (CurrentAction != _previousActionForSound)
            {
                if (this is MonsterObject)
                {
                    // Monster-specific sound methods are called in PlayAction
                }
                _previousActionForSound = CurrentAction;
            }
        }

        internal virtual void UpdateOutsideView(GameTime gameTime)
        {
            if (_pendingTerrainSnap && World?.Terrain?.Status == GameControlStatus.Ready)
                SnapToTerrainHeight(updateCamera: false);

            if (_currentPath is { Count: > 0 } || IsMoving)
                AdvanceMovement(gameTime);
        }

        private void AdvanceMovement(GameTime gameTime)
        {
            BeforeUpdatePosition(gameTime);
            UpdatePosition(gameTime);

            if (_currentPath is { Count: > 0 } && !IsMoving)
                MoveTowards(_currentPath.Dequeue(), gameTime);
        }

        /// <summary>
        /// Plays the specified action using the centralized animation controller.
        /// </summary>
        public void PlayAction(ushort actionIndex, bool fromServer = false)
        {
            TryPlayAction(actionIndex, fromServer);
        }

        protected bool TryPlayAction(ushort actionIndex, bool fromServer)
        {
            if (!_animationController.TryPlayAnimation(actionIndex, fromServer))
                return false;

            if (this is PlayerObject { IsDead: true } && (_movementIntent || IsMoving))
                StopMovement();

            // If we re-trigger a one-shot while already in the same action, restart it.
            // This avoids "stuck" or jittery attacks/skills at low FPS / packet bursts.
            if (_priorActionIndex == actionIndex)
            {
                var kind = _animationController.GetAnimationType(actionIndex);
                if (kind is AnimationType.Attack or AnimationType.Skill or AnimationType.Emote or AnimationType.Appear)
                {
                    _animTime = 0.0;
                }
            }

            _serverControlledAnimation = fromServer;
            return true;
        }

        // Overload for backward compatibility
        public void PlayAction(ushort actionIndex)
        {
            PlayAction(actionIndex, false);
        }

        protected bool CanMove => !IsDisposeRequested && this.IsAlive() &&
            this is not PlayerObject { IsDead: true } && this is not MonsterObject { IsDead: true } &&
            (!IsMainWalker || MuGame.Network?.GetCharacterState()?.IsTeleporting != true);

        public virtual void MoveTo(Vector2 targetLocation, bool sendToServer = true, bool usePathfinding = true)
        {
            if (World == null || !CanMove)
                return;

            if (targetLocation == Location)
            {
                if (sendToServer || _movementIntent)
                    CancelMovement();
                return;
            }

            uint requestVersion = BeginMovement();
            UpdateFacingFromVector(targetLocation - Location);

            if (this is PlayerObject player)
                player.OnPlayerMoved();

            Vector2 startPos = new((int)Location.X, (int)Location.Y);
            WorldControl currentWorld = World;

            if (!usePathfinding)
            {
                var path = Pathfinding.BuildDirectPath(startPos, targetLocation);
                ApplyPathOnMainThread(path, sendToServer, currentWorld, startPos, requestVersion);
                return;
            }

            var cancellation = new CancellationTokenSource();
            _pathRequestCancellation = cancellation;
            _ = ComputePathAsync(
                startPos,
                targetLocation,
                sendToServer,
                currentWorld,
                requestVersion,
                cancellation);
        }

        // A server walk covers at most 15 steps; this budget finds any detour of that length and bounds the cost of
        // an unreachable target.
        private const int ServerWalkSearchNodes = 2048;
        // Farther than this from the walk's source tile the visual position has lost track of the server: resync.
        private const int ServerWalkResyncTiles = 3;

        /// <summary>
        /// Walk of another object reported by the server (ObjectWalked). ReceiveMoveCharacter follows the server path
        /// tile by tile; walking a straight line to the target instead crosses walls whenever the server path bends.
        /// The path is rebuilt around blocked tiles here, synchronously and with a bounded search.
        /// </summary>
        public void MoveFromServerWalk(Vector2 target, Vector2? source = null)
        {
            if (World == null || !CanMove)
                return;

            if (source.HasValue)
            {
                Vector2 s = source.Value;
                float drift = MathF.Max(MathF.Abs((int)Location.X - s.X), MathF.Abs((int)Location.Y - s.Y));
                if (drift > ServerWalkResyncTiles)
                    Location = s;
            }

            if (target == Location)
            {
                CancelMovement();
                return;
            }

            uint requestVersion = BeginMovement();
            Vector2 startPos = new((int)Location.X, (int)Location.Y);

            List<Vector2> path = Pathfinding.IsDirectPathWalkable(startPos, target, World)
                ? Pathfinding.BuildDirectPath(startPos, target)
                : Pathfinding.FindPath(startPos, target, World, CancellationToken.None, ServerWalkSearchNodes)
                  ?? Pathfinding.BuildDirectPath(startPos, target);
            ApplyPathOnMainThread(path, sendToServer: false, World, startPos, requestVersion);
        }

        private async Task ComputePathAsync(
            Vector2 startPos,
            Vector2 targetLocation,
            bool sendToServer,
            WorldControl expectedWorld,
            uint requestVersion,
            CancellationTokenSource cancellation)
        {
            CancellationToken token = cancellation.Token;
            try
            {
                List<Vector2> path = await Pathfinding.FindPathAsync(
                    startPos,
                    targetLocation,
                    expectedWorld,
                    token).ConfigureAwait(false);

                if (token.IsCancellationRequested)
                    return;

                if ((path == null || path.Count == 0) && !sendToServer)
                    path = Pathfinding.BuildDirectPath(startPos, targetLocation);

                byte[] preparedDirections = sendToServer
                    ? BuildServerDirections(path, startPos)
                    : null;

                MuGame.ScheduleOnMainThread(
                    () =>
                    {
                        if (!token.IsCancellationRequested)
                        {
                            ApplyPathOnMainThread(
                                path,
                                sendToServer,
                                expectedWorld,
                                startPos,
                                requestVersion,
                                preparedDirections);
                        }
                    },
                    MainThreadDispatcher.WorkPriority.High,
                    $"ComputePathAsync.ApplyPath[{path?.Count ?? 0}]");
            }
            catch (OperationCanceledException)
            {
                // A newer movement request superseded this path.
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[WalkerObject] Pathfinding failed: {ex}");
                MuGame.ScheduleOnMainThread(() =>
                    ApplyPathOnMainThread(null, sendToServer, expectedWorld, startPos, requestVersion));
            }
            finally
            {
                if (ReferenceEquals(Interlocked.CompareExchange(
                        ref _pathRequestCancellation,
                        null,
                        cancellation),
                    cancellation))
                {
                    cancellation.Dispose();
                }
            }
        }

        protected uint BeginMovement()
        {
            CancelMovement();
            _awaitingPath = true;
            _movementIntent = true;
            return _moveRequestVersion;
        }

        internal void CancelApproach(uint requestVersion)
        {
            // Finish the current tile, but never cancel a newer order.
            if (_movementIntent && _moveRequestVersion == requestVersion)
                CancelMovement();
        }

        protected virtual void CancelMovement()
        {
            // A completed worker can already have released its token and posted a main-thread callback.
            unchecked { _moveRequestVersion++; }
            _currentPath?.Clear();
            _remainingPath = null;
            _awaitingPath = false;
            _movementIntent = false;
            var previous = Interlocked.Exchange(ref _pathRequestCancellation, null);
            if (previous == null)
                return;

            try
            {
                previous.Cancel();
            }
            finally
            {
                previous.Dispose();
            }
        }

        protected void ApplyPathOnMainThread(
            List<Vector2> path,
            bool sendToServer,
            WorldControl expectedWorld,
            Vector2 pathStart,
            uint requestVersion,
            byte[] preparedDirections = null,
            int offset = 0)
        {
            if (requestVersion != _moveRequestVersion || Status == GameControlStatus.Disposed ||
                World != expectedWorld)
                return;

            _awaitingPath = false;
            if (expectedWorld == null || MuGame.Instance?.ActiveScene?.World != expectedWorld ||
                !CanMove || path == null || offset >= path.Count || Location != pathStart)
            {
                CancelMovement();
                return;
            }

            long applyStarted = Stopwatch.GetTimestamp();
            long queueStarted = applyStarted;
            bool publish = sendToServer && IsMainWalker;
            int end = publish ? Math.Min(path.Count, offset + ServerWalkStepLimit) : path.Count;
            _remainingPath = end < path.Count ? path : null;
            _nextSegmentOffset = end;
            _currentPath ??= new Queue<Vector2>(Math.Max(16, end - offset));
            _currentPath.Clear();
            _currentPath.EnsureCapacity(end - offset);
            for (int i = offset; i < end; i++)
                _currentPath.Enqueue(path[i]);
            LastPathQueueMs = Stopwatch.GetElapsedTime(queueStarted).TotalMilliseconds;

            long facingStarted = Stopwatch.GetTimestamp();
            UpdateFacingFromVector(path[offset] - Location);
            LastPathFacingMs = Stopwatch.GetElapsedTime(facingStarted).TotalMilliseconds;

            LastPathBuildDirectionsMs = 0d;
            LastPathSendScheduleMs = 0d;
            if (publish)
            {
                long directionsStarted = Stopwatch.GetTimestamp();
                preparedDirections ??= BuildServerDirections(path, pathStart, offset);
                LastPathBuildDirectionsMs = Stopwatch.GetElapsedTime(directionsStarted).TotalMilliseconds;

                if (preparedDirections.Length != end - offset)
                {
                    CancelMovement();
                    return;
                }

                // Submit in movement order before a new command can replace this segment.
                long sendScheduleStarted = Stopwatch.GetTimestamp();
                _ = SendWalkDirectionsToServerSafelyAsync(preparedDirections, pathStart, expectedWorld, requestVersion);
                LastPathSendScheduleMs = Stopwatch.GetElapsedTime(sendScheduleStarted).TotalMilliseconds;
            }

            LastPathLength = path.Count;
            LastPathApplyMs = Stopwatch.GetElapsedTime(applyStarted).TotalMilliseconds;
        }

        public void FaceTowards(Vector2 targetLocation, bool immediate = false)
        {
            UpdateFacingFromVector(targetLocation - Location, immediate);
        }

        /// <summary>
        /// o->Angle[2] = CreateAngle2D(o->Position, target->Position): continuous facing to another object's world
        /// position (not one of the 8 tile directions).
        /// </summary>
        public void FaceTowardsObject(WorldObject target, bool immediate = false)
        {
            Vector3 from = WorldPosition.Translation;
            Vector3 to = target.WorldPosition.Translation;
            UpdateFacingFromVector(new Vector2(to.X - from.X, to.Y - from.Y), immediate);
        }

        /// <summary>Sets the facing (yaw, degrees, C++ o->Angle[2]) at once.</summary>
        public void SetFacingYawDegrees(float yawDegrees) => SetFacingAngleZ(MathHelper.ToRadians(yawDegrees), immediate: true);

        /// <summary>ReceiveAction: c->Object.Angle[2] = (Angle - 1) * 45 is applied at once, not eased.</summary>
        public void SnapFacingToDirection()
        {
            Vector3 angle = _direction.ToAngle();
            SetFacingAngleZ(angle.Z, immediate: true);
        }

        private static byte[] BuildServerDirections(List<Vector2> path, Vector2 startPos, int offset = 0)
        {
            if (path == null || path.Count == 0)
                return Array.Empty<byte>();

            static byte GetClientDirectionCode(Vector2 from, Vector2 to)
            {
                int dx = (int)(to.X - from.X);
                int dy = (int)(to.Y - from.Y);
                return (dx, dy) switch
                {
                    (-1, 0) => 0,
                    (-1, 1) => 1,
                    (0, 1) => 2,
                    (1, 1) => 3,
                    (1, 0) => 4,
                    (1, -1) => 5,
                    (0, -1) => 6,
                    (-1, -1) => 7,
                    _ => 0xFF
                };
            }

            int count = Math.Min(path.Count - offset, ServerWalkStepLimit);
            var result = new byte[count];
            var directionMap = MuGame.Network?.GetDirectionMap();
            Vector2 current = startPos;
            int written = 0;

            for (int i = 0; i < count; i++)
            {
                Vector2 step = path[offset + i];
                byte clientDirection = GetClientDirectionCode(current, step);
                if (clientDirection > 7)
                    break;

                result[written++] = directionMap != null &&
                    directionMap.TryGetValue(clientDirection, out byte serverDirection)
                        ? serverDirection
                        : clientDirection;
                current = step;
            }

            if (written == result.Length)
                return result;
            if (written == 0)
                return Array.Empty<byte>();

            Array.Resize(ref result, written);
            return result;
        }

        private async Task SendWalkDirectionsToServerSafelyAsync(
            byte[] directions, Vector2 startPos, WorldControl expectedWorld, uint requestVersion)
        {
            var network = MuGame.Network;
            if (network == null || network.CurrentState == Core.Client.ClientConnectionState.Initial)
                return;

            if (await network.SendWalkRequestAsync((byte)startPos.X, (byte)startPos.Y, directions).ConfigureAwait(false))
                return;

            // Failure of an older segment must never cancel a newer order or a different world.
            void StopFailedWalk()
            {
                if (requestVersion == _moveRequestVersion && World == expectedWorld && IsMainWalker &&
                    Status != GameControlStatus.Disposed && ReferenceEquals(network, MuGame.Network))
                    StopMovement();
            }

            if (MuGame.IsMainThread)
                StopFailedWalk();
            else
                MuGame.ScheduleOnMainThread(StopFailedWalk, MainThreadDispatcher.WorkPriority.High);
        }

        // Private Methods
        protected virtual void OnLocationChanged(Vector2 oldLocation, Vector2 newLocation)
        {
            if (oldLocation == newLocation) return;
            _location = new Vector2((int)newLocation.X, (int)newLocation.Y);
            _targetPositionDirty = true;

            if (oldLocation == Vector2.Zero)
                return;

            // Use helper that already maps delta → Direction enum
            Direction = DirectionExtensions.GetDirectionFromMovementDelta(
                            (int)(newLocation.X - oldLocation.X),
                            (int)(newLocation.Y - oldLocation.Y));
        }

        public void UpdatePosition(GameTime gameTime)
        {
            if (World is not WalkableWorldControl walkableWorld)
                return;

            UpdateMoveTargetPosition(gameTime);

            // Wait for the last tile centre before publishing the next packet from that tile.
            if (_remainingPath != null && _currentPath.Count == 0 && !IsMoving)
            {
                ApplyPathOnMainThread(_remainingPath, true, walkableWorld, _remainingPath[_nextSegmentOffset - 1],
                    _moveRequestVersion, offset: _nextSegmentOffset);
            }

            float worldExtraHeight = walkableWorld.ExtraHeight;
            float deltaTime = (float)gameTime.ElapsedGameTime.TotalSeconds;

            if (_targetAngle != Angle)
            {
                float localDeltaTime = deltaTime;
                Vector3 angleDifference = _targetAngle - Angle;
                angleDifference.Z = MathHelper.WrapAngle(angleDifference.Z);

                // Eases into the new facing (fast at first, gently at the end) instead of turning at a constant speed
                // and stopping dead; still no faster than RotationSpeed.
                float maxStep = RotationSpeed * localDeltaTime;
                float eased = angleDifference.Z * (1f - MathF.Exp(-RotationEase * localDeltaTime));
                float stepZ = MathHelper.Clamp(eased, -maxStep, maxStep);

                Angle = new Vector3(Angle.X, Angle.Y, Angle.Z + stepZ);

                if (Math.Abs(angleDifference.Z) <= 0.002f)
                    Angle = new Vector3(Angle.X, Angle.Y, _targetAngle.Z);
            }

            float targetHeight =
                MoveTargetPosition.Z +
                worldExtraHeight +
                ExtraHeight;
            float interpolationFactor = 15f * deltaTime;
            float newZ = MathHelper.Lerp(Position.Z, targetHeight, interpolationFactor);

            Position = new Vector3(MoveTargetPosition.X, MoveTargetPosition.Y, newZ);
        }


        private void UpdateMoveTargetPosition(GameTime time)
        {
            Vector3 targetPosition = TargetPosition;

            if (MoveTargetPosition == Vector3.Zero)
            {
                MoveTargetPosition = targetPosition;
                UpdateCameraPosition(MoveTargetPosition);
                return;
            }

            Vector3 remaining = targetPosition - MoveTargetPosition;
            float remainingDistanceSq = remaining.LengthSquared();
            if (remainingDistanceSq <= 0.0001f)
            {
                _walkDirection = Vector2.Zero;
                MoveTargetPosition = targetPosition;
                UpdateCameraPosition(MoveTargetPosition);
                return;
            }

            // Walk the path continuously and smoothly:
            // - what is left of this frame's step after reaching a tile carries on towards the next one in the same
            //   frame (taking it only on the following frame stopped the walker for a frame at every tile);
            // - with more tiles queued the walker heads for the next one a little before the centre of the current one;
            // - the walking direction turns at a limited rate, so the corners of the tile path become arcs and the
            //   character's facing (which follows the walking direction) never jumps.
            // Every tile is still visited in order (Location, gates and the server path are unchanged).
            float deltaTime = (float)time.ElapsedGameTime.TotalSeconds;
            float step = MoveSpeed * deltaTime;
            Vector3 position = MoveTargetPosition;
            bool smooth = Constants.SMOOTH_PATH_CORNERS;
            for (int hop = 0; hop < 4 && step > 0.001f; hop++)
            {
                Vector3 target = TargetPosition;
                Vector3 toTarget = target - position;
                float distance = MathF.Sqrt(toTarget.LengthSquared());
                bool hasNext = Constants.CONTINUOUS_PATH_WALK && _currentPath != null && _currentPath.Count > 0;

                if (hasNext && distance <= (smooth ? PathCornerRadius : 0.001f))
                {
                    MoveTowards(_currentPath.Dequeue(), time);
                    continue;
                }

                if (!hasNext && distance <= step)
                {
                    position = target;
                    if (!_awaitingPath && _remainingPath == null && (_currentPath == null || _currentPath.Count == 0))
                        _movementIntent = false;
                    break;
                }

                Vector2 desired = new Vector2(toTarget.X, toTarget.Y) / MathF.Max(distance, 0.001f);
                Vector2 direction = desired;
                // Steer only while there is room to curve: near the end of the path go straight to the tile.
                if (smooth && _walkDirection != Vector2.Zero && (hasNext || distance > PathCornerRadius * 2f))
                    direction = TurnTowards(_walkDirection, desired, PathTurnRate * deltaTime);

                // Up to the point where the next tile takes over (or the end): the rest of the step goes on from there.
                float move = hasNext
                    ? MathF.Min(step, MathF.Max(distance - (smooth ? PathCornerRadius : 0f) + 0.5f, 0.5f))
                    : MathF.Min(step, distance);
                position += new Vector3(direction * move, toTarget.Z / MathF.Max(distance, 0.001f) * move);
                _walkDirection = direction;
                step -= move;
            }

            if (_walkDirection != Vector2.Zero)
                UpdateFacingFromVector(_walkDirection);

            UpdateCameraPosition(position);
        }

        private void UpdateCameraPosition(Vector3 position)
        {
            MoveTargetPosition = position;
            if (!IsMainWalker)
                return;

            _mainPlayerCameraController.Apply(position);
        }

        private void UpdateDebuffTint(double nowMs)
        {
            if (nowMs < _nextDebuffTintCheckMs)
                return;

            // Stagger network-state lookups so a crowd of walkers does not query buffs
            // on the same frame.
            _nextDebuffTintCheckMs = nowMs + DebuffTintCheckIntervalMs + (NetworkId & 0x0F);

            Color tint = ResolveDebuffTint(nowMs);
            if (tint.PackedValue == _activeDebuffTint.PackedValue)
                return;

            _activeDebuffTint = tint;
            ApplyTintRecursive(this, tint);
            InvalidateBuffers(BufferFlagLighting);
        }

        private Color ResolveDebuffTint(double nowMs)
        {
            if (_temporaryDebuffTint.PackedValue != DebuffTintNone.PackedValue)
            {
                if (nowMs <= _temporaryDebuffTintUntilMs)
                    return _temporaryDebuffTint;

                _temporaryDebuffTint = DebuffTintNone;
                _temporaryDebuffTintUntilMs = 0d;
            }

            var charState = MuGame.Network?.GetCharacterState();
            if (charState == null)
                return DebuffTintNone;

            ushort objectId = IsMainWalker ? charState.Id : NetworkId;
            if (objectId == 0)
                return DebuffTintNone;

            bool hasFreeze = charState.HasActiveBuff(DebuffFreeze, objectId);
            bool hasPoison = charState.HasActiveBuff(DebuffPoison, objectId);

            if (hasFreeze)
                return DebuffTintIce;

            if (hasPoison)
                return DebuffTintPoison;

            return DebuffTintNone;
        }

        public void ApplyTemporaryDebuffTint(byte effectId, float durationSeconds)
        {
            Color tint = effectId switch
            {
                DebuffFreeze => DebuffTintIce,
                DebuffPoison => DebuffTintPoison,
                _ => DebuffTintNone
            };

            if (tint.PackedValue == DebuffTintNone.PackedValue)
                return;

            double nowMs = MuGame.Instance?.GameTime?.TotalGameTime.TotalMilliseconds ?? Environment.TickCount64;
            double untilMs = nowMs + Math.Max(0.1f, durationSeconds) * 1000d;

            _temporaryDebuffTint = tint;
            if (untilMs > _temporaryDebuffTintUntilMs)
                _temporaryDebuffTintUntilMs = untilMs;
            _nextDebuffTintCheckMs = 0d;
        }

        private static void ApplyTintRecursive(ModelObject model, Color tint)
        {
            model.Color = tint;

            var children = model.Children.GetSnapshotArray();
            for (int i = 0; i < children.Length; i++)
            {
                if (children[i] is ModelObject childModel)
                    ApplyTintRecursive(childModel, tint);
            }
        }

        private void MoveTowards(Vector2 target, GameTime gameTime)
        {
            // Advance the current walk without invalidating the rest of its steps.
            OnLocationChanged(_location, target);

            if (this is MonsterObject monster)
            {
                // Check if a one-shot animation is currently playing
                if (_animationController?.IsOneShotPlaying == true)
                {
                    // Don't override the animation if a one-shot is playing
                    // Debug.WriteLine($"[WalkerObject] Monster one-shot animation is playing, not overriding with walk animation");
                    return;
                }

                const int MONSTER_ACTION_WALK = (int)MonsterActionType.Walk;
                int moveAction = MONSTER_ACTION_WALK;
                if (Model?.Actions?.Length > (int)MonsterActionType.Run &&
                    Model.Actions[(int)MonsterActionType.Run]?.NumAnimationKeys > 0)
                {
                    // Optionally choose run instead of walk here
                }

                if (CurrentAction != moveAction)
                {
                    // Debug.WriteLine($"[WalkerObject] Monster starting walk animation: {moveAction}");
                    PlayAction((byte)moveAction);
                }
            }
        }

        private void HandleMouseInput()
        {
            _mainPlayerCameraController.Update(MuGame.Instance.GameTime);

            // Showcase camera: a hero standing still turns to face it.
            if (_mainPlayerCameraController.Showcase)
            {
                var standing = new Vector2(MoveTargetPosition.X - Position.X, MoveTargetPosition.Y - Position.Y).LengthSquared() < 25f;
                if (standing)
                {
                    Vector2 toCamera = _mainPlayerCameraController.TowardCamera;
                    SetFacingAngleZ(MathF.Atan2(toCamera.X, -toCamera.Y));
                }
            }
        }

        /// <summary>
        /// Hook for derived walkers to run logic after input but before position/rotation updates.
        /// </summary>
        protected virtual void BeforeUpdatePosition(GameTime gameTime)
        {
        }

        /// <summary>
        /// Sets a continuous facing angle (Z, in radians) without changing <see cref="Direction"/>.
        /// Useful for MU-like stand rotation behaviors which are not limited to 8 directions.
        /// </summary>
        protected void SetFacingAngleZ(float angleZ, bool immediate = false)
        {
            angleZ = MathHelper.WrapAngle(angleZ);
            _targetAngle = new Vector3(_targetAngle.X, _targetAngle.Y, angleZ);

            if (immediate)
            {
                Angle = new Vector3(Angle.X, Angle.Y, angleZ);
            }
        }

        private void UpdateFacingFromVector(Vector2 direction, bool immediate = false)
        {
            if (direction.LengthSquared() <= 0.0001f) return;

            float angleDeg = AngleUtils.CreateAngleDegrees(0f, 0f, direction.X, direction.Y);
            SetFacingAngleZ(MathHelper.ToRadians(angleDeg), immediate);
        }

        protected bool _movementIntent;
        public bool MovementIntent => _movementIntent;

        public override void Dispose()
        {
            CancelMovement();
            base.Dispose();
        }

        // protected override void Dispose(bool disposing)
        // {
        //     if (disposing)
        //     {
        //         _animationController?.Dispose();
        //     }
        //     base.Dispose(disposing);
        // }

        protected override void OnWorldChanged(WorldControl newWorld, WorldControl prevWorld)
        {
            if (!ReferenceEquals(newWorld, prevWorld))
            {
                CancelMovement();
                _targetPositionDirty = true;
                _pendingTerrainSnap = newWorld is WalkableWorldControl;
                MoveTargetPosition = Vector3.Zero;
                _walkDirection = Vector2.Zero;
            }

            base.OnWorldChanged(newWorld, prevWorld);

            // During initial world construction the terrain may not be ready yet. The scene
            // and map controllers call SnapToTerrainHeight again after initialization.
            if (newWorld is WalkableWorldControl &&
                newWorld.Status == GameControlStatus.Ready &&
                newWorld.Terrain?.Status == GameControlStatus.Ready)
            {
                SnapToTerrainHeight();
            }
            else
            {
                UpdateCameraPosition(Position);
            }
        }
    }
}
