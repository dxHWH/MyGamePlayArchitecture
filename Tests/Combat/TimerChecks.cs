using System;
using System.Collections.Generic;
using System.Linq;
using GamePlayArchitecture;
using GamePlayArchitecture.Combat;

internal static partial class Program
{
    /// <summary>验证抽出的真实框架计时器和战斗接线；不以替身计时器让测试通过。</summary>
    private static void TimerContracts()
    {
        var frames = new TimerScheduler();
        int scaled = 0, unscaled = 0;
        var first = frames.CreateTimer(1, () => ++scaled);
        frames.CreateTimer(1, () => ++unscaled, isUnScaled: true);
        frames.Tick(0, 1);
        Check(scaled == 0 && unscaled == 1 && frames.IsHandleValid(first), "原计时器scaled/unscaled分流保持");
        frames.SetPaused(first, true); frames.Tick(2, 2);
        Near(frames.GetTimeRemaining(first), 1, "原句柄暂停不改变剩余时间");
        frames.SetPaused(first, false); frames.Tick(1, 1);
        Check(scaled == 1 && !frames.IsHandleValid(first), "原一次计时完成且旧句柄失效");
        var oldName = frames.CreateTimer(1, () => throw new Exception("old alias fired"), timerName: "replace");
        var newName = frames.CreateTimer(1, () => ++scaled, timerName: "replace");
        Check(!frames.IsHandleValid(oldName) && frames.GetHandleByName("replace") == newName, "原同名替换与代数检查保持");
        frames.StopTimer(oldName); frames.Tick(1, 1);
        Check(scaled == 2, "停止旧句柄不会误取消复用槽位");
        int intervals = 0;
        TimerHandle repeating = TimerHandle.Invalid;
        repeating = frames.CreateTimer(10, null, 0.1f, () => { ++intervals; frames.StopTimer(repeating); });
        frames.Tick(1, 1);
        Check(intervals == 1 && !frames.IsHandleValid(repeating), "追赶首回调取消后不再执行缓存回调");
        int completed = 0;
        frames.CreateTimer(1, () => ++completed, isLoop: true); frames.Tick(1, 1); frames.Tick(1, 1);
        Check(completed == 2, "原循环完成回调保持"); frames.Clear();
        Check(frames.Count == 0, "普通计时器清空释放所有任务");

        using var left = new TimerScope(); using var right = new TimerScope();
        var leftHandle = left.ScheduleAt(1, () => { });
        var rightHandle = right.ScheduleAt(1, () => { });
        right.StopTimer(leftHandle);
        Check(leftHandle != rightHandle && right.IsHandleValid(rightHandle) && !right.IsHandleValid(leftHandle), "不同计时域的同槽位句柄互不干扰");
        left.Dispose();
        Check(!left.IsHandleValid(leftHandle) && left.Count == 0 && right.IsHandleValid(rightHandle), "销毁一局只取消本局计时器");

        using var ordered = new TimerScope(); var order = new List<string>();
        ordered.ScheduleAt(1, () => order.Add("b"), group: 2);
        ordered.ScheduleAt(1, () => order.Add("a"), group: 1);
        ordered.ScheduleAt(3, () => order.Add("c"), usesBudget: false);
        Near(ordered.Advance(3, 1), 1, "预算不足只推进到已结算时刻");
        Check(order.SequenceEqual(new[] { "a" }) && ordered.PendingTime == 2, "同刻按稳定键执行且保留欠下时间");
        ordered.Paused = true; ordered.Advance(100, 1);
        Check(order.Count == 1 && ordered.PendingTime == 2, "暂停不会把墙钟时间追加到补跳积压");
        ordered.Paused = false; ordered.Advance(0, 1);
        Check(order.SequenceEqual(new[] { "a", "b", "c" }) && ordered.Time == 3 && ordered.Count == 0, "零增量继续补跳并完成不占预算的到期");

        using var cancellation = new TimerScope(); TimerHandle cancelled = TimerHandle.Invalid;
        cancellation.ScheduleAt(1, () => cancellation.StopTimer(cancelled));
        cancelled = cancellation.ScheduleAt(1, () => throw new Exception("cancelled callback fired"));
        cancellation.Advance(2, 10);
        Check(cancellation.Count == 0 && cancellation.Time == 2, "回调中取消同刻任务立即生效");
        using var stopInside = new TimerScope();
        stopInside.ScheduleAt(1, stopInside.Dispose);
        stopInside.ScheduleAt(2, () => throw new Exception("disposed scope fired"));
        Near(stopInside.Advance(3, 10), 1, "回调结束计时域立即停止本轮派发");
        Check(stopInside.Count == 0, "域销毁取消尚未到期的委托");

        var world = World(d => Health(d, 1000)); var source = world.Spawn("player"); var target = world.Spawn("enemy");
        Apply(target, "demo.dot", source.Capture());
        Check(world.Timers.Count == 1, "Buff真实登记到框架TimerScope");
        world.Advance(0.8); Apply(target, "demo.dot", source.Capture());
        Check(world.Timers.Count == 1, "刷新替换计时任务而不累积旧回调");
        target.Buffs.Clear();
        Check(world.Timers.Count == 0, "驱散立即取消框架计时句柄");
        Apply(target, "demo.dot", source.Capture()); world.End();
        Check(world.Timers.IsDisposed && world.Timers.Count == 0, "对局结束释放整个计时域");

        world = World(d => Health(d, 1000)); source = world.Spawn("player"); target = world.Spawn("enemy");
        bool refreshed = false;
        target.DamageResolved += _ =>
        {
            if (refreshed) return;
            refreshed = true;
            Apply(target, "demo.dot", new AttackSnapshot(source.Identity, source.Faction, 5, 0, 2));
        };
        Apply(target, "demo.dot", source.Capture()); world.Advance(3);
        Near(target.Health, 996, "周期回调内刷新保留下次周期并替换快照");
        Check(world.Timers.Count == 1, "回调内刷新最终只保留一个有效计时器");
        world.Advance(1); Near(target.Health, 995, "回调内刷新延长时长且到期仍执行末跳");
        Check(target.Buffs.Count == 0 && world.Timers.Count == 0, "自然到期移除Buff和定时器");

        world = World(d => Health(d, 1000)); source = world.Spawn("player"); target = world.Spawn("enemy");
        Action<DamageResult> pauseInside = _ => world.Paused = true;
        target.DamageResolved += pauseInside;
        Apply(target, "demo.dot", source.Capture()); world.Advance(3);
        Check(world.Time == 1 && target.Health == 998 && world.Timers.PendingTime == 2, "周期回调内暂停立即停止后续派发且保留积压");
        target.DamageResolved -= pauseInside; world.Paused = false; world.Advance(0);
        Check(target.Health == 994 && target.Buffs.Count == 0, "回调暂停解除后可继续完成剩余周期");

        world = World(d => Health(d, 1000)); source = world.Spawn("player"); target = world.Spawn("enemy");
        target.DamageResolved += _ => world.End();
        Apply(target, "demo.dot", source.Capture()); world.Advance(3);
        Check(world.Ended && world.Timers.IsDisposed && world.Timers.Count == 0 && world.Time == 1, "伤害回调内结束对局不会重新登记旧Buff");

        world = World(d => Health(d, 1000)); source = world.Spawn("player");
        var early = world.Spawn("enemy"); var late = world.Spawn("enemy"); var births = new List<long>();
        early.DamageResolved += _ => births.Add(early.Identity.Birth); late.DamageResolved += _ => births.Add(late.Identity.Birth);
        Apply(late, "demo.dot", source.Capture()); Apply(early, "demo.dot", source.Capture()); world.Advance(1);
        Check(births.SequenceEqual(new[] { early.Identity.Birth, late.Identity.Birth }), "Buff同刻排序不依赖登记先后或槽位搬移");

        world = World(d =>
        {
            Health(d, 1000); var speed = Config<BuffDefinition>(d, "test.frequency");
            speed.Lifetime = BuffLifetime.Timed; speed.Duration = 0.15;
        });
        source = world.Spawn("player"); target = world.Spawn("enemy"); using var weapon = new AutoWeapon(source, "weapon.starter");
        weapon.Update(() => target.Target, (_, a) => true);
        Check(world.Timers.Count == 1, "成功释放后冷却登记到自研计时器");
        Apply(source, "test.frequency", source.Capture(), weapon.Instance); world.Advance(0.3);
        Near(weapon.Progress, 0.75, "同一推进中攻速Buff到期按事件时刻重排冷却");
        Near(weapon.Remaining, 0.15, "属性变化保留归一化冷却进度");
        world.Advance(0.15);
        Check(weapon.Ready && world.Timers.Count == 0, "无需武器Update也能由计时器完成冷却");
        weapon.Update(() => target.Target, (_, a) => true); weapon.Dispose();
        Check(world.Timers.Count == 0, "卸下武器立即取消冷却计时器");
    }
}
