using GamePlayArchitecture;
using System;
using UnityEngine;
using Random = UnityEngine.Random;

public class SurvivalGameMode : AGameMode
{
    public override Type GameStateClass => typeof(SurvivalGameState);
    public new SurvivalGameState GameState => base.GameState as SurvivalGameState;

    private ActorPool<CombatPawn> _heavyPawnPool;
    private ActorPool<CombatPawn> _lightPawnPool;
    private ActorPool<SimpleAIController> _aiControllerPool;
    private Transform _poolRoot;
    private TimerHandle _spawnTimer = TimerHandle.Invalid;

    public override void BeginPlay()
    {
        base.BeginPlay();
        EnsurePools();
        StartMatch();

        CombatPawn playerBody = CreatePawn(Vector3.zero, isHeavy: false);
        SoulPlayerController playerSoul = new GameObject("Player_Controller").AddComponent<SoulPlayerController>();
        playerSoul.FactionId = EFaction.Player;
        playerSoul.Possess(playerBody);

        _spawnTimer = TimerSystem.Instance.CreateTimer(3f, SpawnRandomAI, isLoop: true);
    }

    private void EnsurePools()
    {
        if (_heavyPawnPool != null) return;
        _poolRoot = new GameObject("SoulDecay Pools").transform;
        _heavyPawnPool = new ActorPool<CombatPawn>(4, () => CreateInactivePawn(true));
        _lightPawnPool = new ActorPool<CombatPawn>(4, () => CreateInactivePawn(false));
        _aiControllerPool = new ActorPool<SimpleAIController>(8, () =>
        {
            var go = new GameObject("AI_Controller");
            go.SetActive(false);
            go.transform.SetParent(_poolRoot, false);
            return go.AddComponent<SimpleAIController>();
        });
    }

    private CombatPawn CreateInactivePawn(bool isHeavy)
    {
        var go = GameObject.CreatePrimitive(isHeavy ? PrimitiveType.Cube : PrimitiveType.Sphere);
        go.SetActive(false);
        go.transform.SetParent(_poolRoot, false);
        return go.AddComponent<CombatPawn>();
    }

    private CombatPawn CreatePawn(Vector3 position, bool isHeavy)
    {
        EnsurePools();
        var pool = isHeavy ? _heavyPawnPool : _lightPawnPool;
        return pool.Acquire(pawn =>
        {
            pawn.name = isHeavy ? "HeavyPawn" : "LightPawn";
            pawn.transform.localScale = Vector3.one * (isHeavy ? 1.5f : 0.8f);
            pawn.MoveSpeed = isHeavy ? 3f : 8f;
            // Preserve the tuning of the previously active, non-pooled Demo path.
            pawn.MaxLifespan = isHeavy ? 30f : 5f;
            PlacePawnOnGround(pawn, position);
        });
    }

    private SimpleAIController GetOrCreateAIController()
    {
        EnsurePools();
        return _aiControllerPool.Acquire(ai => ai.name = "AI_Controller");
    }

    private void SpawnRandomAI()
    {
        if (GameState == null || GameState.MatchState != AGameState.EMatchState.InProgress) return;
        Vector3 position = new Vector3(Random.Range(-10f, 10f), 0f, Random.Range(-10f, 10f));
        CombatPawn body = CreatePawn(position, Random.value > 0.5f);
        SimpleAIController soul = GetOrCreateAIController();
        if (body == null || soul == null)
        {
            if (body != null) body.Despawn();
            if (soul != null) soul.Despawn();
            return;
        }
        soul.FactionId = Random.value > 0.5f ? EFaction.RedAI : EFaction.BlueAI;
        soul.Possess(body);
    }

    public override void EndMatch()
    {
        if (GameState != null && GameState.MatchState == AGameState.EMatchState.WaitingPostMatch) return;
        base.EndMatch();
        foreach (CombatPawn pawn in FindObjectsOfType<CombatPawn>()) pawn.StopSimulation();
        StopSpawner();
    }

    private static void PlacePawnOnGround(CombatPawn pawn, Vector3 groundPosition)
    {
        // Frozen Y requires clearance before the first physics step, on every rental.
        Collider bodyCollider = pawn.GetComponent<Collider>();
        float halfHeight = pawn.transform.lossyScale.y * 0.5f;
        Vector3 centre = groundPosition + Vector3.up * (halfHeight + bodyCollider.contactOffset);
        pawn.transform.position = centre;
        pawn.GetComponent<Rigidbody>().position = centre;
    }

    private void StopSpawner()
    {
        if (_spawnTimer != TimerHandle.Invalid && TimerSystem.HasInstance)
            TimerSystem.Instance.StopTimer(_spawnTimer);
        _spawnTimer = TimerHandle.Invalid;
    }

    protected override void OnDestroy()
    {
        StopSpawner();
        // Each pool also cancels delayed corpse returns and destroys idle instances.
        try { _heavyPawnPool?.Dispose(); }
        finally
        {
            try { _lightPawnPool?.Dispose(); }
            finally
            {
                try { _aiControllerPool?.Dispose(); }
                finally
                {
                    if (_poolRoot != null) Destroy(_poolRoot.gameObject);
                    base.OnDestroy();
                }
            }
        }
    }
}
