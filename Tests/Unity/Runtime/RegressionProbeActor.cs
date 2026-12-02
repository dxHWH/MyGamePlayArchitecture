using System;
using GamePlayArchitecture;

// Copied only into the isolated validation project by Run-UnityRegression.ps1.
public sealed class RegressionProbeActor : AActor
{
    public int Begins, Updates, FixedUpdates, LateUpdates, Acquires, Releases, Stops, Retires;
    public bool Configured, BeganConfigured, AcquireWasInactive, ReleaseWasInactive;
    public bool ThrowOnBegin;
    public float LastFixedDelta;
    public Action OnUpdateAction;
    public Action OnAcquireAction;
    public Action OnReleaseAction;
    public Action OnRetireAction;

    public override void BeginPlay()
    {
        base.BeginPlay();
        Begins++;
        BeganConfigured = Configured;
        if (ThrowOnBegin) throw new InvalidOperationException("EXPECTED_REGRESSION_BEGINPLAY_FAILURE");
    }

    public override void Tick(float deltaTime)
    {
        Updates++;
        OnUpdateAction?.Invoke();
    }

    public override void FixedTick(float deltaTime)
    {
        FixedUpdates++;
        LastFixedDelta = deltaTime;
    }

    public override void LateTick(float deltaTime) { LateUpdates++; }
    public override void StopSimulation() { Stops++; }

    protected override void OnPoolAcquire()
    {
        base.OnPoolAcquire();
        Acquires++;
        Configured = false;
        AcquireWasInactive = !gameObject.activeInHierarchy;
        OnAcquireAction?.Invoke();
    }

    protected override void OnPoolRelease()
    {
        base.OnPoolRelease();
        Releases++;
        ReleaseWasInactive = !gameObject.activeInHierarchy;
        OnReleaseAction?.Invoke();
    }

    protected override void OnRetire()
    {
        base.OnRetire();
        Retires++;
        OnRetireAction?.Invoke();
    }
}

public sealed class RegressionPossessionPawn : APawn
{
    public bool PossessSawBothReferences;
    public bool UnpossessSawDetachedReferences;

    protected override void OnPossess(AController newController)
    {
        PossessSawBothReferences = Controller == newController && newController.ControlledPawn == this;
        base.OnPossess(newController);
    }

    protected override void OnUnPossess(AController previousController)
    {
        UnpossessSawDetachedReferences = Controller == null && previousController.ControlledPawn == null;
        base.OnUnPossess(previousController);
    }
}

public sealed class RegressionPossessionController : AController
{
    public APawn ReentrantTarget;
    public bool UnpossessSawDetachedReferences;

    protected override void OnUnPossess(APawn pawn)
    {
        UnpossessSawDetachedReferences = ControlledPawn == null && pawn.Controller == null;
        if (ReentrantTarget != null) Possess(ReentrantTarget);
        base.OnUnPossess(pawn);
    }
}
