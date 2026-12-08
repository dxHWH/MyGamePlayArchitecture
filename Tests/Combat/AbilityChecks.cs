using System;
using System.Collections.Generic;
using System.Linq;
using GamePlayArchitecture.Combat;

internal static partial class Program
{
    private static void AbilityContracts()
    {
        var world = World(d => Health(d, 1000)); var actor = world.Spawn("player"); var enemy = world.Spawn("enemy");
        var source2 = world.Spawn("enemy");
        var a = Apply(actor, "demo.stun", enemy.Capture()); var b = Apply(actor, "demo.stun", source2.Capture());
        Check(actor.Tags.GetCount("State.Control.Stunned") == 2 && actor.Tags.Has("State.Control") && !actor.Tags.Has("State.Control", TagMatchPolicy.Exact), "标签按来源计数且支持精确与层级查询");
        actor.Buffs.Remove(a.Handle); Check(actor.Tags.GetCount("State.Control.Stunned") == 1, "移除一个眩晕不清除另一来源");
        Apply(actor, "demo.stun", source2.Capture()); Check(actor.Tags.GetCount("State.Control.Stunned") == 1, "同源刷新不增加标签计数");
        world.Advance(1); Check(!actor.Tags.Has("State.Control") && actor.Buffs.Count == 0, "Buff到期同时撤销本来源标签");
        var handle = actor.Abilities.Grant("demo.windup");
        int delivered = 0, ended = 0; actor.Abilities.Ended += _ => ++ended;
        var request = new AbilityRequest(enemy.Target, _ => { ++delivered; return true; });
        Check(actor.Abilities.CanActivate(handle, request) == AbilityFailure.None && world.Timers.Count == 0 && actor.Abilities.Find(handle).Active == null, "CanActivate查询无计时或执行副作用");
        var blocked = Apply(actor, "demo.stun", enemy.Capture());
        Check(actor.Abilities.TryActivate(handle, request).Failure == AbilityFailure.BlockedTags && delivered == 0, "阻止标签拒绝技能且不投递");
        actor.Buffs.Remove(blocked.Handle);
        var started = actor.Abilities.TryActivate(handle, request);
        Check(started.Accepted && started.Execution.Phase == AbilityPhase.Preparing && started.Execution.TaskCount == 1, "统一入口建立独立执行与前摇任务");
        Check(actor.Abilities.TryActivate(handle, request).Failure == AbilityFailure.DuplicateRequest, "同次激活请求不能重复启动");
        Check(actor.Abilities.TryActivate(handle, new AbilityRequest(enemy.Target, _ => true)).Failure == AbilityFailure.AlreadyRunning, "同一授予不能重入运行");
        world.Paused = true; world.Advance(10); Check(delivered == 0 && started.Execution.TaskCount == 1, "技能任务使用本局计时域并随暂停冻结"); world.Paused = false;
        Apply(actor, "demo.stun", enemy.Capture());
        Check(started.Execution.Phase == AbilityPhase.Cancelled && started.Execution.TaskCount == 0 && ended == 1, "来源标签新增取消前摇并清任务一次");
        world.Advance(1); Check(delivered == 0 && world.Timers.Count == 0, "取消后旧计时回调不再投递");
        Check(actor.Abilities.Find(handle).CooldownEndsAt == 0, "前摇取消不开始冷却");
        var retry = actor.Abilities.TryActivate(handle, new AbilityRequest(enemy.Target, _ => { ++delivered; return true; }));
        world.Advance(0.3);
        Check(delivered == 1 && retry.Execution.Committed && retry.Execution.Phase == AbilityPhase.Recovery, "实际投递成功提交后进入后摇");
        retry.Execution.Cancel();
        Check(retry.Execution.Phase == AbilityPhase.Cancelled && actor.Abilities.CanActivate(handle, new AbilityRequest(enemy.Target, _ => true)) == AbilityFailure.Cooldown, "取消后摇不撤销已经提交的冷却");
        world.Advance(0.6); Check(actor.Abilities.CanActivate(handle, new AbilityRequest(enemy.Target, _ => true)) == AbilityFailure.None, "固定冷却由TimerSystem完成");
        var failed = actor.Abilities.TryActivate(handle, new AbilityRequest(enemy.Target, _ => false)); world.Advance(0.3);
        Check(failed.Execution.Failure == AbilityFailure.DeliveryFailed && !failed.Execution.Committed && world.Timers.Count == 0, "投递失败不进入冷却并清理技能");

        var eventHandle = actor.Abilities.Grant("demo.event");
        var eventRun = actor.Abilities.TryActivate(eventHandle, new AbilityRequest(enemy.Target, _ => { ++delivered; return true; })).Execution;
        world.Advance(0.3);
        Check(eventRun.Phase == AbilityPhase.WaitingForEvent, "前摇完成后等待配置事件");
        Check(!actor.Abilities.SendSignal(eventHandle, eventRun.Id + 1, "Event.Release"), "错误执行ID不能完成事件任务");
        world.Paused = true; Check(!actor.Abilities.SendSignal(eventHandle, eventRun.Id, "Event.Release"), "暂停期间事件不会偷跑战斗"); world.Paused = false;
        int before = delivered;
        Check(actor.Abilities.SendSignal(eventHandle, eventRun.Id, "Event.Release") && delivered == before + 1, "精确执行票据信号触发一次投递");
        Check(!actor.Abilities.SendSignal(eventHandle, eventRun.Id, "Event.Release"), "重复事件不重复投递");
        world.Advance(0.6);
        var timeout = actor.Abilities.TryActivate(eventHandle, new AbilityRequest(enemy.Target, _ => throw new Exception("timeout fired"))).Execution;
        world.Advance(1.3); Check(timeout.Failure == AbilityFailure.Timeout && timeout.TaskCount == 0, "等待事件超时失败并清理而不自动释放");
        var revoked = actor.Abilities.TryActivate(eventHandle, new AbilityRequest(enemy.Target, _ => throw new Exception("revoked fired"))).Execution;
        actor.Abilities.Revoke(eventHandle); world.Advance(1);
        Check(revoked.Phase == AbilityPhase.Cancelled && actor.Abilities.Find(eventHandle) == null, "撤销授予强制取消待执行任务");
        Check(!actor.Abilities.SendSignal(eventHandle, revoked.Id, "Event.Release"), "撤销后的事件票据无效");

        var ticket = actor.Target;
        var retiring = actor.Abilities.TryActivate(handle, new AbilityRequest(enemy.Target, _ => throw new Exception("old actor fired"))).Execution;
        actor.Invalidate(); var replacement = world.Spawn("player");
        Check(retiring.Phase == AbilityPhase.Cancelled && !ticket.IsValid && replacement.Abilities.CanActivate(handle, request) == AbilityFailure.InvalidHandle, "池复用后旧授予和运行任务失效");
        world.Advance(2); Check(world.Timers.Count == 0, "退休清除能力与Buff的全部定时工作");

        world = World(d => Health(d, 1000)); actor = world.Spawn("player"); enemy = world.Spawn("enemy");
        using var weapon = new AutoWeapon(actor, "weapon.starter");
        var committed = actor.Abilities.TryActivate(weapon.Ability, new AbilityRequest(enemy.Target, _ => true));
        Check(committed.Accepted && !weapon.Ready, "直接能力入口也提交自动武器同一份冷却");
        Check(!weapon.Update(() => enemy.Target, (_, angles) => throw new Exception("bypassed cooldown")), "自动武器不能绕过直接激活产生的冷却");
        world.Advance(0.6); var stun = Apply(actor, "demo.stun", enemy.Capture());
        Check(!weapon.Update(() => enemy.Target, (_, angles) => true) && weapon.Ready, "自动武器被标签阻止时保持就绪"); actor.Buffs.Remove(stun.Handle);
        Check(weapon.Update(() => enemy.Target, (_, angles) => true), "标签解除后通过统一入口恢复释放");

        world = World(d =>
        {
            Health(d, 1000);
            var aSkill = Config<SkillDefinition>(d, "demo.windup");
            aSkill.TagRules = aSkill.TagRules.Concat(new[] { new SkillTagRule { Use = SkillTagUse.Identity, Tag = "Ability.Cast" }, new SkillTagRule { Use = SkillTagUse.BlockAbilities, Tag = "Ability.Attack" } }).ToArray();
            var breaker = Config<SkillDefinition>(d, "skill.contact");
            breaker.TagRules = breaker.TagRules.Concat(new[] { new SkillTagRule { Use = SkillTagUse.CancelAbilities, Tag = "Ability.Cast" } }).ToArray();
        });
        actor = world.Spawn("player"); enemy = world.Spawn("enemy");
        var casting = actor.Abilities.Grant("demo.windup"); var attack = actor.Abilities.Grant("skill.starter"); var interrupt = actor.Abilities.Grant("skill.contact");
        var castRun = actor.Abilities.TryActivate(casting, new AbilityRequest(enemy.Target, _ => true)).Execution;
        Check(actor.Abilities.CanActivate(attack, new AbilityRequest(enemy.Target, _ => true)) == AbilityFailure.BlockedByAbility, "运行技能按身份标签阻止其他技能");
        Check(actor.Abilities.TryActivate(interrupt, new AbilityRequest(enemy.Target, _ => true)).Accepted && castRun.Phase == AbilityPhase.Cancelled, "配置的技能取消规则清理被打断运行");

        world = World(d => { Health(d, 1000); Config<SkillDefinition>(d, "demo.windup").CanCancel = false; });
        actor = world.Spawn("player"); enemy = world.Spawn("enemy"); handle = actor.Abilities.Grant("demo.windup");
        var locked = actor.Abilities.TryActivate(handle, new AbilityRequest(enemy.Target, _ => true)).Execution;
        Check(!locked.Cancel() && locked.IsActive, "不可取消策略由配置控制");
        world.End(); Check(!locked.IsActive && locked.TaskCount == 0, "终局强制清理不受可取消开关阻挡");

        var definitions = SampleConfiguration.Create(); var csv = CombatCsv.Write(definitions);
        var read = CombatCsv.Read(csv); var readSkill = Config<SkillDefinition>(read, "demo.event");
        Check(readSkill.ReleaseEvent == "Event.Release" && readSkill.WindupSeconds == 0.3 && readSkill.TagRules.Length == 3, "标签规则与技能阶段完整CSV往返");
        csv["buff_tags.csv"] = csv["buff_tags.csv"].Replace("State.Control.Stunned", "State.Missing");
        bool rejected = false; try { CombatCsv.Read(csv); } catch (ConfigurationException error) { rejected = error.Message.Contains("buff_tags.csv:2") && error.Message.Contains("unknown"); }
        Check(rejected, "未知Buff标签定位子表行并拒绝整批");
        definitions = SampleConfiguration.Create(); definitions.RemoveAll(x => x.Id == "State.Control");
        Check(CombatCatalog.Validate(definitions).Any(x => x.Contains("parent tag")), "未注册父标签拒绝配置");
        definitions = SampleConfiguration.Create(); Config<SkillDefinition>(definitions, "skill.starter").CooldownSeconds = 1;
        Check(CombatCatalog.Validate(definitions).Any(x => x.Contains("frequency owns")), "配置拒绝武器双重冷却");
        AbilityEdgeContracts();
    }

