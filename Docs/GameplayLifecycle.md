# Gameplay 生命周期与对象池

## World 调度

Unity 的 `Update`、`FixedUpdate`、`LateUpdate` 仅作为 World 的三个入口，分别调用 Actor 的 `Tick`、`FixedTick`、`LateTick`。普通 Actor 默认只启用 Update；刚体运动使用 `EnabledTickPhases = TickPhases.Fixed`。需要多个阶段时使用按位或。

`IsTickEnabled` 是所有阶段的总开关。关闭总开关、移除阶段、禁用 Actor、从 World 注销或将其退休时，会调用 `StopSimulation()`。有持续速度或运动指令的子类必须在此清零；仅停止 Tick 并不会让 Unity 刚体停止运动。

World 在每个阶段开始时处理待注册对象，在第一次派发前调用一次 `BeginPlay`。回调中新注册的 Actor 等待下一阶段；注销会立即使旧注册失效，列表在阶段边界整理。重新启用或重新租用不会再次执行 `BeginPlay`。

如果 BeginPlay 抛出异常，该实例立即退休，不再派发任何阶段；池在归还边界销毁失败实例，下一次借出重新创建，避免半初始化状态进入复用流程。

FixedTick 每个渲染帧可能执行零次或多次，不能假定每帧固定按 Tick → FixedTick → LateTick 各执行一次。控制器在 Tick 收集输入，Pawn 在 FixedTick 使用最近的运动指令。LateTick 适合摄像机和表现更新，并不等于每个物理步之后的回调。TimerSystem、EventSystem 保持各自原有驱动，不在 World 中重复更新。

## 两种池

`ObjectPool<T>` 管理普通 C# 对象及租约。工厂必须返回新对象；`PoolObject<T>` 包含所属池、索引和代次。保留租约才能安全地稍后归还；复制过的旧票据、跨池票据和默认票据均不能归还新的一次租用。通过 `Value` 或 `TryGet` 访问当前对象。

`Acquire` 调用 `IPoolable.OnSpawn`，`Recycle` 调用 `OnRecycle`。回调失败会丢弃该实例、释放槽位并抛出异常，下一次使用重新创建。也可用 `Discard` 主动销毁失败实例并归还空槽位，不调用 OnRecycle。支持初始容量为零和自动扩容；`maxCapacity` 是总实例数量上限，达到上限时 Acquire 返回 false。池仅供主线程使用。Dispose 使所有租约失效，销毁空闲和借出的实例，不额外调用 OnRecycle。

`ActorPool<T>` 负责 Unity 激活、复用钩子和安全归还，绑定创建它的 World，由场景拥有者 Dispose。工厂返回完整且 `activeSelf == false` 的对象：

```csharp
var pool = new ActorPool<MyActor>(4, () =>
{
    var go = new GameObject("Pooled Actor");
    go.SetActive(false);
    return go.AddComponent<MyActor>();
});

MyActor actor = pool.Acquire(a => a.transform.position = spawnPosition);
// 对 actor 配置完成并激活后，才能建立控制关系。
actor.Despawn();
```

| 时机 | 行为 |
| --- | --- |
| 首次初始化 | Awake 仍属于 Unity；非激活工厂不保证此时已调用 Awake |
| 每次租用 | 在非激活状态恢复 enabled、总 Tick 开关和退休标记，执行 OnPoolAcquire |
| 配置 | Acquire 的配置委托设置位置、类型参数等，然后激活并注册 World |
| 第一次派发前 | BeginPlay，仅执行一次 |
| 请求归还 | Despawn → Retire，立即停止逻辑；OnRetire 清理碰撞、控制关系、计时器等 |
| 安全归还 | World.LateUpdate 末尾禁用对象，执行 OnPoolRelease，再放回库存 |
| 永久清理 | 场景拥有者 Dispose 池，销毁全部实例并取消延迟归还 |

在 OnPoolAcquire 中自行确保组件缓存可用，不要依赖 Awake 已执行。需要每次重置的生命值、阵营、碰撞体、运动意图、外观和随机种子放在该钩子，而不是 BeginPlay。需要保留的 Tick 阶段由子类按自身类型重设。

`Despawn(delay)` 立即退休，但在延迟期间仍持有本次租约，可以展示尸体。延迟到期后仍经 World 安全边界归还，并验证原租约。回调过程中不允许 Dispose 整个池。池中的对象不得直接 Destroy 或手工调用复用钩子；不要跨租用保存原始 Actor 引用并在旧回调中操作它。子类必须在退休时取消本次租用产生的计时器、订阅和异步工作。

## 控制关系

统一通过 Controller.Possess / UnPossess 操作。Pawn.PossessedBy / UnPossessed 也转入这一流程。双方引用在通知前建立或清空。需要旧控制器的 Pawn 使用 `OnUnPossess(AController previousController)`，此时 `Controller` 已经为空；原无参数回调仍可供不需要旧控制器的子类使用。

夺舍回调内允许解绑，但不能重入启动另一次夺舍；需要连续转移时通过 World.Defer 排到当前回调结束之后。

## SoulDecay

重型 Pawn、轻型 Pawn、AI Controller 分别使用 ActorPool。保留既有参数：重型速度 3、寿命 30 秒；轻型速度 8、寿命 5 秒。每次租用恢复碰撞体、姿态、运动状态、阵营和计时器，出生位置同时写入 Transform 与 Rigidbody。

玩家遗留的身体立即失去碰撞与控制，保留 3 秒外观后归还；死亡身体和被夺舍的 AI 在安全边界归还。移动只通过 World.FixedTick 修改刚体速度。回归运行方式见 [Tests/README.md](../Tests/README.md)。
