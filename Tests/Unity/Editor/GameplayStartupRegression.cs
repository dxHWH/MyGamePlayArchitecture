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
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

// Real native PlayerLoop smoke: no manual Tick, World callback, timer tick, or Physics.Simulate.
[InitializeOnLoad]
public static class GameplayStartupRegression
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<string> Results = new List<string>();
    private static readonly List<CombatPawn> Corpses = new List<CombatPawn>();
    private static int stage, failures, lastFrame = -1, transfers;
    private static float stageAt;
    private static double deadline;
    private static SurvivalGameMode mode;
    private static SoulPlayerController player;
    private static Keyboard keyboard;
    private static Vector3 movementStart;
    private static CombatPawn scratch, previousScratch;
    private static World previousWorld;
    private static AActor[] previousActors;
    private static DemoGameMode demo;
    private static AController demoController;
    private static APawn demoPawn;

    static GameplayStartupRegression()
    {
        EditorApplication.playModeStateChanged += change =>
        {
            if (change != PlayModeStateChange.EnteredPlayMode ||
                !SessionState.GetBool("GameplayStartupRegressionPending", false)) return;
            SessionState.EraseBool("GameplayStartupRegressionPending");
            UnityEngine.Random.InitState(2701);
            // Match InputSystem's own InputTestFixture: batchmode has no focused Game View.
            // Leave native event processing enabled while routing injected input to gameplay.
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            deadline = EditorApplication.timeSinceStartup + 35;
            Application.logMessageReceived += OnLog;
            EditorApplication.update += Advance;
        };
    }

    public static void RunPlayMode()
    {
        EditorSceneManager.OpenScene("Assets/Scenes/SoulDecayScene.unity");
        SessionState.SetBool("GameplayStartupRegressionPending", true);
        EditorApplication.EnterPlaymode();
    }

    private static void Record(string text)
    {
        Results.Add(text);
        Debug.Log("[GameplayStartupRegression] " + text);
    }

    private static void Check(bool condition, string name, string detail)
    {
        if (!condition) failures++;
        Record((condition ? "PASS " : "FAIL ") + name + " " + detail);
    }

    private static void OnLog(string condition, string stackTrace, LogType type)
    {
        if (type != LogType.Error && type != LogType.Exception && type != LogType.Assert) return;
        failures++;
        Results.Add("UNITY_ERROR " + condition + "\n" + stackTrace);
    }

    private static void Next(int value)
    {
        stage = value;
        stageAt = Time.time;
    }

    private static CombatPawn Spawn(Vector3 position, bool heavy)
    {
        return (CombatPawn)typeof(SurvivalGameMode).GetMethod("CreatePawn", PrivateInstance)
            .Invoke(mode, new object[] { position, heavy });
    }

    private static SimpleAIController Own(CombatPawn pawn)
    {
        var ai = (SimpleAIController)typeof(SurvivalGameMode).GetMethod("GetOrCreateAIController", PrivateInstance).Invoke(mode, null);
        ai.FactionId = EFaction.RedAI;
        ai.Possess(pawn);
        return ai;
    }

    private static void Advance()
    {
        if (EditorApplication.timeSinceStartup > deadline)
        {
            Check(false, "native_loop_completed_before_timeout", "stage=" + stage);
            Finish();
            return;
        }
        if (!Application.isPlaying || lastFrame == Time.frameCount) return;
        lastFrame = Time.frameCount;
        try
        {
            switch (stage)
            {
                case 0:
                    mode = Object.FindObjectOfType<SurvivalGameMode>();
                    player = Object.FindObjectOfType<SoulPlayerController>();
                    if (mode == null || !mode.HasBegunPlay || player == null || !player.HasBegunPlay || player.ControlledPawn == null) return;
                    Check(Physics.simulationMode == SimulationMode.FixedUpdate, "native_physics_auto_simulation", "mode=" + Physics.simulationMode);
                    Check(Object.FindObjectsOfType<World>().Length == 1 && World.Instance.AuthorityGameMode == mode,
                        "native_soul_start_has_one_world", "worlds=" + Object.FindObjectsOfType<World>().Length);
                    Check(mode.GameState.MatchState == AGameState.EMatchState.InProgress && player.ControlledPawn.IsPoolManaged,
                        "native_initial_player_uses_pool", "body=" + player.ControlledPawn.name);
                    keyboard = InputSystem.AddDevice<Keyboard>();
                    movementStart = player.ControlledPawn.GetComponent<Rigidbody>().position;
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.D));
                    Next(1);
                    break;
                case 1:
                    if (Time.time - stageAt < 0.25f) return;
                    float distance = player.ControlledPawn.GetComponent<Rigidbody>().position.x - movementStart.x;
                    var movingPawn = (CombatPawn)player.ControlledPawn;
                    string movementDetail = "distance=" + distance;
                    if (distance <= 0.3f || distance >= 4f)
                        movementDetail += " action=" + player._moveAction.ReadValue<Vector2>() + " key=" + keyboard.dKey.isPressed +
                            " canAct=" + movingPawn.CanAct + " phases=" + movingPawn.EnabledTickPhases +
                            " pawnTick=" + movingPawn.IsTickEnabled + " controllerTick=" + player.IsTickEnabled +
                            " velocity=" + movingPawn.GetComponent<Rigidbody>().velocity;
                    Check(distance > 0.3f && distance < 4f, "native_world_input_fixed_physics_moves_body", movementDetail);
                    InputSystem.QueueStateEvent(keyboard, new KeyboardState());
                    Next(2);
                    break;
                case 2:
                    if (Time.time - stageAt < 0.1f) return;
                    movementStart = player.ControlledPawn.GetComponent<Rigidbody>().position;
                    Next(3);
                    break;
                case 3:
                    if (Time.time - stageAt < 0.1f) return;
                    float drift = Vector3.Distance(movementStart, player.ControlledPawn.GetComponent<Rigidbody>().position);
                    Check(drift < 0.01f, "native_keyboard_release_stops_body", "drift=" + drift);
                    InputSystem.RemoveDevice(keyboard); keyboard = null;
                    // Use the normal possession path to avoid the five-second starter-body
                    // lifetime and random enemy contact making this scheduler test flaky.
                    var stableBody = Spawn(new Vector3(-6f, 0f, -6f), true);
                    Own(stableBody);
                    Check(player.TrySoulTransfer(stableBody), "native_player_enters_long_lived_body", "body=" + stableBody.name);
                    Next(4);
                    break;
                case 4:
                    var enemies = Object.FindObjectsOfType<SimpleAIController>();
                    if (enemies.Length == 0) return;
                    var spawned = Array.Find(enemies, ai => ai.IsPoolManaged && ai.ControlledPawn != null && !ai.IsRetiring);
                    if (spawned == null || !spawned.HasBegunPlay || !spawned.ControlledPawn.HasBegunPlay) return;
                    Check(spawned.ControlledPawn.IsPoolManaged && spawned.HasBegunPlay,
                        "native_spawner_uses_body_and_controller_pools", "body=" + spawned.ControlledPawn.name);
                    // Isolate the reuse loop after validating the real timer-driven spawner.
                    typeof(SurvivalGameMode).GetMethod("StopSpawner", PrivateInstance).Invoke(mode, null);
                    spawned.ControlledPawn.Despawn();
                    Next(5);
                    break;
                case 5:
                    CombatPawn from = (CombatPawn)player.ControlledPawn;
                    var target = Spawn(new Vector3(4f, 0f, 4f), true);
                    var targetAI = Own(target);
                    bool switched = player.TrySoulTransfer(target);
                    Check(switched && from.IsRetiring && !from.GetComponent<Collider>().enabled && targetAI.ControlledPawn == null,
                        "native_transfer_" + transfers, "success=" + switched);
                    Corpses.Add(from);
                    scratch = Spawn(new Vector3(-7f, 0f, -7f), false);
                    Own(scratch);
                    if (previousScratch != null)
                        Check(ReferenceEquals(previousScratch, scratch), "native_death_reuses_body_" + transfers, "same=" + ReferenceEquals(previousScratch, scratch));
                    scratch.Die();
                    previousScratch = scratch;
                    transfers++;
                    if (transfers == 10) Next(6);
                    break;
                case 6:
                    if (Time.time - stageAt < 3.2f) return;
                    Check(Corpses.TrueForAll(pawn => pawn != null && !pawn.gameObject.activeSelf && pawn.IsRetiring),
                        "native_delayed_corpses_return_without_destroy", "corpses=" + Corpses.Count);
                    var reused = Spawn(new Vector3(-4f, 0f, 4f), true);
                    Check(Corpses.Contains(reused) && reused.IsAlive && !reused.IsRetiring && reused.GetComponent<Collider>().enabled,
                        "native_corpse_can_be_reused_after_delay", "reused=" + Corpses.Contains(reused));
                    Own(reused);
                    reused.Despawn();
                    previousWorld = World.Instance;
                    previousActors = Object.FindObjectsOfType<AActor>(true);
                    SceneManager.LoadScene("GamePlayTest2Scene");
                    Next(7);
                    break;
                case 7:
                    demo = Object.FindObjectOfType<DemoGameMode>();
                    if (demo == null || !demo.HasBegunPlay || demo.GameState == null || demo.GameState.MatchState != AGameState.EMatchState.InProgress) return;
                    demoController = (AController)typeof(DemoGameMode).GetField("_pendingController", PrivateInstance).GetValue(demo);
                    demoPawn = (APawn)typeof(DemoGameMode).GetField("_pendingPawn", PrivateInstance).GetValue(demo);
                    if (demoController == null || demoPawn == null || !demoController.HasBegunPlay || !demoPawn.HasBegunPlay) return;
                    Check(previousWorld == null && Object.FindObjectsOfType<World>().Length == 1,
                        "scene_switch_replaces_world_once", "worlds=" + Object.FindObjectsOfType<World>().Length);
                    Check(Array.TrueForAll(previousActors, actor => actor == null) && Object.FindObjectsOfType<CombatPawn>(true).Length == 0,
                        "scene_switch_destroys_active_idle_and_pending_pool_actors", "remaining=" + Object.FindObjectsOfType<CombatPawn>(true).Length);
                    Check(demoController.HasBegunPlay && demoPawn.HasBegunPlay,
                        "demo2_prefabs_begin_under_world_dispatch", "pawn=" + demoPawn.name);
                    GamePlayArchitecture.EventSystem.Instance.Trigger(new PlayerRequestControlEventArgs());
                    Next(8);
                    break;
                case 8:
                    if (demoController.ControlledPawn != demoPawn) return;
                    Check(demoPawn.Controller == demoController, "demo2_event_possession_still_works", "pawn=" + demoPawn.name);
                    previousWorld = World.Instance;
                    SceneManager.LoadScene("SoulDecayScene");
                    Next(9);
                    break;
                case 9:
                    mode = Object.FindObjectOfType<SurvivalGameMode>();
                    player = Object.FindObjectOfType<SoulPlayerController>();
                    if (mode == null || !mode.HasBegunPlay || player == null || !player.HasBegunPlay || player.ControlledPawn == null) return;
                    Check(previousWorld == null && Object.FindObjectsOfType<World>().Length == 1 &&
                        World.Instance.AuthorityGameMode == mode && mode.GameState.MatchState == AGameState.EMatchState.InProgress,
                        "soul_scene_reload_initializes_fresh_world", "worlds=" + Object.FindObjectsOfType<World>().Length);
                    Check(player.ControlledPawn.IsPoolManaged && Object.FindObjectsOfType<CombatPawn>().Length == 1 &&
                        Object.FindObjectsOfType<SimpleAIController>().Length == 0,
                        "soul_reload_has_only_fresh_initial_player", "active_bodies=" + Object.FindObjectsOfType<CombatPawn>().Length);
                    Finish();
                    break;
            }
        }
        catch (Exception error)
        {
            failures++;
            Record("HARNESS_EXCEPTION stage=" + stage + " " + error);
            Finish();
        }
    }

    private static void Finish()
    {
        EditorApplication.update -= Advance;
        Application.logMessageReceived -= OnLog;
        if (keyboard != null) InputSystem.RemoveDevice(keyboard);
        Record("SUMMARY passed=" + Results.FindAll(result => result.StartsWith("PASS ")).Count + " failures=" + failures);
        File.WriteAllLines("gameplay-startup-results.txt", Results);
        EditorApplication.Exit(failures == 0 ? 0 : 1);
    }
}
