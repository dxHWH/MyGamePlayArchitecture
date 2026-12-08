using UnityEngine;

namespace GamePlayArchitecture
{
    public class AController : AActor
    {
        public APawn ControlledPawn { get; private set; }
        private bool _changingPossession;

        /// <summary>玩家输入和 AI 共用的提交权限；输入控制器还可检查输入源是否可用。</summary>
        public virtual bool CanSubmitMovement => isActiveAndEnabled && IsTickEnabled && !IsRetiring && Time.timeScale > 0f;

        /// <summary>只提交意图，不负责速度、deltaTime、Transform 或刚体的具体运动。</summary>
        public bool SubmitMovementInput(Vector3 worldDirection)
        {
            var pawn = ControlledPawn;
            if (pawn == null || pawn.Controller != this) return false;
            if (!CanSubmitMovement)
            {
                pawn.StopSimulation();
                return false;
            }
            return pawn.SetMovementInput(worldDirection);
        }

        /// <summary>Callbacks may detach, but a new transfer must wait until this transfer completes.</summary>
        public void Possess(APawn pawnToPossess)
        {
            if (_changingPossession || IsRetiring || !isActiveAndEnabled ||
                pawnToPossess == null || !pawnToPossess.CanBePossessed ||
                ControlledPawn == pawnToPossess) return;

            _changingPossession = true;
            try
            {
                UnPossess();
                if (pawnToPossess.Controller != null) pawnToPossess.Controller.UnPossess();

                // Unpossess callbacks can retire either participant.
                if (IsRetiring || !isActiveAndEnabled || pawnToPossess == null ||
                    !pawnToPossess.CanBePossessed || pawnToPossess.Controller != null) return;

                ControlledPawn = pawnToPossess;
                pawnToPossess.BindController(this);
                pawnToPossess.StopSimulation();
                pawnToPossess.NotifyPossessed(this);
                if (ControlledPawn == pawnToPossess && pawnToPossess.Controller == this)
                    OnPossess(pawnToPossess);
            }
            finally
            {
                _changingPossession = false;
            }
        }

        public void UnPossess()
        {
            APawn previousPawn = ControlledPawn;
            if (previousPawn == null) return;

            bool wasChanging = _changingPossession;
            _changingPossession = true;
            // Publish a consistent detached state BEFORE either notification can recycle an Actor.
            ControlledPawn = null;
            bool ownedPawn = previousPawn.Controller == this;
            if (ownedPawn) previousPawn.BindController(null);
            try
            {
                if (ownedPawn)
                {
                    previousPawn.StopSimulation();
                    previousPawn.NotifyUnPossessed(this);
                }
            }
            finally
            {
                try { OnUnPossess(previousPawn); }
                finally { _changingPossession = wasChanging; }
            }
        }

        public override void StopSimulation()
        {
            ControlledPawn?.StopSimulation();
            base.StopSimulation();
        }

        protected override void OnRetire()
        {
            UnPossess();
            base.OnRetire();
        }

        protected override void OnPoolRelease()
        {
            UnPossess();
            base.OnPoolRelease();
        }

        protected override void OnDestroy()
        {
            UnPossess();
            base.OnDestroy();
        }

        protected virtual void OnPossess(APawn pawn) { }
        protected virtual void OnUnPossess(APawn pawn) { }
    }
}
