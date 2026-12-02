using System;
using UnityEngine;

namespace GamePlayArchitecture
{
    [Flags]
    public enum TickPhases
    {
        None = 0,
        Update = 1,
        Fixed = 2,
        Late = 4,
        All = Update | Fixed | Late
    }

    public class AActor : MonoBehaviour
    {
        private bool _isTickEnabled = true;
        private bool _isBeginningPlay;
        private TickPhases _enabledTickPhases = TickPhases.Update;
        internal Action<float> PoolReturnRequested;
        internal bool HasFailedBeginPlay { get; private set; }

        /// <summary>BeginPlay runs once per physical instance, including pooled actors.</summary>
        public bool HasBegunPlay { get; private set; }
        public bool IsRetiring { get; private set; }
        public bool IsPoolManaged => PoolReturnRequested != null;
        public TickPhases EnabledTickPhases
        {
            get => _enabledTickPhases;
            set
            {
                bool removedPhase = (_enabledTickPhases & ~value) != 0;
                _enabledTickPhases = value;
                if (removedPhase) StopSimulation();
            }
        }

        /// <summary>Master switch for all phases. Stopping dispatch must also stop simulation.</summary>
        public bool IsTickEnabled
        {
            get => _isTickEnabled;
            set
            {
                if (_isTickEnabled == value) return;
                _isTickEnabled = value;
                if (!value) StopSimulation();
            }
        }

        protected virtual void OnEnable()
        {
            if (!IsRetiring) World.RegisterAActor(this);
        }

        protected virtual void Start()
        {
            // Idempotent fallback for actors enabled before the World exists.
            if (!IsRetiring) World.RegisterAActor(this);
        }

        protected virtual void OnDisable()
        {
            World.UnregisterAActor(this);
            StopSimulation();
        }

        protected virtual void OnDestroy()
        {
            World.UnregisterAActor(this);
        }

        internal void EnsureBeginPlay()
        {
            if (HasBegunPlay || _isBeginningPlay || HasFailedBeginPlay) return;
            _isBeginningPlay = true;
            try
            {
                BeginPlay();
                HasBegunPlay = true;
            }
            catch
            {
                HasBegunPlay = false;
                HasFailedBeginPlay = true;
                throw;
            }
            finally { _isBeginningPlay = false; }
        }

        public virtual void BeginPlay()
        {
            HasBegunPlay = true;
        }

        public virtual void Tick(float deltaTime) { }
        public virtual void FixedTick(float fixedDeltaTime) { }
        public virtual void LateTick(float deltaTime) { }

        /// <summary>Clear movement/forces when dispatch stops; override for physical actors.</summary>
        public virtual void StopSimulation() { }

        /// <summary>
        /// Immediately remove an actor from gameplay. Actual pool return is deferred until
        /// the current callbacks have finished; the instance cannot be acquired meanwhile.
        /// </summary>
        public void Retire()
        {
            if (IsRetiring) return;
            IsRetiring = true;
            World.UnregisterAActor(this);
            StopSimulation();
            OnRetire();
        }

        public void Despawn(float delay = 0f)
        {
            if (float.IsNaN(delay) || float.IsInfinity(delay) || delay < 0f)
                throw new ArgumentOutOfRangeException(nameof(delay));
            if (PoolReturnRequested != null)
            {
                PoolReturnRequested(delay);
                return;
            }
            Retire();
            Destroy(gameObject, delay);
        }

        internal void PrepareForPoolAcquire()
        {
            IsRetiring = false;
            enabled = true;
            IsTickEnabled = true;
            OnPoolAcquire();
        }

        internal void PrepareForPoolRelease()
        {
            OnPoolRelease();
        }

        protected virtual void OnRetire() { }

        /// <summary>Per-lease reset, called while inactive, before configuration and activation.</summary>
        protected virtual void OnPoolAcquire() { }

        /// <summary>Per-lease cleanup, called while inactive at the deferred return boundary.</summary>
        protected virtual void OnPoolRelease() { }

        public void SetActorTickEnabled(bool enabled)
        {
            IsTickEnabled = enabled;
        }
    }
}
