using System;
using System.Collections.Generic;
using UnityEngine;

namespace GamePlayArchitecture
{
    public class World : MonoSingleton<World>
    {
        private readonly struct Registration
        {
            public readonly AActor Actor;
            public readonly ulong Generation;

            public Registration(AActor actor, ulong generation)
            {
                Actor = actor;
                Generation = generation;
            }
        }

        // Membership changes immediately; the dispatch list changes only at phase
        // boundaries. A new activation never inherits an old list entry.
        private readonly Dictionary<AActor, ulong> _registrations = new Dictionary<AActor, ulong>();
        private readonly List<Registration> _actors = new List<Registration>();
        private readonly Queue<Registration> _pendingActors = new Queue<Registration>();
        private readonly Queue<Action> _deferred = new Queue<Action>();
        private ulong _nextGeneration;
        private bool _isShuttingDown;

        public AGameModeBase AuthorityGameMode { get; private set; }
        public AGameState GameState { get; set; }

        protected override void Awake()
        {
            base.Awake();
        }

        private void Update()
        {
            Dispatch(TickPhases.Update, Time.deltaTime);
        }

        private void FixedUpdate()
        {
            Dispatch(TickPhases.Fixed, Time.fixedDeltaTime);
        }

        private void LateUpdate()
        {
            Dispatch(TickPhases.Late, Time.deltaTime);
            FlushDeferred();
        }

        private bool IsCurrent(Registration registration)
        {
            return registration.Actor != null &&
                _registrations.TryGetValue(registration.Actor, out ulong generation) &&
                generation == registration.Generation;
        }

        private void FlushRegistrations()
        {
            int writeIndex = 0;
            for (int i = 0; i < _actors.Count; ++i)
            {
                var registration = _actors[i];
                if (IsCurrent(registration))
                {
                    _actors[writeIndex++] = registration;
                }
                else if (registration.Actor == null)
                {
                    // Destroyed Unity objects retain their managed key until removed.
                    _registrations.Remove(registration.Actor);
                }
            }
            if (writeIndex < _actors.Count)
                _actors.RemoveRange(writeIndex, _actors.Count - writeIndex);

            // BeginPlay can spawn/enable more actors. Those wait for the next boundary.
            int pendingCount = _pendingActors.Count;
            for (int i = 0; i < pendingCount && !_isShuttingDown && _pendingActors.Count > 0; ++i)
            {
                var registration = _pendingActors.Dequeue();
                if (!IsCurrent(registration))
                {
                    if (registration.Actor == null) _registrations.Remove(registration.Actor);
                    continue;
                }
                var actor = registration.Actor;
                if (!actor.isActiveAndEnabled || actor.IsRetiring)
                {
                    _registrations.Remove(actor);
                    continue;
                }

                _actors.Add(registration);
                try
                {
                    actor.EnsureBeginPlay();
                }
                catch (Exception exception)
                {
                    actor.IsTickEnabled = false;
                    Debug.LogException(exception, actor);
                    // A partially initialized Actor cannot safely be enabled on another rental.
                    try { actor.Despawn(); }
                    catch (Exception cleanupError) { Debug.LogException(cleanupError, actor); }
                }
            }
        }

        private void Dispatch(TickPhases phase, float deltaTime)
        {
            if (_isShuttingDown) return;
            FlushRegistrations();
            for (int i = 0; i < _actors.Count; ++i)
            {
                var registration = _actors[i];
                if (!IsCurrent(registration)) continue;
                var actor = registration.Actor;
                if (!actor.HasBegunPlay || actor.HasFailedBeginPlay || !actor.isActiveAndEnabled || actor.IsRetiring ||
                    !actor.IsTickEnabled || (actor.EnabledTickPhases & phase) == 0)
                    continue;

                try
                {
                    switch (phase)
                    {
                        case TickPhases.Update: actor.Tick(deltaTime); break;
                        case TickPhases.Fixed: actor.FixedTick(deltaTime); break;
                        case TickPhases.Late: actor.LateTick(deltaTime); break;
                    }
                }
                catch (Exception exception)
                {
                    // One actor must not prevent other actors or pending pool returns.
                    Debug.LogException(exception, actor);
                }
            }
        }

        private void FlushDeferred()
        {
            int count = _deferred.Count;
            for (int i = 0; i < count && !_isShuttingDown && _deferred.Count > 0; ++i)
            {
                try
                {
                    _deferred.Dequeue().Invoke();
                }
                catch (Exception exception)
                {
                    Debug.LogException(exception, this);
                }
            }
        }

        /// <summary>
        /// Run after LateTick, outside actor and physics callbacks. Work queued by a
        /// deferred callback waits until the next LateUpdate.
        /// </summary>
        public static void Defer(Action action)
        {
            if (action == null) throw new ArgumentNullException(nameof(action));
            // During scene teardown the owner disposes its pool directly; do not create
            // a new World just to retain a return callback for a departing scene.
            if (!HasInstance) return;
            var world = Instance;
            if (world != null && !world._isShuttingDown) world._deferred.Enqueue(action);
        }

        public static void RegisterAActor(AActor actor)
        {
            if (actor == null || !actor.isActiveAndEnabled || actor.IsRetiring) return;
            var world = Instance;
            if (world == null || world._isShuttingDown || world._registrations.ContainsKey(actor)) return;
            ulong generation = ++world._nextGeneration;
            world._registrations.Add(actor, generation);
            world._pendingActors.Enqueue(new Registration(actor, generation));
        }

        public static void UnregisterAActor(AActor actor)
        {
            // Never create a replacement World during disable/destroy or scene unload.
            if (ReferenceEquals(actor, null) || !HasInstance) return;
            // Unregister is also a public scheduling stop. Clear persistent physics
            // after invalidating membership, so a reentrant stop cannot tick the old registration.
            if (Instance._registrations.Remove(actor) && actor != null) actor.StopSimulation();
        }

        public static void RegisterGameMode(AGameModeBase gameMode)
        {
            if (gameMode == null) return;
            var world = Instance;
            if (world == null || world._isShuttingDown) return;
            if (world.AuthorityGameMode != null && world.AuthorityGameMode != gameMode)
            {
                Log.E("[World] Multiple GameModes registered; keeping the existing authority.");
                return;
            }
            world.AuthorityGameMode = gameMode;
            Log.N($"[World] Registered GameMode: {gameMode.GetType().Name}");
        }

        public void RegisterGameState(AGameMode authority, AGameState newGameState)
        {
            if (newGameState == null) return;
            if (authority == null || authority != AuthorityGameMode)
            {
                Log.E("[World] Rejected GameState registration from a non-authoritative GameMode.");
                Destroy(newGameState.gameObject);
                return;
            }
            if (GameState != null && GameState != newGameState)
                Destroy(GameState.gameObject);
            GameState = newGameState;
            Log.N($"[World] Registered GameState: {newGameState.GetType().Name}");
        }

        public void UnRegisterGameState(AGameState oldGameState)
        {
            if (GameState == oldGameState) GameState = null;
        }

        protected override void OnDestroy()
        {
            _isShuttingDown = true;
            _registrations.Clear();
            _actors.Clear();
            _pendingActors.Clear();
            _deferred.Clear();
            base.OnDestroy();
        }
    }
}