    private static void AbilityEdgeContracts()
    {
        var world = World(d =>
        {
            var character = Config<CharacterDefinition>(d, "player");
            character.Tags = new[] { new TagReference { Tag = "Ability.Cast" } };
            character.InitialSkills = new[] { new SkillGrantDefinition { Skill = "demo.windup" } };
            var skill = Config<SkillDefinition>(d, "demo.windup");
            skill.TagRules = skill.TagRules.Concat(new[] { new SkillTagRule { Use = SkillTagUse.TargetRequired, Tag = "State.Control" , Match = TagMatchPolicy.IncludeDescendants } }).ToArray();
        });
        var actor = world.Spawn("player"); var enemy = world.Spawn("enemy");
        Check(actor.Tags.Has("Ability.Cast") && actor.Abilities.Granted.Count == 1, "角色静态标签与初始授予从配置创建");
        var handle = actor.Abilities.Granted.Single().Handle;
        Check(actor.Abilities.CanActivate(handle, new AbilityRequest(enemy.Target, _ => true)) == AbilityFailure.MissingTags, "目标必需标签参与统一准入");
        var tag = Apply(enemy, "demo.stun", actor.Capture());
        var run = actor.Abilities.TryActivate(handle, new AbilityRequest(enemy.Target, _ => throw new Exception("target guard bypassed"))).Execution;
        enemy.Buffs.Remove(tag.Handle); world.Advance(0.3);
        Check(run.Failure == AbilityFailure.MissingTags && !run.Committed && world.Timers.Count == 0, "前摇后再次检查目标标签且失败不扣冷却");
        tag = Apply(enemy, "demo.stun", actor.Capture());
        run = actor.Abilities.TryActivate(handle, new AbilityRequest(enemy.Target, _ => throw new InvalidOperationException("expected delivery exception"))).Execution;
        bool threw = false; try { world.Advance(0.3); } catch (InvalidOperationException) { threw = true; }
        Check(threw && run.Failure == AbilityFailure.Faulted && run.TaskCount == 0 && actor.Abilities.Find(handle).Active == null, "异步投递异常清理任务与运行槽位");
        world.End();

        world = World(d => Config<SkillDefinition>(d, "demo.windup").TargetPolicy = AbilityTargetPolicy.Self);
        actor = world.Spawn("player"); handle = actor.Abilities.Grant("demo.windup");
        run = actor.Abilities.TryActivate(handle, new AbilityRequest(default, r =>
        {
            Check(r.Target.Identity.Equals(actor.Identity), "自身技能自动解析自身目标");
            r.Cancel(); return true;
        })).Execution;
        world.Advance(0.3);
        Check(run.Committed && run.Phase == AbilityPhase.Cancelled && run.TaskCount == 0 && actor.Abilities.Find(handle).CooldownEndsAt > world.Time, "提交回调内取消保留本次成功提交与冷却");
        world.End();

        world = World(d =>
        {
            var mod = Config<BuffDefinition>(d, "test.health").Modifiers[0];
            mod.ValueSource = ModifierValueSource.Parameter; mod.Parameter = "HealthBonus";
        });
        actor = world.Spawn("player");
        var parameters = new Dictionary<string, double> { ["HealthBonus"] = 25 };
        var spec = new BuffSpec("test.health", actor.Capture(), new EffectExecution(), "parameter", parameters: parameters);
        parameters["HealthBonus"] = 900;
        var buff = actor.Buffs.Apply(spec);
        Near(actor.Stats.Get(StatRole.MaxHealth), 125, "参数化Buff复制参数且按配置属性和操作聚合");
        actor.Buffs.Remove(buff.Handle); Near(actor.Stats.Get(StatRole.MaxHealth), 100, "参数化Buff移除撤销自身贡献");
        threw = false;
        try { Apply(actor, "test.health", actor.Capture()); } catch (ArgumentException) { threw = true; }
        Check(threw && actor.Buffs.Count == 0, "缺少必需效果参数拒绝施加且不留下半份效果");
        Near(world.Catalog.Get<BuffDefinition>("test.health").Modifiers[0].Value, 50, "参数化施加不会污染共享定义");
        using var weapon = new AutoWeapon(actor, "weapon.starter");
        threw = false; try { actor.Abilities.Grant("skill.starter", weapon.Instance); } catch (ArgumentException) { threw = true; }
        Check(threw, "武器技能没有共享冷却门时不能另行授予");
        world.End();
    }
}
