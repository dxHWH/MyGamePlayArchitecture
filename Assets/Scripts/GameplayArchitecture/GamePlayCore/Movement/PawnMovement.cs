using UnityEngine;

namespace GamePlayArchitecture
{
    /// <summary>
    /// Pawn 的移动执行器，只接收世界空间意图，不读取键盘、手柄或 AI。
    /// 不实现 Unity Update/FixedUpdate，由 Pawn 转发 World 的对应阶段，避免重复驱动。
    /// </summary>
    [DisallowMultipleComponent]
    public abstract class PawnMovement : MonoBehaviour
    {
        [SerializeField, Min(0f)] private float _moveSpeed = 5f;
        private APawn _pawn;
        private Vector3 _inputDirection;
        private bool _initialized;
        private bool _initializing;
        private bool _initiallyEnabled;

        public float MoveSpeed
        {
            get => _moveSpeed;
            set => _moveSpeed = IsFinite(value) ? Mathf.Max(0f, value) : 0f;
        }

        /// <summary>已限幅的世界空间输入；长度保留摇杆推力，不累计，也不乘 deltaTime。</summary>
        public Vector3 InputDirection => _inputDirection;
        public abstract TickPhases RequiredTickPhase { get; }
        protected APawn Pawn => _pawn;
        protected virtual bool CanDrive => true;

        internal void Initialize(APawn pawn)
        {
            if (_initialized || _initializing) return;
            _pawn = pawn;
            _initiallyEnabled = enabled;
            _initializing = true;
            try
            {
                InitializeBackend();
                _initialized = true;
            }
            finally { _initializing = false; }
            EnableRequiredPhase();
        }

        protected virtual void OnEnable()
        {
            var pawn = GetComponent<APawn>();
            if (pawn != null) Initialize(pawn);
            EnableRequiredPhase();
        }

        private void EnableRequiredPhase()
        {
            // 只在绑定、启用和复用时补齐阶段，不在 Tick 中覆盖用户主动关闭阶段的选择。
            if (_pawn != null && enabled) _pawn.EnabledTickPhases |= RequiredTickPhase;
        }

        internal bool SetInput(Vector3 worldDirection)
        {
            if (_pawn == null || !_pawn.CanMove || !isActiveAndEnabled || !CanDrive ||
                !IsFinite(worldDirection.x) || !IsFinite(worldDirection.y) || !IsFinite(worldDirection.z))
            {
                StopMovement();
                return false;
            }
            _inputDirection = Vector3.ClampMagnitude(ProjectInput(worldDirection), 1f);
            return true;
        }

        internal void Simulate(TickPhases phase, float deltaTime)
        {
            if (phase != RequiredTickPhase) return;
            if (_pawn == null || !_pawn.CanMove || !isActiveAndEnabled || !CanDrive ||
                deltaTime <= 0f || !IsFinite(deltaTime))
            {
                StopMovement();
                return;
            }
            ApplyMovement(_inputDirection, deltaTime);
        }

        /// <summary>生命周期停止：清空意图以及执行器持有的速度，区别于普通松键的零输入。</summary>
        public void StopMovement()
        {
            _inputDirection = Vector3.zero;
            StopBackend();
        }

        internal void ResetForReuse()
        {
            StopMovement();
            // 恢复工厂/Prefab 初次绑定时的启用状态；每次租用的 configure 仍可重新设置。
            enabled = _initiallyEnabled;
            EnableRequiredPhase();
        }

        protected virtual void OnDisable() => StopMovement();
        protected virtual void OnDestroy() => StopMovement();
        protected virtual void InitializeBackend() { }
        protected virtual Vector3 ProjectInput(Vector3 input) => input;
        protected abstract void ApplyMovement(Vector3 input, float deltaTime);
        protected virtual void StopBackend() { }
        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
    }
}
