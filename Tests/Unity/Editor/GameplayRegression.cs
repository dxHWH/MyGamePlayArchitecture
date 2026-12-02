using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using GamePlayArchitecture;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using Object = UnityEngine.Object;

[InitializeOnLoad]
public static class GameplayRegression
{
    private const float Step = 0.02f;
    private static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<string> Results = new List<string>();
    private static SurvivalGameMode mode;
    private static SurvivalGameState state;
    private static int failed;

    static GameplayRegression()
    {
        EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool("GameplayRegressionPending", false))
            {
                SessionState.EraseBool("GameplayRegressionPending");
                Run();
            }
        };
    }

    public static void RunPlayMode()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/SoulDecayScene.unity");
        Object.FindObjectOfType<SurvivalGameMode>().enabled = false;
        SessionState.SetBool("GameplayRegressionPending", true);
        EditorApplication.EnterPlaymode();
    }

    private static void Run()
    {
        Physics.simulationMode = SimulationMode.Script;
        InputSystem.settings.SetInternalFeatureFlag("RUN_PLAYER_UPDATES_IN_EDIT_MODE", true);
        try
        {
            if (!Application.isPlaying) EditorSceneManager.OpenScene("Assets/Scenes/SoulDecayScene.unity");
            mode = Object.FindObjectOfType<SurvivalGameMode>(true);
            Physics.SyncTransforms();
            WorldDispatch();
            ActorPoolLifecycle();
            ActorPoolCallbackSafety();
            ActorPoolBeginFailure();
            PossessionCallbackSafety();
            SetupState();
            FirstTimerIsolation();
            DuplicateVictimScore();
            FactionChangeDuringContact();
            SleepingContactTransfer();
            DisabledControllerStops();
            GameOverStops();
            MissingCameraIsSafe();
            PauseReleaseStops();
            UiClickDoesNotTransfer();
            FinalKillScoresOnce();
            TransferGuards();
            state.SetMatchState(AGameState.EMatchState.InProgress);
            SpawnHeight();
            MotionAndRelease();
            OwnershipReset();
            WallCollision();
            EmbeddedWalkSweep();
            if (Application.isPlaying) CrushingCollision();
            DemoPoolReuse();
            DemoPoolDelayedReturn();
            PoolCleanup();
        }
        catch (Exception e)
        {
            failed++;
            Record("HARNESS_EXCEPTION " + e);
        }
        Record("SUMMARY passed=" + (Results.FindAll(r => r.StartsWith("PASS ")).Count) + " failures=" + failed);
        File.WriteAllLines("gameplay-regression-results.txt", Results);
        EditorApplication.Exit(failed == 0 ? 0 : 1);
    }

    private static void Record(string message)
    {
        Results.Add(message);
        Debug.Log("[GameplayRegression] " + message);
    }

    private static void Check(bool condition, string name, string detail)
    {
        if (!condition) failed++;
        Record((condition ? "PASS " : "FAIL ") + name + " " + detail);
    }

    private static CombatPawn Spawn(Vector3 position, bool heavy)
    {
        var pawn = (CombatPawn)typeof(SurvivalGameMode).GetMethod("CreatePawn", PrivateInstance)
            .Invoke(mode, new object[] { position, heavy });
        if (!Application.isPlaying) typeof(CombatPawn).GetMethod("Awake", PrivateInstance).Invoke(pawn, null);
        Physics.SyncTransforms();
        return pawn;
    }

    private static void Remove(CombatPawn pawn, AController controller = null)
    {
        // Retire the body first so detachment cannot schedule a new three-second corpse delay.
        if (pawn != null && pawn.IsPoolManaged) pawn.Despawn();
        if (controller != null)
        {
            if (controller.IsPoolManaged) controller.Despawn();
            else Object.DestroyImmediate(controller.gameObject);
        }
        DispatchWorld("LateUpdate");
        Physics.SyncTransforms();
    }

    private static void DispatchWorld(string phase)
    {
        typeof(World).GetMethod(phase, PrivateInstance).Invoke(World.Instance, null);
    }

    private static void AdvanceTimers(float elapsed)
    {
        typeof(TimerSystem).GetMethod("Tick", PrivateInstance).Invoke(TimerSystem.Instance, new object[] { elapsed, elapsed });
    }

    private static void StepPhysics(CombatPawn pawn)
    {
        DispatchWorld("FixedUpdate");
        Physics.SyncTransforms();
        Physics.Simulate(Step);
    }

    private static AController Own(CombatPawn pawn)
    {
        var controller = new GameObject("TestController").AddComponent<AController>();
        controller.Possess(pawn);
        return controller;
    }

    private static RegressionProbeActor Probe(string name)
    {
        var probe = new GameObject(name).AddComponent<RegressionProbeActor>();
        probe.Configured = true;
        probe.EnabledTickPhases = TickPhases.All;
        return probe;
    }

    private static void WorldDispatch()
    {
        var probe = Probe("WorldPhases");
        DispatchWorld("FixedUpdate");
        Check(probe.Begins == 1 && probe.BeganConfigured && probe.FixedUpdates == 1 && probe.Updates == 0,
            "world_begin_before_first_fixed", "begins=" + probe.Begins + " fixed=" + probe.FixedUpdates);
        DispatchWorld("Update"); DispatchWorld("FixedUpdate"); DispatchWorld("LateUpdate");
        Check(probe.Updates == 1 && probe.FixedUpdates == 2 && probe.LateUpdates == 1 && Mathf.Approximately(probe.LastFixedDelta, Time.fixedDeltaTime),
            "world_dispatches_three_phases", "counts=" + probe.Updates + "/" + probe.FixedUpdates + "/" + probe.LateUpdates);
        probe.EnabledTickPhases = TickPhases.Fixed;
        DispatchWorld("Update"); DispatchWorld("FixedUpdate"); DispatchWorld("LateUpdate");
        Check(probe.Updates == 1 && probe.FixedUpdates == 3 && probe.LateUpdates == 1,
            "world_phase_mask", "fixed=" + probe.FixedUpdates);
        int stopped = probe.Stops;
        probe.IsTickEnabled = false;
        DispatchWorld("Update"); DispatchWorld("FixedUpdate"); DispatchWorld("LateUpdate");
        Check(probe.FixedUpdates == 3 && probe.Stops > stopped,
            "world_master_disable_stops_simulation", "stops=" + probe.Stops);
        probe.IsTickEnabled = true;
        probe.gameObject.SetActive(false); probe.gameObject.SetActive(true);
        DispatchWorld("FixedUpdate");
        Check(probe.Begins == 1 && probe.FixedUpdates == 4,
            "world_reactivation_begins_once", "begins=" + probe.Begins + " fixed=" + probe.FixedUpdates);
        Object.DestroyImmediate(probe.gameObject);

        var first = Probe("MutationFirst"); var middle = Probe("MutationMiddle"); var last = Probe("MutationLast");
        last.OnUpdateAction = () => World.UnregisterAActor(first);
        DispatchWorld("Update");
        Check(first.Updates <= 1 && middle.Updates == 1 && last.Updates == 1,
            "world_removing_other_actor_never_duplicates_tick", "counts=" + first.Updates + "/" + middle.Updates + "/" + last.Updates);
        RegressionProbeActor added = null;
        middle.OnUpdateAction = () => { if (added == null) added = Probe("AddedDuringTick"); };
        DispatchWorld("Update");
        Check(added != null && added.Updates == 0, "world_additions_wait_for_phase_boundary", "updates=" + added.Updates);
        DispatchWorld("FixedUpdate");
        Check(added.Begins == 1 && added.FixedUpdates == 1,
            "world_additions_initialize_before_next_phase", "begins=" + added.Begins + " fixed=" + added.FixedUpdates);
        middle.OnUpdateAction = () => { World.UnregisterAActor(last); World.RegisterAActor(last); };
        int previous = last.Updates;
        DispatchWorld("Update");
        Check(last.Updates == previous, "world_old_registration_skipped_same_phase", "count=" + last.Updates);
        middle.OnUpdateAction = null;
        DispatchWorld("Update");
        Check(last.Updates == previous + 1 && last.Begins == 1,
            "world_new_registration_dispatches_once", "count=" + last.Updates + " begins=" + last.Begins);
        Object.DestroyImmediate(first.gameObject); Object.DestroyImmediate(middle.gameObject);
        Object.DestroyImmediate(last.gameObject); Object.DestroyImmediate(added.gameObject);

        int deferred = 0;
        World.Defer(() => { deferred++; World.Defer(() => deferred++); });
        DispatchWorld("FixedUpdate"); DispatchWorld("Update");
        Check(deferred == 0, "world_release_waits_until_late_boundary", "calls=" + deferred);
        DispatchWorld("LateUpdate");
        Check(deferred == 1, "world_deferred_batch_is_bounded", "calls=" + deferred);
        DispatchWorld("LateUpdate");
        Check(deferred == 2, "world_nested_defer_runs_next_boundary", "calls=" + deferred);
    }

    private static void ActorPoolLifecycle()
    {
        var pool = new ActorPool<RegressionProbeActor>(1, () =>
        {
            var go = new GameObject("ReusableProbe");
            go.SetActive(false);
            var actor = go.AddComponent<RegressionProbeActor>();
            actor.EnabledTickPhases = TickPhases.All;
            return actor;
        }, 1);
        var first = pool.Acquire(actor => actor.Configured = true);
        DispatchWorld("FixedUpdate");
        Check(first.Acquires == 1 && first.AcquireWasInactive && first.BeganConfigured && first.Begins == 1,
            "actor_pool_configures_inactive_before_begin", "acquires=" + first.Acquires + " begins=" + first.Begins);
        int steps = first.FixedUpdates;
        first.Despawn();
        Check(first.IsRetiring && first.Stops > 0, "actor_retirement_is_immediate", "retiring=" + first.IsRetiring);
        DispatchWorld("FixedUpdate");
        Check(first.FixedUpdates == steps, "retiring_actor_not_dispatched", "fixed=" + first.FixedUpdates);
        DispatchWorld("LateUpdate");
        Check(!first.gameObject.activeSelf && first.Releases == 1 && first.ReleaseWasInactive,
            "actor_release_runs_inactive_at_safe_boundary", "releases=" + first.Releases);
        first.Despawn(); DispatchWorld("LateUpdate");
        Check(first.IsPoolManaged && pool.CountInactive == 1 && first.Releases == 1,
            "idle_actor_duplicate_despawn_preserves_pool_inventory", "inactive=" + pool.CountInactive);
        var second = pool.Acquire(actor => actor.Configured = true);
        DispatchWorld("FixedUpdate");
        Check(ReferenceEquals(first, second) && second.Acquires == 2 && second.Begins == 1 && !second.IsRetiring,
            "actor_pool_reuses_instance_with_fresh_lifecycle", "acquires=" + second.Acquires + " begins=" + second.Begins);
        second.Despawn(); second.Despawn();
        DispatchWorld("LateUpdate");
        Check(second.Releases == 2, "actor_duplicate_despawn_releases_once", "releases=" + second.Releases);
        pool.Dispose();
    }

    private static SimpleAIController PooledAI(CombatPawn pawn, EFaction faction)
    {
        var controller = (SimpleAIController)typeof(SurvivalGameMode).GetMethod("GetOrCreateAIController", PrivateInstance).Invoke(mode, null);
        controller.FactionId = faction;
        controller.Possess(pawn);
        return controller;
    }

    private static void ActorPoolCallbackSafety()
    {
        RegressionProbeActor physical = null;
        var pool = new ActorPool<RegressionProbeActor>(1, () =>
        {
            var go = new GameObject("CallbackProbe"); go.SetActive(false);
            physical = go.AddComponent<RegressionProbeActor>();
            return physical;
        }, 1);
        physical.OnAcquireAction = () => physical.Despawn();
        bool configured = false;
        var cancelled = pool.Acquire(actor => configured = true);
        Check(cancelled == null && !configured && !physical.gameObject.activeSelf && physical.IsRetiring,
            "acquire_hook_despawn_prevents_configuration_and_activation", "configured=" + configured);
        DispatchWorld("LateUpdate");
        physical.OnAcquireAction = null;
        cancelled = pool.Acquire(actor => actor.Despawn());
        Check(cancelled == null && !physical.gameObject.activeSelf && physical.IsRetiring,
            "configure_despawn_prevents_activation", "retiring=" + physical.IsRetiring);
        DispatchWorld("LateUpdate");
        physical.OnAcquireAction = () => physical.Retire();
        cancelled = pool.Acquire();
        Check(cancelled == null && !physical.gameObject.activeSelf,
            "acquire_hook_retire_prevents_activation", "retiring=" + physical.IsRetiring);
        DispatchWorld("LateUpdate");
        physical.OnAcquireAction = null;
        bool disposeRejected = false;
        var acquired = pool.Acquire(actor =>
        {
            try { pool.Dispose(); }
            catch (InvalidOperationException) { disposeRejected = true; }
        });
        Check(disposeRejected && acquired != null && acquired.gameObject.activeSelf && pool.CountActive == 1,
            "dispose_during_acquire_callback_is_rejected_without_corruption", "rejected=" + disposeRejected);
        int cleanupDisposeRejected = 0;
        Action tryDispose = () =>
        {
            try { pool.Dispose(); }
            catch (InvalidOperationException) { cleanupDisposeRejected++; }
        };
        physical.OnRetireAction = tryDispose;
        physical.OnReleaseAction = tryDispose;
        acquired.Despawn(); DispatchWorld("LateUpdate");
        Check(cleanupDisposeRejected == 2 && pool.CountInactive == 1 && pool.CountActive == 0,
            "dispose_during_retire_and_release_callbacks_preserves_pool", "rejected=" + cleanupDisposeRejected);
        physical.OnRetireAction = null; physical.OnReleaseAction = null;
        var previous = physical;
        Object.DestroyImmediate(previous.gameObject);
        bool invalidIdleRejected = false;
        try { pool.Acquire(); }
        catch (InvalidOperationException) { invalidIdleRejected = true; }
        var replacement = pool.Acquire();
        Check(invalidIdleRejected && replacement != null && !ReferenceEquals(previous, replacement),
            "destroyed_idle_actor_is_discarded_and_replaced", "rejected=" + invalidIdleRejected);
        replacement.Despawn(); DispatchWorld("LateUpdate");
        pool.Dispose();
    }

    private static void PossessionCallbackSafety()
    {
        var a = new GameObject("PossessionFrom").AddComponent<RegressionPossessionPawn>();
        var b = new GameObject("PossessionTo").AddComponent<RegressionPossessionPawn>();
        var controller = new GameObject("PossessionCallbacks").AddComponent<RegressionPossessionController>();
        a.PossessedBy(controller);
        Check(a.PossessSawBothReferences && controller.ControlledPawn == a,
            "possession_callback_observes_consistent_binding", "bound=" + (controller.ControlledPawn == a));
        controller.ReentrantTarget = b;
        a.UnPossessed();
        Check(a.UnpossessSawDetachedReferences && controller.UnpossessSawDetachedReferences &&
            controller.ControlledPawn == null && a.Controller == null && b.Controller == null,
            "unpossess_callbacks_detached_and_reentrant_transfer_rejected", "owner=" + controller.ControlledPawn);
        controller.ReentrantTarget = null;
        controller.Possess(b);
        Check(b.PossessSawBothReferences && b.Controller == controller && controller.ControlledPawn == b,
            "transfer_after_callback_completes", "owner=" + b.Controller);
        Object.DestroyImmediate(b.gameObject);
        Check(controller.ControlledPawn == null, "destroyed_pawn_detaches_controller", "owner=" + controller.ControlledPawn);
        Object.DestroyImmediate(a.gameObject); Object.DestroyImmediate(controller.gameObject);
    }

    private static void ActorPoolBeginFailure()
    {
        int created = 0;
        var pool = new ActorPool<RegressionProbeActor>(1, () =>
        {
            var go = new GameObject("BeginFailureProbe"); go.SetActive(false);
            var actor = go.AddComponent<RegressionProbeActor>();
            actor.EnabledTickPhases = TickPhases.All;
            actor.ThrowOnBegin = created++ == 0;
            return actor;
        }, 1);
        var failedActor = pool.Acquire();
        Record("EXPECTED_EXCEPTION next World initialization: EXPECTED_REGRESSION_BEGINPLAY_FAILURE");
        DispatchWorld("FixedUpdate");
        Check(!failedActor.HasBegunPlay && failedActor.IsRetiring && failedActor.FixedUpdates == 0,
            "failed_beginplay_actor_is_retired_without_tick", "begun=" + failedActor.HasBegunPlay);
        DispatchWorld("Update"); DispatchWorld("FixedUpdate"); DispatchWorld("LateUpdate");
        Check(failedActor.Updates == 0 && failedActor.FixedUpdates == 0 && failedActor.LateUpdates == 0,
            "failed_beginplay_actor_never_dispatches_other_phases", "updates=" + failedActor.Updates);
        var replacement = pool.Acquire(actor => actor.Configured = true);
        DispatchWorld("FixedUpdate");
        Check(!ReferenceEquals(failedActor, replacement) && created == 2 && replacement.HasBegunPlay && replacement.FixedUpdates == 1,
            "failed_beginplay_instance_is_replaced_before_reuse", "created=" + created);
        replacement.Despawn(); DispatchWorld("LateUpdate"); pool.Dispose();
    }

    private static TimerHandle DecayTimer(CombatPawn pawn)
    {
        return (TimerHandle)typeof(CombatPawn).GetField("_decayTimer", PrivateInstance).GetValue(pawn);
    }

    private static void DemoPoolReuse()
    {
        state.SetMatchState(AGameState.EMatchState.InProgress);
        var body = Spawn(new Vector3(-4, 0, -4), true);
        body.MaxLifespan = 1f;
        var player = new GameObject("PooledBodyPlayer").AddComponent<SoulPlayerController>();
        player.BeginPlay(); player.Possess(body);
        TimerHandle previousLife = DecayTimer(body);
        body.Move(Vector3.right, Step); StepPhysics(body);
        body.Die();
        Check(body.IsRetiring && !body.IsAlive && !body.GetComponent<Collider>().enabled && body.Controller == null,
            "pooled_death_stops_interaction_immediately", "retiring=" + body.IsRetiring);
        Check(!TimerSystem.Instance.IsHandleValid(previousLife), "pooled_death_cancels_decay_timer", "old=" + previousLife);
        DispatchWorld("LateUpdate");
        state.SetMatchState(AGameState.EMatchState.InProgress);
        var reused = Spawn(new Vector3(3, 0, -3), true);
        Rigidbody rb = reused.GetComponent<Rigidbody>();
        bool allColliders = true;
        foreach (Collider collider in reused.GetComponentsInChildren<Collider>(true)) allColliders &= collider.enabled;
        Check(ReferenceEquals(body, reused) && reused.IsAlive && !reused.IsRetiring && reused.Controller == null && allColliders,
            "demo_reuses_dead_body_and_restores_colliders", "same=" + ReferenceEquals(body, reused) + " alive=" + reused.IsAlive);
        Check(rb.velocity.sqrMagnitude < 0.0001f && rb.angularVelocity.sqrMagnitude < 0.0001f &&
            Mathf.Abs(rb.position.x - 3) < 0.001f && Mathf.Abs(rb.position.z + 3) < 0.001f && reused.MaxLifespan == 30f,
            "demo_reuse_resets_motion_pose_and_type_defaults", "pose=" + rb.position + " lifespan=" + reused.MaxLifespan);
        player.Possess(reused);
        TimerHandle newLife = DecayTimer(reused);
        AdvanceTimers(1.1f); DispatchWorld("LateUpdate");
        Check(newLife != previousLife && TimerSystem.Instance.IsHandleValid(newLife) && reused.IsAlive && !reused.IsRetiring,
            "old_decay_cannot_kill_reused_body", "old=" + previousLife + " new=" + newLife);
        Remove(reused, player);

        var pawn = Spawn(new Vector3(-5, 0, -5), false);
        var ai = PooledAI(pawn, EFaction.RedAI);
        DispatchWorld("FixedUpdate");
        ai.UnPossess();
        Check(ai.IsRetiring && ai.ControlledPawn == null && pawn.Controller == null,
            "pooled_ai_detaches_before_retirement", "retiring=" + ai.IsRetiring);
        DispatchWorld("LateUpdate");
        var next = (SimpleAIController)typeof(SurvivalGameMode).GetMethod("GetOrCreateAIController", PrivateInstance).Invoke(mode, null);
        Check(ReferenceEquals(ai, next) && next.ControlledPawn == null && !next.IsRetiring && next.FactionId == EFaction.Neutral,
            "pooled_ai_resets_ownership_and_faction", "same=" + ReferenceEquals(ai, next) + " faction=" + next.FactionId);
        next.FactionId = EFaction.BlueAI; next.Possess(pawn);
        Check(pawn.Controller == next && next.ControlledPawn == pawn, "reused_ai_can_possess_again", "owner=" + pawn.Controller);
        Remove(pawn, next);

        pawn = Spawn(new Vector3(-4, 0, -4), true);
        var owner = Own(pawn);
        pawn.Move(Vector3.right, Step); StepPhysics(pawn);
        Vector3 before = pawn.GetComponent<Rigidbody>().position;
        pawn.IsTickEnabled = false;
        for (int i = 0; i < 10; i++) StepPhysics(pawn);
        Check(Vector3.Distance(before, pawn.GetComponent<Rigidbody>().position) < 0.001f,
            "disabled_pawn_tick_stops_rigidbody_without_fixed_tick", "drift=" + Vector3.Distance(before, pawn.GetComponent<Rigidbody>().position));
        pawn.IsTickEnabled = true;
        pawn.Move(Vector3.right, Step); StepPhysics(pawn);
        before = pawn.GetComponent<Rigidbody>().position;
        World.UnregisterAActor(pawn);
        for (int i = 0; i < 10; i++) StepPhysics(pawn);
        Check(Vector3.Distance(before, pawn.GetComponent<Rigidbody>().position) < 0.001f,
            "unregistered_pawn_stops_rigidbody_without_fixed_tick", "drift=" + Vector3.Distance(before, pawn.GetComponent<Rigidbody>().position));
        World.RegisterAActor(pawn);
        Remove(pawn, owner);
    }

    private static void DemoPoolDelayedReturn()
    {
        state.SetMatchState(AGameState.EMatchState.InProgress);
        var body = Spawn(new Vector3(-4, 0, -4), true);
        var target = Spawn(new Vector3(4, 0, 4), false);
        var player = new GameObject("DelayedReturnPlayer").AddComponent<SoulPlayerController>();
        player.BeginPlay(); player.Possess(body);
        var ai = PooledAI(target, EFaction.RedAI);
        Check(player.TrySoulTransfer(target), "pooled_transfer_succeeds", "target=" + target.name);
        DispatchWorld("LateUpdate");
        Check(body.IsRetiring && body.gameObject.activeSelf && !body.GetComponent<Collider>().enabled && ai.ControlledPawn == null && !ai.gameObject.activeSelf,
            "corpse_keeps_visual_lease_while_ai_returns", "corpse_active=" + body.gameObject.activeSelf);
        AdvanceTimers(2.9f); DispatchWorld("LateUpdate");
        Check(body.gameObject.activeSelf && body.IsRetiring, "corpse_not_reused_before_delay", "active=" + body.gameObject.activeSelf);
        AdvanceTimers(0.2f); DispatchWorld("LateUpdate");
        Check(!body.gameObject.activeSelf, "corpse_returns_after_delay", "active=" + body.gameObject.activeSelf);
        var reused = Spawn(new Vector3(-6, 0, -6), true);
        var owner = PooledAI(reused, EFaction.BlueAI);
        AdvanceTimers(0.5f); DispatchWorld("LateUpdate");
        Check(ReferenceEquals(body, reused) && reused.IsAlive && !reused.IsRetiring && reused.Controller == owner,
            "returned_corpse_has_no_pending_destruction", "same=" + ReferenceEquals(body, reused) + " alive=" + reused.IsAlive);
        Remove(reused, owner); Remove(target, player);
    }

    private static void PoolCleanup()
    {
        state.SetMatchState(AGameState.EMatchState.InProgress);
        var pawn = Spawn(Vector3.zero, true);
        var ai = PooledAI(pawn, EFaction.RedAI);
        var gameMode = mode.gameObject;
        Object.DestroyImmediate(gameMode);
        DispatchWorld("LateUpdate");
        Check(pawn == null || (!pawn.gameObject.activeSelf && pawn.IsRetiring),
            "mode_cleanup_retires_active_pooled_body", "destroyed=" + (pawn == null));
        Check(ai == null || (!ai.gameObject.activeSelf && ai.IsRetiring),
            "mode_cleanup_retires_active_pooled_ai", "destroyed=" + (ai == null));
    }

    private static void SpawnHeight()
    {
        float top = GameObject.Find("Ground").GetComponent<Collider>().bounds.max.y;
        foreach (bool heavy in new[] { true, false })
        {
            CombatPawn pawn = Spawn(new Vector3(-5f, 0f, -5f), heavy);
            float bottom = pawn.GetComponent<Collider>().bounds.min.y;
            Check(bottom >= top - 0.001f, heavy ? "heavy_spawn_above_ground" : "light_spawn_above_ground",
                "bottom=" + bottom.ToString("F5") + " floor=" + top.ToString("F5"));
            Remove(pawn);
        }
    }

    private static void MotionAndRelease()
    {
        foreach (bool heavy in new[] { true, false })
        {
            CombatPawn pawn = Spawn(new Vector3(-4f, 0f, -4f), heavy);
            var controller = new GameObject("PlayerUnderTest").AddComponent<SoulPlayerController>();
            controller.BeginPlay();
            controller.Possess(pawn);
            var keyboard = InputSystem.AddDevice<Keyboard>();
            foreach (Key key in new[] { Key.D, Key.W })
            {
                InputSystem.QueueStateEvent(keyboard, new KeyboardState(key));
                InputSystem.Update();
                Vector3 start = pawn.GetComponent<Rigidbody>().position;
                for (int i = 0; i < 50; i++)
                {
                    controller.Tick(Step);
                    StepPhysics(pawn);
                }
                Vector3 delta = pawn.GetComponent<Rigidbody>().position - start;
                float along = key == Key.D ? delta.x : delta.z;
                float across = key == Key.D ? delta.z : delta.x;
                Check(Mathf.Abs(along - pawn.MoveSpeed) < 0.12f && Mathf.Abs(across) < 0.1f,
                    (heavy ? "heavy" : "light") + "_player_" + key,
                    "delta=" + delta.ToString("F4") + " expected=" + pawn.MoveSpeed);
            }
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            InputSystem.Update();
            Vector3 stoppedAt = pawn.GetComponent<Rigidbody>().position;
            for (int i = 0; i < 20; i++) { controller.Tick(Step); StepPhysics(pawn); }
            float drift = Vector3.Distance(stoppedAt, pawn.GetComponent<Rigidbody>().position);
            Check(drift < 0.01f, (heavy ? "heavy" : "light") + "_keyboard_release", "drift=" + drift.ToString("F5"));
            InputSystem.RemoveDevice(keyboard);
            Remove(pawn, controller);
        }
    }

    private static void OwnershipReset()
    {
        CombatPawn pawn = Spawn(new Vector3(-2f, 0f, -2f), true);
        AController previous = Own(pawn);
        Rigidbody body = pawn.GetComponent<Rigidbody>();
        pawn.Move(Vector3.back, Step);
        body.velocity = new Vector3(6f, 0f, -4f);
        body.angularVelocity = Vector3.up * 3f;
        var next = new GameObject("NewOwner").AddComponent<AController>();
        next.Possess(pawn);
        Check(previous.ControlledPawn == null && pawn.Controller == next && next.ControlledPawn == pawn,
            "ownership_single_controller", "old=" + previous.ControlledPawn + " new=" + pawn.Controller);
        Check(body.velocity.sqrMagnitude < 0.0001f && body.angularVelocity.sqrMagnitude < 0.0001f,
            "ownership_clears_momentum", "velocity=" + body.velocity + " angular=" + body.angularVelocity);
        Vector3 start = body.position;
        for (int i = 0; i < 10; i++) StepPhysics(pawn);
        Check(Vector3.Distance(start, body.position) < 0.01f,
            "ownership_clears_move_command", "drift=" + Vector3.Distance(start, body.position).ToString("F5"));
        Object.DestroyImmediate(previous.gameObject);
        Remove(pawn, next);
    }

    private static void WallCollision()
    {
        Collider wall = GameObject.Find("Wall_Right").GetComponent<Collider>();
        float wallLeft = wall.bounds.min.x;
        CombatPawn pawn = Spawn(new Vector3(wallLeft - 2f, 0f, wall.bounds.center.z), true);
        AController owner = Own(pawn);
        for (int i = 0; i < 100; i++) { pawn.Move(Vector3.right, Step); StepPhysics(pawn); }
        float right = pawn.GetComponent<Collider>().bounds.max.x;
        Check(right <= wallLeft + 0.05f && right > wallLeft - 0.2f,
            "real_wall_blocks", "pawnRight=" + right.ToString("F4") + " wallLeft=" + wallLeft.ToString("F4"));
        Vector3 start = pawn.GetComponent<Rigidbody>().position;
        Vector3 alongStart = pawn.GetComponent<Rigidbody>().position;
        for (int i = 0; i < 50; i++) { pawn.Move(Vector3.forward, Step); StepPhysics(pawn); }
        float alongDistance = pawn.GetComponent<Rigidbody>().position.z - alongStart.z;
        Check(alongDistance > 2.8f && alongDistance < 3.2f,
            "real_wall_slide_along", "distance=" + alongDistance.ToString("F4"));
        start = pawn.GetComponent<Rigidbody>().position;
        for (int i = 0; i < 50; i++) { pawn.Move(Vector3.left, Step); StepPhysics(pawn); }
        float distance = start.x - pawn.GetComponent<Rigidbody>().position.x;
        Check(distance > 2.8f && distance < 3.2f,
            "real_wall_can_move_away", "distance=" + distance.ToString("F4"));
        Remove(pawn, owner);
    }

    private static void EmbeddedWalkSweep()
    {
        float worst = float.PositiveInfinity;
        string location = "";
        foreach (float x in new[] { -8f, -4f, 0f, 4f, 8f })
        foreach (float z in new[] { -8f, -4f, 0f, 4f, 8f })
        foreach (Vector3 direction in new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back })
        {
            CombatPawn pawn = Spawn(new Vector3(x, 0f, z), true);
            AController owner = Own(pawn);
            Vector3 start = pawn.GetComponent<Rigidbody>().position;
            for (int i = 0; i < 50; i++) { pawn.Move(direction, Step); StepPhysics(pawn); }
            Vector3 delta = pawn.GetComponent<Rigidbody>().position - start;
            float progress = Vector3.Dot(delta, direction);
            if (progress < worst) { worst = progress; location = "start=" + start + " direction=" + direction + " delta=" + delta; }
            Remove(pawn, owner);
        }
        Check(worst > 2.9f && worst < 3.1f, "100_path_sweep", "expectedDistance=3 worstDistance=" + worst + " " + location);
    }


    private static void SetupState()
    {
        World.RegisterGameMode(mode);
        state = new GameObject("StateUnderTest").AddComponent<SurvivalGameState>();
        typeof(AGameModeBase).GetProperty("GameState").SetValue(mode, state);
        World.Instance.GameState = state;
        state.SetMatchState(AGameState.EMatchState.InProgress);
    }

    private static SimpleAIController AI(CombatPawn pawn, EFaction faction)
    {
        var ai = new GameObject("AIUnderTest").AddComponent<SimpleAIController>();
        ai.FactionId = faction;
        ai.Possess(pawn);
        return ai;
    }

    private static bool Dying(CombatPawn pawn)
    {
        return (bool)typeof(CombatPawn).GetField("isDying", PrivateInstance).GetValue(pawn);
    }

    private static void FirstTimerIsolation()
    {
        var timer = TimerSystem.Instance.CreateTimer(100f, () => { });
        CombatPawn pawn = Spawn(new Vector3(-7,0,-7), true);
        var ai = AI(pawn, EFaction.RedAI);
        ai.UnPossess();
        Check(TimerSystem.Instance.IsHandleValid(timer), "ai_unpossess_preserves_unrelated_timer", "handle=" + timer + " valid=" + TimerSystem.Instance.IsHandleValid(timer));
        TimerSystem.Instance.StopTimer(timer);
        Remove(pawn, ai);
    }

    private static void DuplicateVictimScore()
    {
        var left = Spawn(new Vector3(-1,0,0), true);
        var right = Spawn(new Vector3(1,0,0), true);
        var victim = Spawn(Vector3.zero, false);
        var a = AI(left, EFaction.RedAI);
        var b = AI(right, EFaction.RedAI);
        var c = AI(victim, EFaction.BlueAI);
        int score = state.RedAIScore;
        StepPhysics(left);
        Check(Dying(victim), "multiple_contacts_kill_victim", "dying=" + Dying(victim));
        Check(state.RedAIScore - score == 1, "multiple_contacts_score_once", "score_delta=" + (state.RedAIScore-score));
        Remove(left,a); Remove(right,b); Remove(victim,c);
    }

    private static void FactionChangeDuringContact()
    {
        var heavy = Spawn(Vector3.zero,true);
        var light = Spawn(new Vector3(1.1f,0,0),false);
        var heavyAI = AI(heavy, EFaction.RedAI);
        var lightAI = AI(light, EFaction.RedAI);
        StepPhysics(heavy);
        Check(!Dying(light), "friendly_contact_survives", "dying=" + Dying(light));
        var player = new GameObject("PlayerContactTransfer").AddComponent<SoulPlayerController>();
        player.BeginPlay(); player.Possess(heavy);
        heavy.GetComponent<Rigidbody>().WakeUp(); light.GetComponent<Rigidbody>().WakeUp();
        for(int i=0;i<5 && !Dying(light);i++) StepPhysics(heavy);
        Check(Dying(light), "faction_change_resolves_existing_contact", "dying=" + Dying(light));
        Remove(heavy,player); Remove(light,lightAI);
        if (heavyAI != null) Object.DestroyImmediate(heavyAI.gameObject);
    }


    private static void SleepingContactTransfer()
    {
        var heavy=Spawn(Vector3.zero,true); var light=Spawn(new Vector3(1.1f,0,0),false);
        var heavyAI=AI(heavy,EFaction.RedAI); var lightAI=AI(light,EFaction.RedAI);
        StepPhysics(heavy);
        heavy.GetComponent<Rigidbody>().Sleep();light.GetComponent<Rigidbody>().Sleep();
        var player=new GameObject("SleepingContactPlayer").AddComponent<SoulPlayerController>();player.BeginPlay();player.Possess(light);
        bool heavyWasSleeping=heavy.GetComponent<Rigidbody>().IsSleeping();
        for(int i=0;i<5 && !Dying(light);i++)StepPhysics(light);
        Check(heavyWasSleeping && Dying(light),"sleeping_heavy_contact_kills_possessed_light","heavy_asleep_before_step="+heavyWasSleeping+" victim_dying="+Dying(light));
        Remove(heavy,heavyAI);Remove(light,player);if(lightAI!=null)Object.DestroyImmediate(lightAI.gameObject);
        state.SetMatchState(AGameState.EMatchState.InProgress);
    }

    private static void DisabledControllerStops()
    {
        var pawn=Spawn(new Vector3(-5,0,-5),true);
        var controller=Own(pawn);
        pawn.Move(Vector3.right,Step);
        controller.enabled=false;
        Vector3 start=pawn.GetComponent<Rigidbody>().position;
        for(int i=0;i<10;i++) StepPhysics(pawn);
        Check(Vector3.Distance(start,pawn.GetComponent<Rigidbody>().position)<0.001f,"disabled_controller_stops_body","distance="+Vector3.Distance(start,pawn.GetComponent<Rigidbody>().position));
        Remove(pawn,controller);
    }

    private static void GameOverStops()
    {
        var pawn=Spawn(new Vector3(-5,0,-5),true);
        var ai=AI(pawn,EFaction.RedAI);
        pawn.Move(Vector3.right,Step);
        mode.EndMatch();
        Vector3 start=pawn.GetComponent<Rigidbody>().position;
        for(int i=0;i<10;i++){ ai.Tick(Step); StepPhysics(pawn); }
        Check(Vector3.Distance(start,pawn.GetComponent<Rigidbody>().position)<0.001f,"match_end_stops_body","distance="+Vector3.Distance(start,pawn.GetComponent<Rigidbody>().position));
        Remove(pawn,ai);
        var heavy=Spawn(Vector3.zero,true); var light=Spawn(new Vector3(1,0,0),false);
        var a=AI(heavy,EFaction.RedAI); var b=AI(light,EFaction.BlueAI);
        int score=state.RedAIScore;
        StepPhysics(heavy);
        Check(!Dying(light) && state.RedAIScore==score,"match_end_blocks_combat","dying="+Dying(light)+" score_delta="+(state.RedAIScore-score));
        Remove(heavy,a); Remove(light,b);
        state.SetMatchState(AGameState.EMatchState.InProgress);
    }

    private static void MissingCameraIsSafe()
    {
        var pawn=Spawn(new Vector3(-5,0,-5),true);
        var player=new GameObject("NoCameraPlayer").AddComponent<SoulPlayerController>();
        player.BeginPlay(); player.Possess(pawn);
        Camera main=Camera.main;
        if(main!=null) main.enabled=false;
        var mouse=InputSystem.AddDevice<Mouse>();
        bool safe=true;
        try { typeof(SoulPlayerController).GetMethod("ExecuteSoulTransfer",PrivateInstance).Invoke(player,null); }
        catch(TargetInvocationException ex){safe=false;Record("missing_camera_exception "+ex.InnerException.GetType().Name);}
        Check(safe,"missing_camera_does_not_throw","safe="+safe);
        InputSystem.RemoveDevice(mouse);
        if(main!=null) main.enabled=true;
        Remove(pawn,player);
    }


    private static void PauseReleaseStops()
    {
        var pawn=Spawn(new Vector3(-4,0,-4),true);
        var player=new GameObject("PausePlayer").AddComponent<SoulPlayerController>();
        player.BeginPlay(); player.Possess(pawn);
        var keyboard=InputSystem.AddDevice<Keyboard>();
        InputSystem.QueueStateEvent(keyboard,new KeyboardState(Key.D)); InputSystem.Update();
        player.Tick(Step); StepPhysics(pawn);
        Time.timeScale=0f;
        InputSystem.QueueStateEvent(keyboard,new KeyboardState()); InputSystem.Update();
        player.Tick(0f);
        Time.timeScale=1f;
        Vector3 start=pawn.GetComponent<Rigidbody>().position;
        StepPhysics(pawn);
        float drift=Vector3.Distance(start,pawn.GetComponent<Rigidbody>().position);
        Check(drift<0.001f,"pause_release_first_physics_step_stops","drift="+drift);
        InputSystem.RemoveDevice(keyboard); Remove(pawn,player);
    }

    private static void UiClickDoesNotTransfer()
    {
        var pawn=Spawn(new Vector3(-4,0,-4),true);
        var target=Spawn(new Vector3(0,0,3),true);
        var player=new GameObject("UIPlayer").AddComponent<SoulPlayerController>();
        player.BeginPlay(); player.Possess(pawn);
        var ai=AI(target,EFaction.RedAI);
        var overlay=new GameObject("TestOverlay",typeof(RectTransform),typeof(Canvas),typeof(UnityEngine.UI.GraphicRaycaster));
        var uiCamera=Camera.main;
        var previousTexture=uiCamera.targetTexture;
        var targetTexture=new RenderTexture(640,480,24);
        uiCamera.targetTexture=targetTexture;
        var canvas=overlay.GetComponent<Canvas>();
        canvas.renderMode=RenderMode.ScreenSpaceCamera;
        canvas.worldCamera=uiCamera;
        canvas.planeDistance=1f;
        var image=new GameObject("BlockingImage",typeof(RectTransform),typeof(UnityEngine.UI.Image));
        image.transform.SetParent(overlay.transform,false);
        var rect=image.GetComponent<RectTransform>(); rect.anchorMin=Vector2.zero; rect.anchorMax=Vector2.one; rect.offsetMin=Vector2.zero; rect.offsetMax=Vector2.zero;
        Canvas.ForceUpdateCanvases();
        uiCamera.Render();
        Canvas.ForceUpdateCanvases();
        uiCamera.Render();
        Record("UI_GEOMETRY depth="+image.GetComponent<UnityEngine.UI.Image>().depth+" rect="+rect.rect+" cull="+image.GetComponent<CanvasRenderer>().cull);
        var mouse=InputSystem.AddDevice<Mouse>();
        Vector2 pointer=Camera.main.WorldToScreenPoint(target.transform.position);
        InputSystem.QueueStateEvent(mouse,new MouseState{position=pointer}.WithButton(MouseButton.Left)); InputSystem.Update();
        var eventSystem=UnityEngine.EventSystems.EventSystem.current;
        var eventData=new UnityEngine.EventSystems.PointerEventData(eventSystem){position=pointer};
        var hits=new List<UnityEngine.EventSystems.RaycastResult>(); eventSystem.RaycastAll(eventData,hits);
        bool cover=hits.Exists(h=>h.gameObject==image);
        Check(cover,"ui_overlay_really_covers_pointer","hit_count="+hits.Count+" pointer="+pointer);
        player.Tick(Step);
        Check(player.ControlledPawn==pawn && target.Controller==ai,"ui_click_does_not_transfer","current="+player.ControlledPawn.name);
        InputSystem.RemoveDevice(mouse); Object.DestroyImmediate(overlay); uiCamera.targetTexture=previousTexture; Object.DestroyImmediate(targetTexture);
        Remove(pawn,player); Remove(target,ai);
    }

    private static void FinalKillScoresOnce()
    {
        state.SetMatchState(AGameState.EMatchState.InProgress);
        var left=Spawn(new Vector3(-1,0,0),true); var right=Spawn(new Vector3(1,0,0),true); var victim=Spawn(Vector3.zero,false);
        var a=AI(left,EFaction.RedAI); var b=AI(right,EFaction.RedAI);
        var player=new GameObject("FinalVictim").AddComponent<SoulPlayerController>(); player.BeginPlay();player.Possess(victim);
        int before=state.RedAIScore;
        StepPhysics(left);
        Check(state.MatchState==AGameState.EMatchState.WaitingPostMatch,"player_death_ends_match","state="+state.MatchState);
        Check(state.RedAIScore-before==1,"final_kill_scores_once","score_delta="+(state.RedAIScore-before));
        Remove(left,a);Remove(right,b);Remove(victim,player);
        state.SetMatchState(AGameState.EMatchState.InProgress);
    }

    private static void TransferGuards()
    {
        var transfer=typeof(SoulPlayerController).GetMethod("TrySoulTransfer",BindingFlags.Instance|BindingFlags.Public);
        if(transfer==null) throw new MissingMethodException("TrySoulTransfer");
        var pawn=Spawn(new Vector3(-4,0,-4),true); var target=Spawn(new Vector3(4,0,4),true);
        var player=new GameObject("TransferPlayer").AddComponent<SoulPlayerController>();player.BeginPlay();player.Possess(pawn);
        var ai=AI(target,EFaction.RedAI);
        Func<CombatPawn,bool> attempt=t=>(bool)transfer.Invoke(player,new object[]{t});
        Check(!attempt(null) && player.ControlledPawn==pawn,"null_target_preserves_body","body="+player.ControlledPawn.name);
        Check(!attempt(pawn) && player.ControlledPawn==pawn,"self_target_preserves_body","body="+player.ControlledPawn.name);
        ai.FactionId=EFaction.Player;
        Check(!attempt(target) && player.ControlledPawn==pawn && target.Controller==ai,"friendly_target_rejected","body="+player.ControlledPawn.name);
        ai.FactionId=EFaction.RedAI;
        target.enabled=false;
        Check(!attempt(target) && player.ControlledPawn==pawn && target.Controller==ai,"disabled_target_rejected","body="+player.ControlledPawn.name);
        target.enabled=true;
        Time.timeScale=0f;
        Check(!attempt(target) && player.ControlledPawn==pawn,"paused_transfer_rejected","body="+player.ControlledPawn.name);
        Time.timeScale=1f;
        state.SetMatchState(AGameState.EMatchState.WaitingPostMatch);
        Check(!attempt(target) && player.ControlledPawn==pawn,"ended_transfer_rejected","body="+player.ControlledPawn.name);
        state.SetMatchState(AGameState.EMatchState.InProgress);
        int score=state.PlayerScore;
        Check(attempt(target) && player.ControlledPawn==target && target.Controller==player && pawn.Controller==null,"valid_transfer_switches_body","body="+player.ControlledPawn.name);
        Check(state.PlayerScore==score+1,"valid_transfer_scores_once","score_delta="+(state.PlayerScore-score));
        Check(!pawn.GetComponent<Collider>().enabled,"old_shell_has_no_collision","enabled="+pawn.GetComponent<Collider>().enabled);
        var dead=Spawn(new Vector3(5,0,-5),true);var deadAI=AI(dead,EFaction.BlueAI);dead.Die();
        Check(!attempt(dead) && player.ControlledPawn==target,"dead_target_rejected","body="+player.ControlledPawn.name);
        Remove(dead,deadAI);Remove(pawn);Remove(target,player);if(ai!=null)Object.DestroyImmediate(ai.gameObject);
        state.SetMatchState(AGameState.EMatchState.InProgress);
    }

    private static void CrushingCollision()
    {
        CombatPawn heavy = Spawn(Vector3.zero, true);
        CombatPawn light = Spawn(new Vector3(2f, 0f, 0f), false);
        var heavyController = new GameObject("RedAI").AddComponent<SimpleAIController>();
        var lightController = new GameObject("BlueAI").AddComponent<SimpleAIController>();
        heavyController.FactionId = EFaction.RedAI;
        lightController.FactionId = EFaction.BlueAI;
        heavyController.Possess(heavy);
        lightController.Possess(light);
        FieldInfo dying = typeof(CombatPawn).GetField("isDying", PrivateInstance);
        for (int i = 0; i < 50 && !(bool)dying.GetValue(light); i++)
        {
            heavy.Move(Vector3.right, Step);
            StepPhysics(heavy);
        }
        Check((bool)dying.GetValue(light) && light.Controller == null,
            "enemy_crushing_collision", "lightDying=" + dying.GetValue(light) + " lightController=" + light.Controller);
        Remove(heavy, heavyController);
        Remove(light, lightController);
    }
}
