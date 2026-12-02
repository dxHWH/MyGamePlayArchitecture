namespace GamePlayArchitecture
{
    public class APawn : AActor
    {
        public AController Controller { get; private set; }
        public virtual bool CanBePossessed => isActiveAndEnabled && !IsRetiring;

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
