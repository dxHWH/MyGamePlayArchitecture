using UnityEngine;

namespace GamePlayArchitecture
{
    public class APawn : AActor
    {
        private PawnMovement _movement;
        public AController Controller { get; private set; }
        public virtual bool CanBePossessed => isActiveAndEnabled && !IsRetiring;

        /// <summary>移动权限集中在 Pawn；子类可追加死亡、眩晕、比赛结束等玩法条件。</summary>
        public virtual bool CanMove => CanBePossessed && IsTickEnabled && Controller != null
            && Controller.ControlledPawn == this && Controller.CanSubmitMovement;

        public PawnMovement Movement
        {
            get
            {
                if (_movement == null) _movement = GetComponent<PawnMovement>();
                if (_movement != null) _movement.Initialize(this);
                return _movement;
            }
        }

        /// <summary>设置本次移动意图：世界空间方向，长度 0..1；会覆盖旧值，松键时必须提交零。</summary>
        public bool SetMovementInput(Vector3 worldDirection)
        {
            var movement = Movement;
            return movement != null && movement.SetInput(worldDirection);
        }

        public override void BeginPlay()
        {
            base.BeginPlay();
            // 兼容非激活工厂：移动组件可能尚未执行过 Unity 的 Awake/OnEnable。
            _ = Movement;
        }

        /// <summary>派生 Pawn 若覆写 Tick，需调用 base 才会驱动对应的移动组件。</summary>
        public override void Tick(float deltaTime)
        {
            base.Tick(deltaTime);
            Movement?.Simulate(TickPhases.Update, deltaTime);
        }

        public override void FixedTick(float fixedDeltaTime)
        {
            base.FixedTick(fixedDeltaTime);
            Movement?.Simulate(TickPhases.Fixed, fixedDeltaTime);
        }

        public override void StopSimulation()
        {
            Movement?.StopMovement();
            base.StopSimulation();
        }

        protected override void OnPoolAcquire()
        {
            base.OnPoolAcquire();
            Movement?.ResetForReuse();
        }

        // Public entry points always maintain both sides of the relationship.
        public void PossessedBy(AController newController) => newController?.Possess(this);
        public void UnPossessed() => Controller?.UnPossess();

        internal void BindController(AController controller) => Controller = controller;
        internal void NotifyPossessed(AController controller) => OnPossess(controller);
        internal void NotifyUnPossessed(AController previousController) => OnUnPossess(previousController);

        protected virtual void OnPossess(AController newController) { }

        /// <summary>Both references are already cleared. Use the argument to inspect the old owner.</summary>
        protected virtual void OnUnPossess(AController previousController) => OnUnPossess();

        // Retained for existing Pawn subclasses that do not need the previous controller.
        protected virtual void OnUnPossess() { }

        protected override void OnRetire()
        {
            Controller?.UnPossess();
            base.OnRetire();
        }

        protected override void OnPoolRelease()
        {
            Controller?.UnPossess();
            base.OnPoolRelease();
        }

        protected override void OnDestroy()
        {
            Controller?.UnPossess();
            base.OnDestroy();
        }
    }
}
