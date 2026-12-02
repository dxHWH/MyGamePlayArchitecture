using UnityEngine;
using GamePlayArchitecture;


[RequireComponent(typeof(Rigidbody))]
public class CombatPawn : APawn
{
    [Header("肉体属性")]
    public float MoveSpeed = 5f;
    public float MaxLifespan = 5f; // 肉体保质期
    bool isDying = false;//爆炸中，防止重复触发死亡逻辑

    public bool IsAlive => !isDying;
    public override bool CanBePossessed => base.CanBePossessed && IsAlive && IsTickEnabled
        && SurvivalGameState.AllowsGameplay;
    public bool CanAct => CanBePossessed && Controller != null
        && Controller.isActiveAndEnabled && Controller.IsTickEnabled
        && Controller.ControlledPawn == this;

    private Renderer _renderer;
    private Rigidbody _rigidbody;
    private Vector3 _moveDirection;
    private TimerHandle _decayTimer = TimerHandle.Invalid; // 寿命倒计时把柄

    // 1. 将获取引用的逻辑提前到 Awake
    private void Awake()
    {
        EnsureComponents();
        EnabledTickPhases = TickPhases.Fixed;
    }

    private void EnsureComponents()
    {
        if (_rigidbody != null) return;
        _renderer = GetComponent<Renderer>();
        _rigidbody = GetComponent<Rigidbody>();
        _rigidbody.useGravity = false;
        _rigidbody.constraints = RigidbodyConstraints.FreezeRotation | RigidbodyConstraints.FreezePositionY;
        _rigidbody.interpolation = RigidbodyInterpolation.Interpolate;
        _rigidbody.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        // 如果有 Rigidbody 或 Collider 的获取，也全放这里
    }

    public override void BeginPlay()
    {
        base.BeginPlay();
    }

    public void Move(Vector3 direction, float deltaTime)
    {
        // Controllers submit intent during Tick; only physics moves the body.
        if (!CanAct || Time.timeScale <= 0f)
        {
            ResetMovement();
            return;
        }
        _moveDirection = Vector3.ClampMagnitude(new Vector3(direction.x, 0f, direction.z), 1f);
    }

    public override void FixedTick(float fixedDeltaTime)
    {
        if (!CanAct || Time.timeScale <= 0f)
        {
            ResetMovement();
            return;
        }
        _rigidbody.velocity = _moveDirection * MoveSpeed;
    }

    private void ResetMovement()
    {
        _moveDirection = Vector3.zero;
        if (_rigidbody == null) return;
        _rigidbody.velocity = Vector3.zero;
        _rigidbody.angularVelocity = Vector3.zero;
    }

    public override void StopSimulation()
    {
        ResetMovement();
        base.StopSimulation();
    }

    protected override void OnPoolAcquire()
    {
        base.OnPoolAcquire();
        // Inactive factories do not guarantee Awake has run yet.
        EnsureComponents();
        StopDecayTimer();
        isDying = false;
        EnabledTickPhases = TickPhases.Fixed;
        ResetMovement();
        _rigidbody.detectCollisions = true;
        transform.rotation = Quaternion.identity;
        _rigidbody.rotation = Quaternion.identity;
        foreach (Collider bodyCollider in GetComponentsInChildren<Collider>(true))
            bodyCollider.enabled = true;
        _renderer.material.color = Color.grey;
    }

    protected override void OnRetire()
    {
        isDying = true;
        StopDecayTimer();
        DisableCollision();
        base.OnRetire();
    }

    protected override void OnPoolRelease()
    {
        StopDecayTimer();
        ResetMovement();
        base.OnPoolRelease();
    }

    // 变色逻辑升级：基于接口阵营的解耦变色
    protected override void OnPossess(AController newController)
    {
        base.OnPossess(newController);
        ResetMovement();
        StopDecayTimer();
        _rigidbody.WakeUp();

        if (newController is IFactionMember factionMember)
        {
            switch (factionMember.FactionId)
            {
                case EFaction.Player:
                    _renderer.material.color = Color.cyan;
                    //这里正好利用前两个参数 duration 和 onComplete
                    _decayTimer = TimerSystem.Instance.CreateTimer(MaxLifespan, OnBodyExploded);
                    Log.N($"<color=cyan>成功夺舍！肉体剩余寿命：{MaxLifespan}秒，快寻找下一个目标！</color>");
                    // 把这具身体的倒计时票据，通过事件发给 UI
                    if (EventSystem.HasInstance)
                    {
                        EventSystem.Instance.Trigger(new PlayerLifespanTimerEventArgs(_decayTimer));
                    }
                    // -----------------------------------------------------------
                    break;
                case EFaction.RedAI:
                    _renderer.material.color = Color.red;
                    break;
                case EFaction.BlueAI:
                    _renderer.material.color = Color.blue;
                    break;
            }
        }
    }

