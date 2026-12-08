using UnityEngine;

namespace GamePlayArchitecture
{
    /// <summary>2D 顶视 XY 移动，控制 X、Y 两轴；横版跳跃与重力移动需另写执行器。</summary>
    [RequireComponent(typeof(Rigidbody2D))]
    public sealed class Rigidbody2DPawnMovement : PawnMovement
    {
        private Rigidbody2D _body;
        private Rigidbody2D Body => _body != null ? _body : (_body = GetComponent<Rigidbody2D>());
        public override TickPhases RequiredTickPhase => TickPhases.Fixed;
        protected override bool CanDrive => Body != null && Body.bodyType != RigidbodyType2D.Static && Body.simulated;
        protected override void InitializeBackend() => _body = GetComponent<Rigidbody2D>();
        protected override Vector3 ProjectInput(Vector3 input) => new Vector3(input.x, input.y, 0f);

        protected override void ApplyMovement(Vector3 input, float deltaTime)
        {
            Vector2 velocity = new Vector2(input.x, input.y) * MoveSpeed;
            if (Body.bodyType == RigidbodyType2D.Kinematic)
                Body.MovePosition(Body.position + velocity * deltaTime);
            else Body.velocity = velocity;
        }

        protected override void StopBackend()
        {
            if (Body == null || Body.bodyType == RigidbodyType2D.Static) return;
            // 清零 velocity 不会取消已排队的 MovePosition，需要同时覆盖它的目标。
            if (Body.bodyType == RigidbodyType2D.Kinematic) Body.MovePosition(Body.position);
            Body.velocity = Vector2.zero;
            Body.angularVelocity = 0f;
        }
    }
}