 // Assets/Scripts/SoulDecayDemo/CombatPawn.cs

    protected override void OnUnPossess(AController leavingController)
    {
        base.OnUnPossess(leavingController);
        ResetMovement();
        StopDecayTimer();

        if (leavingController is SoulPlayerController)
        {
            // An abandoned player body is retired immediately, even while its visual remains.
            bool leaveCorpse = IsAlive;
            isDying = true;
            _renderer.material.color = Color.black;
            gameObject.name = "Dead Body (Player's Old Shell)";
            DisableCollision();
            if (leaveCorpse) Despawn(3f);
        }
    }

    private void StopDecayTimer()
    {
        if (_decayTimer != TimerHandle.Invalid && TimerSystem.HasInstance)
            TimerSystem.Instance.StopTimer(_decayTimer);
        _decayTimer = TimerHandle.Invalid;
    }

    private void DisableCollision()
    {
        foreach (Collider bodyCollider in GetComponentsInChildren<Collider>(true))
            bodyCollider.enabled = false;
    }

    private void OnBodyExploded()
    {
        Log.N("<color=red>时间到！肉体无法承受灵魂的能量，爆炸了！GAME OVER！</color>");
        Die(true);
    }

    // 
    // 大鱼吃小鱼的物理撞击真实加分（全阵营通用）
    private void OnCollisionEnter(Collision collision)
    {
        ResolveContact(collision);
    }

    private void OnCollisionStay(Collision collision)
    {
        // Possession can change factions without separating the existing contact pair.
        ResolveContact(collision);
    }

    private void ResolveContact(Collision collision)
    {
        if (!CanAct || Time.timeScale <= 0f || !(Controller is IFactionMember mySoul)) return;

        CombatPawn otherPawn = collision.collider.GetComponentInParent<CombatPawn>();
        if (otherPawn == null || otherPawn == this || !otherPawn.CanAct) return;
        if (!(otherPawn.Controller is IFactionMember otherSoul)
            || otherSoul.FactionId == mySoul.FactionId) return;

        // Either side may receive the contact first; a sleeping neighbour may not receive Stay.
        // TryDie claims the victim once, so both callbacks can safely resolve the same contact.
        float mySize = transform.lossyScale.x;
        float otherSize = otherPawn.transform.lossyScale.x;
        if (mySize > otherSize)
            otherPawn.TryDie(otherSoul.FactionId == EFaction.Player, mySoul.FactionId);
        else if (mySize < otherSize)
            TryDie(mySoul.FactionId == EFaction.Player, otherSoul.FactionId);
    }

    public void Die(bool isExplosion = false)
    {
        TryDie(isExplosion, null);
    }

    private bool TryDie(bool isExplosion, EFaction? scoringFaction)
    {
        // Return is deferred: claim the death before another contact can score it again.
        if (!IsAlive || IsRetiring) return false;
        bool wasPlayer = Controller is IFactionMember member && member.FactionId == EFaction.Player;
        isDying = true;
        ResetMovement();
        DisableCollision();
        StopDecayTimer();

        if (isExplosion) Log.N("[CombatPawn] Body expired or player was crushed.");

        // Record the terminal kill while the match is still running, then close the match.
        if (scoringFaction.HasValue && World.HasInstance
            && World.Instance.GameState is SurvivalGameState gameState)
            gameState.AddScore(scoringFaction.Value, 1);

        if (wasPlayer && World.HasInstance)
            World.Instance.AuthorityGameMode?.EndMatch();

        if (Controller != null) Controller.UnPossess();
        Despawn();
        return true;
    }

    protected override void OnDestroy()
    {
        StopDecayTimer();
        base.OnDestroy();
    }
}
