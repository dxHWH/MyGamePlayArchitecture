using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text;
using GamePlayArchitecture;
using GamePlayArchitecture.Combat;

internal static partial class Program
{
    private sealed class RandomSequence : ICombatRandom
    {
        internal int Calls;
        internal double Value = 0.9;
        public double NextUnit() { ++Calls; return Value; }
    }
    private static int _checks;
    private static void Check(bool condition, string name)
    { if (!condition) throw new Exception("FAIL " + name); ++_checks; Console.WriteLine("PASS " + name); }
    private static void Near(double actual, double expected, string name) => Check(Math.Abs(actual - expected) < 1e-8, name + " (" + actual + ")");
    private static BuffResult Apply(Combatant target, string id, AttackSnapshot attack, long weapon = 0)
        => target.Buffs.Apply(id, attack, new EffectExecution(), id, weapon: weapon);
    private static CombatWorld World(Action<List<Definition>> change = null, ICombatRandom random = null)
    {
        var definitions = SampleConfiguration.Create();
        change?.Invoke(definitions);
        return new CombatWorld(new CombatCatalog(definitions), random ?? new RandomSequence());
    }
    private static T Config<T>(List<Definition> definitions, string id) where T : Definition => (T)definitions.Find(x => x.Id == id);
    private static void Health(List<Definition> definitions, double value)
    {
        foreach (var character in definitions.OfType<CharacterDefinition>())
        { character.Stats.First(x => x.Stat == SampleConfiguration.Stat(StatRole.MaxHealth)).Value = value; character.HurtInvulnerabilityBuff = null; }
    }

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length == 2 && args[0] == "--write-samples")
            {
                Directory.CreateDirectory(args[1]);
                var sample = SampleConfiguration.Create().Where(x => !x.Id.StartsWith("test.", StringComparison.Ordinal)).ToArray();
                foreach (var pair in CombatCsv.Write(sample)) File.WriteAllText(Path.Combine(args[1], pair.Key), pair.Value, new UTF8Encoding(false));
                Console.WriteLine("Wrote " + CombatCsv.FileNames.Count + " configuration tables.");
                return 0;
            }
            Attributes(); Damage(); Periods(); Delivery(); Configuration(); Csv(); Edges(); TimerContracts(); AbilityContracts();
            Console.WriteLine("SUMMARY passed=" + _checks + " failures=0");
            return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
    private static void Attributes()
    {
        var world = World(); var player = world.Spawn("player");
        using var a = new AutoWeapon(player, "weapon.starter"); using var b = new AutoWeapon(player, "weapon.starter");
        player.Buffs.ApplyGrowth("growth.permanentDamage", 1, player.Capture());
        player.Buffs.ApplyGrowth("growth.damage", 1, player.Capture(), a.Instance);
        Near(player.Stats.Get(StatRole.Attack, a.Instance), 13, "通用与专属贡献合计");
        Near(player.Stats.Get(StatRole.Attack, b.Instance), 11, "专属成长不泄漏到另一武器");
        using var late = new AutoWeapon(player, "weapon.starter"); Near(player.Stats.Get(StatRole.Attack, late.Instance), 11, "后加入武器获得通用贡献");
        var percent = Apply(player, "test.attackPercent", player.Capture());
        var temporary = Apply(player, "demo.attack", player.Capture());
        Near(player.Stats.Get(StatRole.Attack, a.Instance), 19.5, "百分比合计后乘一次");
        player.Buffs.Remove(temporary.Handle); Near(player.Stats.Get(StatRole.Attack, a.Instance), 16.9, "移除只撤销自身贡献");
        player.Buffs.Remove(percent.Handle);
        player.Buffs.ApplyGrowth("growth.damage", 2, player.Capture(), a.Instance);
        Near(player.Stats.Get(StatRole.Attack, a.Instance), 15, "成长替换累计值");
        player.Buffs.ApplyGrowth("growth.damage", 1, player.Capture(), a.Instance);
        Near(player.Stats.Get(StatRole.Attack, a.Instance), 13, "较弱成长整份替换");
        player.Buffs.ApplyGrowth("growth.frequency", 5, player.Capture(), a.Instance);
        Near(1 / a.Frequency, 0.35, "五级攻速保留原间隔成长");
        player.Buffs.ApplyGrowth("growth.damage", 1000, player.Capture(), a.Instance);
        Near(player.Stats.Get(StatRole.Attack, a.Instance), 2011, "伤害成长不依赖有限行数");

        var hp = World(); var target = hp.Spawn("player");
        target.Buffs.ApplyGrowth("growth.permanentHealth", 5, target.Capture());
        Apply(target, "buff.levelHeal", target.Capture()); Apply(target, "buff.levelHeal", target.Capture()); Apply(target, "buff.levelHeal", target.Capture());
        Near(target.Health, 145, "治疗读取最终生命上限");
        target.Buffs.ApplyGrowth("growth.permanentHealth", 3, target.Capture()); Near(target.Health, 130, "降低上限只截断超出部分");
        target.Buffs.ApplyGrowth("growth.permanentHealth", 5, target.Capture()); Near(target.Health, 130, "提高上限不隐式治疗");
        var initial = hp.Spawn("player", beforeFill: c => c.Buffs.ApplyGrowth("growth.permanentHealth", 5, c.Capture())); Near(initial.Health, 150, "出生在永久成长后填满最终生命");

        // 原子替换验收：用另一 Catalog 的配置值重新施加需通过成长，记录通知仅发生一次。
        var atom = World(d => Config<BuffDefinition>(d, "buff.growth.permanentHealth").Modifiers[0].Value = 10);
        var unit = atom.Spawn("player");
        var custom = unit.Stats.NewHandle(); unit.Stats.Replace(custom, new[] { SampleConfiguration.Mod(StatRole.MaxHealth, 50) }, 0);
        for (int i = 0; i < 3; ++i) Apply(unit, "buff.levelHeal", unit.Capture());
        int changes = 0; unit.Stats.Changed += () => ++changes;
        unit.Stats.Replace(custom, new[] { SampleConfiguration.Mod(StatRole.MaxHealth, 80) }, 0);
        Near(unit.Health, 145, "原子替换150到180不经100截断"); Check(changes == 1, "一份贡献替换只重算通知一次");
    }
    private static void Damage()
    {
        var random = new RandomSequence { Value = 0.05 };
        var world = World(d => Health(d, 1000), random); var source = world.Spawn("player"); var enemy = world.Spawn("enemy");
        Apply(enemy, "test.defense", enemy.Capture());
        var r1 = Apply(enemy, "test.reduction", source.Capture());
        var r2 = Apply(enemy, "test.reduction", enemy.Capture());
        var result = Apply(enemy, "buff.projectileDamage", new AttackSnapshot(source.Identity, source.Faction, 100, 0.1, 2));
        Near(result.HealthLoss, 10, "暴击防御与减伤封顶各应用一次"); Check(result.Damage[0].Critical && random.Calls == 1, "可控独立暴击");
        enemy.Buffs.Remove(r2.Handle);
        result = Apply(enemy, "buff.projectileDamage", new AttackSnapshot(source.Identity, source.Faction, 100, 0, 2));
        Near(result.HealthLoss, 10, "移除一个减伤来源后重算80%");
        enemy.Buffs.Remove(r1.Handle);
        result = Apply(enemy, "buff.projectileDamage", new AttackSnapshot(source.Identity, source.Faction, 0.8, 0, 2)); Near(result.HealthLoss, 0.4, "不强制最低1点伤害");
        Apply(enemy, "buff.hurtInvulnerability", enemy.Capture());
        int before = random.Calls; result = Apply(enemy, "buff.projectileDamage", source.Capture());
        Check(result.Rejection == RejectionReason.Invulnerable && random.Calls == before, "无敌拒绝且不判暴击");
        world.Advance(0.5);
        var execution = new EffectExecution();
        enemy.Buffs.Apply("buff.projectileDamage", source.Capture(), execution, "same");
        result = enemy.Buffs.Apply("buff.projectileDamage", source.Capture(), execution, "same"); Check(result.Rejection == RejectionReason.Duplicate, "瞬时执行票据去重");
        int deaths = 0; enemy.Died += _ => ++deaths;
        result = Apply(enemy, "buff.projectileDamage", new AttackSnapshot(source.Identity, source.Faction, 10000, 1, 2));
        Check(result.Damage[0].Killed && result.Damage[0].CalculatedDamage > result.HealthLoss && enemy.Health == 0, "过量伤害区分计算与实际扣血");
        Apply(enemy, "buff.projectileDamage", source.Capture()); Apply(enemy, "buff.levelHeal", enemy.Capture()); Check(deaths == 1 && enemy.Health == 0, "死亡一次且治疗不复活");
        var player = World().Spawn("player"); var attacker = player.World.Spawn("enemy");
        Apply(player, "buff.contactDamage", attacker.Capture()); Apply(player, "buff.contactDamage", attacker.Capture()); Near(player.Health, 90, "多个接触共享受伤无敌窗口");
        player.World.Advance(0.5); Apply(player, "buff.contactDamage", attacker.Capture()); Near(player.Health, 80, "受伤无敌到期再次受击");
    }
    private static void Periods()
    {
        var world = World(d => Health(d, 1000)); var source = world.Spawn("player"); var target = world.Spawn("enemy");
        Apply(target, "demo.dot", source.Capture()); Near(target.Health, 1000, "周期首次等待完整间隔");
        world.Advance(0.8); Apply(target, "demo.dot", new AttackSnapshot(source.Identity, source.Faction, 5, 0, 2));
        world.Advance(0.2); Near(target.Health, 999, "0.8秒刷新保留第1秒且替换较弱快照");
        source.Invalidate(); world.Advance(2); Near(target.Health, 997, "来源退出不终止目标Buff");
        world.Advance(0.8); Check(target.Buffs.Count == 0, "刷新后3.8秒到期");
        world = World(d => Health(d, 1000)); source = world.Spawn("player"); target = world.Spawn("enemy");
        Apply(target, "demo.dot", source.Capture()); world.Paused = true; world.Advance(10); Near(target.Health, 1000, "暂停不推进周期");
        world.Paused = false; world.Advance(3); Near(target.Health, 994, "3秒周期到期执行最后一跳"); Check(target.Buffs.Count == 0, "最后一跳后移除");
        world = World(d => { Health(d, 1000); Config<BuffDefinition>(d, "demo.dot").Duration = 2.5; }); source = world.Spawn("player"); target = world.Spawn("enemy");
        Apply(target, "demo.dot", source.Capture()); world.Advance(3); Near(target.Health, 996, "2.5秒只执行两个完整周期");
        world = World(d => { Health(d, 1000); Config<RulesDefinition>(d, "combat.rules").PeriodBudget = 1; }); source = world.Spawn("player"); target = world.Spawn("enemy");
        Apply(target, "demo.dot", source.Capture()); world.Advance(3); Near(target.Health, 998, "补跳遵守预算"); world.Advance(0); world.Advance(0); Near(target.Health, 994, "未完成周期延后不丢失");
        var old = target.Target; target.Invalidate(); var reused = world.Spawn("enemy"); Check(!old.IsValid && !old.Identity.Equals(reused.Identity), "旧出生身份不能命中新租用");
        world.End(); Check(!reused.IsValid, "对局结束使全部旧工作失效");
    }
    private static void Delivery()
    {
        var world = World(d => Health(d, 1000)); var player = world.Spawn("player"); var target = world.Spawn("enemy");
        using var weapon = new AutoWeapon(player, "weapon.starter"); int releases = 0;
        Func<CombatTarget, double[], bool> release = (_, angles) => { ++releases; return true; };
        Check(weapon.Update(() => target.Target, release), "自动武器初始就绪");
        world.Advance(0.3); weapon.Update(() => default, release); Near(weapon.Progress, 0.5, "冷却保存归一化进度");
        Apply(player, "test.frequency", player.Capture(), weapon.Instance); Near(weapon.Remaining, 0.15, "攻速翻倍保留一半进度");
        world.Advance(20); weapon.Update(() => default, release); Check(weapon.Ready && releases == 1, "空场不空放也不积攒次数");
        weapon.Update(() => target.Target, release); Check(releases == 2, "重新见到目标只释放一组");
        world.Paused = true; world.Advance(10); weapon.Update(() => target.Target, release); Check(releases == 2, "暂停不攻击"); world.Paused = false;
        player.Buffs.ApplyGrowth("growth.pierce", 1, player.Capture(), weapon.Instance);
        var shot = new ProjectileDelivery(player, weapon.Instance, weapon.Skill);
        player.Buffs.ApplyGrowth("growth.damage", 10, player.Capture(), weapon.Instance);
        Apply(target, "test.defense", target.Capture()); shot.TryHit(target.Target); Near(target.Health, 995, "旧弹攻击快照与目标实时防御");
        Check(!shot.TryHit(target.Target) && shot.RemainingTargets == 1, "单弹目标去重不重复消耗");
        var invulnerable = world.Spawn("enemy"); Apply(invulnerable, "buff.hurtInvulnerability", invulnerable.Capture());
        Check(shot.TryHit(invulnerable.Target) && shot.Ended && invulnerable.Health == 1000, "无敌接触消耗最后名额");
        var flying = new ProjectileDelivery(player, weapon.Instance, weapon.Skill); player.Invalidate();
        Check(flying.TryHit(world.Spawn("enemy").Target), "来源退出后已发射弹体继续");
        var angles4 = AutoWeapon.FanAngles(4, 10, true); var alternate = AutoWeapon.FanAngles(4, 10, false);
        Check(angles4.SequenceEqual(new double[] { 0, 10, -10, 20 }) && alternate.SequenceEqual(new double[] { 0, -10, 10, -20 }), "扇形主弹瞄准偶数左右交替");

        world = World(); player = world.Spawn("player"); using var aoeWeapon = new AutoWeapon(player, "weapon.starter");
        var alive = world.Spawn("enemy"); var dead = world.Spawn("fastEnemy"); var immune = world.Spawn("enemy"); Apply(immune, "buff.hurtInvulnerability", immune.Capture());
        AreaDelivery.Apply(player, aoeWeapon.Instance, world.Catalog.Get<SkillDefinition>("demo.area"), new[] { alive.Target, dead.Target, immune.Target, alive.Target });
        Check(alive.Buffs.Count == 1 && dead.Health == 0 && dead.Buffs.Count == 0 && immune.Buffs.Count == 1, "AOE独立条件：实际扣血且存活才附加状态");
    }
    private static void Configuration()
    {
        var definitions = SampleConfiguration.Create(); var original = Config<BuffDefinition>(definitions, "demo.dot").Duration;
        var catalog = new CombatCatalog(definitions); var world = new CombatWorld(catalog, new RandomSequence()); var source = world.Spawn("player"); var target = world.Spawn("enemy");
        Apply(target, "demo.dot", source.Capture()); world.Advance(1);
        Near(Config<BuffDefinition>(definitions, "demo.dot").Duration, original, "运行实例不回写共享配置");
        Config<RulesDefinition>(definitions, "combat.rules").DefenseK = -1; Check(CombatCatalog.Validate(definitions).Any(x => x.Contains("DefenseK")), "非法配置明确报错");
        definitions = SampleConfiguration.Create(); definitions.Add(definitions[0]); Check(CombatCatalog.Validate(definitions).Any(x => x.Contains("duplicate ID")), "重复ID整批拒绝");
        var other = World(d => { Health(d, 1000); Config<RulesDefinition>(d, "combat.rules").DefenseK = 200; });
        source = other.Spawn("player"); target = other.Spawn("enemy"); Apply(target, "test.defense", target.Capture());
        Near(Apply(target, "buff.projectileDamage", source.Capture()).HealthLoss, 10 * 2.0 / 3, "改变SO参数改变同一公式的结果");
    }
    private static void Csv()
    {
        var original = SampleConfiguration.Create();
        Config<StatDefinition>(original, SampleConfiguration.Stat(StatRole.MaxHealth)).Unit = "生命,\"点\"\n小数";
        var files = CombatCsv.Write(original);
        files["stats.csv"] = "\uFEFF" + files["stats.csv"];
        var parsed = CombatCsv.Read(files);
        Check(Config<StatDefinition>(parsed, SampleConfiguration.Stat(StatRole.MaxHealth)).Unit == "生命,\"点\"\n小数", "CSV支持BOM逗号引号与多行UTF8字段");
        var world = new CombatWorld(new CombatCatalog(parsed), new RandomSequence());
        var player = world.Spawn("player"); var enemy = world.Spawn("enemy");
        Near(Apply(enemy, "buff.projectileDamage", player.Capture()).HealthLoss, 10, "SO与等价CSV共用结算结果");
        Check(parsed.All(x => x.Source == DefinitionSource.Csv), "表导入记录编辑来源");
        var plan = new CombatImportPlan(parsed, parsed); Check(plan.RemovedRows.Count == 0 && plan.Updates.Count == parsed.Count, "重复导入计划按稳定ID匹配");
        var removed = parsed.Where(x => x.Id != "test.health").ToArray(); plan = new CombatImportPlan(removed, parsed);
        Check(plan.RemovedRows.SequenceEqual(new[] { "test.health" }), "删行仅生成报告");
        var protectedCopy = parsed.Select(x => x.Copy()).ToArray(); protectedCopy[0].Source = DefinitionSource.ScriptableObject;
        bool failed = false; try { _ = new CombatImportPlan(parsed, protectedCopy); } catch (ConfigurationException) { failed = true; }
        Check(failed, "以SO为源的资产受保护");
        var bad = new Dictionary<string, string>(files); bad["rules.csv"] = bad["rules.csv"].Replace("KRatio", "UnknownDefense");
        failed = false; try { CombatCsv.Read(bad); } catch (ConfigurationException e) { failed = e.Message.Contains("rules.csv:2:Defense"); }
        Check(failed, "未知策略定位文件行字段且拒绝整批");
        bad = new Dictionary<string, string>(files); bad["stats.csv"] += "\"unfinished";
        failed = false; try { CombatCsv.Read(bad); } catch (ConfigurationException e) { failed = e.Message.Contains("unclosed quoted"); }
        Check(failed, "CSV未闭合引号拒绝");
        bad = new Dictionary<string, string>(files); bad["weapons.csv"] = bad["weapons.csv"].Replace("skill.starter", "missing.skill");
        failed = false; try { CombatCsv.Read(bad); } catch (ConfigurationException e) { failed = e.Message.Contains("unknown skill"); }
        Check(failed, "缺失引用拒绝整批");
        var childError = SampleConfiguration.Create();
        Config<CharacterDefinition>(childError, "player").Stats.First(x => x.Stat == SampleConfiguration.Stat(StatRole.CritChance)).Value = 2;
        failed = false; try { CombatCsv.Read(CombatCsv.Write(childError)); } catch (ConfigurationException e) { failed = e.Message.Contains("character_stats.csv:") && e.Message.Contains(".Value:"); }
        Check(failed, "子表数值错误定位实际子表行与字段");
    }
    private static void Edges()
    {
        var world = World(d =>
        {
            Config<GrowthDefinition>(d, "growth.permanentHealth").LevelCap = 8;
            d.Add(new BuffDefinition { Id = "test.heal40", Operations = new[] { new BuffOperation { Action = BuffAction.Heal, Fixed = 40 } } });
        });
        var player = world.Spawn("player");
        player.Buffs.ApplyGrowth("growth.permanentHealth", 5, player.Capture()); Apply(player, "test.heal40", player.Capture());
        int changes = 0; player.Stats.Changed += () => ++changes;
        player.Buffs.ApplyGrowth("growth.permanentHealth", 8, player.Capture());
        Near(player.Health, 140, "Buff整份替换150到180保持当前140"); Check(changes == 1 && player.MaximumHealth == 180, "Buff刷新只公布最终属性一次");
        using var weapon = new AutoWeapon(player, "weapon.starter"); using var another = new AutoWeapon(player, "weapon.starter");
        Apply(player, "demo.attack", player.Capture(), weapon.Instance); Apply(player, "demo.attack", player.Capture(), another.Instance);
        Near(player.Stats.Get(StatRole.Attack, weapon.Instance), 12, "同角色不同武器施加通用Buff仍同源刷新");

        var random = new RandomSequence(); world = World(d => Health(d, 1000), random); player = world.Spawn("player"); var enemy = world.Spawn("enemy");
        Near(Apply(enemy, "buff.projectileDamage", new AttackSnapshot(player.Identity, player.Faction, 10, 1, 2)).HealthLoss, 20, "100%暴击必定生效");
        Near(Apply(enemy, "buff.projectileDamage", new AttackSnapshot(player.Identity, player.Faction, 10, 0, 2)).HealthLoss, 10, "0%暴击不消耗随机");
        Check(random.Calls == 0, "概率边界不调用随机源");
        Apply(player, "buff.contactDamage", new AttackSnapshot(enemy.Identity, enemy.Faction, 10, 0.5, 2)); Check(random.Calls == 0, "CanCrit关闭不调用随机源");
        var zero = Apply(enemy, "buff.projectileDamage", new AttackSnapshot(player.Identity, player.Faction, 0, 0, 2)); Check(zero.Applied && zero.HealthLoss == 0 && !enemy.Buffs.IsInvulnerable, "零伤害可返回结果且不触发受伤无敌");
        int notifications = 0; enemy.DamageResolved += _ => ++notifications;
        Apply(enemy, "buff.projectileDamage", new AttackSnapshot(player.Identity, player.Faction, 0, 0, 2)); Check(notifications == 0, "零伤害事件默认配置关闭");
        var friendly = Apply(player, "buff.projectileDamage", player.Capture()); Check(friendly.Rejection == RejectionReason.Friendly, "伤害入口阵营过滤");
        var secondSource = world.Spawn("player"); Apply(enemy, "demo.dot", player.Capture()); Apply(enemy, "demo.dot", secondSource.Capture());
        Check(enemy.Buffs.Count == 2, "不同来源周期Buff独立");
        double health = enemy.Health; world.Advance(1); Near(enemy.Health, health - 4, "不同来源各执行自己的周期");
        enemy.Buffs.Clear(); health = enemy.Health; world.Advance(3); Near(enemy.Health, health, "提前驱散不补到期伤害");
        var oldSnapshot = player.Capture(); world.End(); var next = World().Spawn("enemy");
        Check(Apply(next, "buff.projectileDamage", oldSnapshot).Rejection == RejectionReason.SessionEnded, "上一局快照不能施加到新会话");

        world = World(d => Health(d, 1000)); player = world.Spawn("player"); enemy = world.Spawn("enemy");
        using var gun = new AutoWeapon(player, "weapon.starter");
        Apply(enemy, "demo.dot", player.Capture(gun.Instance));
        player.Buffs.ApplyGrowth("growth.damage", 10, player.Capture(), gun.Instance);
        world.Advance(1); Near(enemy.Health, 998, "旧持续伤害不追随来源强化");
        Apply(enemy, "demo.dot", player.Capture(gun.Instance)); Apply(enemy, "test.defense", enemy.Capture());
        world.Advance(1); Near(enemy.Health, 995, "刷新继承新攻击且周期读取目标当前防御");
        var missingWeapon = Apply(player, "test.frequency", player.Capture(), 9999); Check(missingWeapon.Rejection == RejectionReason.InvalidWeapon, "专属Buff拒绝已失效武器");
        var slowHandle = player.Stats.NewHandle();
        gun.Update(() => enemy.Target, (_, a) => true); world.Advance(0.3); gun.Update(() => default, (_, a) => true);
        player.Stats.Replace(slowHandle, new[] { SampleConfiguration.Mod(StatRole.AttackFrequency, -1, ModifierScope.WeaponInstance, ModifierOperation.Percent) }, gun.Instance);
        world.Advance(10); gun.Update(() => enemy.Target, (_, a) => throw new Exception("zero frequency fired")); Near(gun.Progress, 0.5, "零攻速保留冷却进度");
        player.Stats.Remove(slowHandle); Near(gun.Remaining, 0.3, "恢复正攻速后剩余比例不变");
        player.Stats.Replace(slowHandle, new[] { SampleConfiguration.Mod(StatRole.ProjectileCount, 1.8, ModifierScope.WeaponInstance) }, gun.Instance);
        Near(player.Stats.Get(StatRole.ProjectileCount, gun.Instance), 2, "整数计数按配置向下取整");
        var shot = new ProjectileDelivery(player, gun.Instance, gun.Skill);
        double step = shot.StepDistance(10); Near(step, 6, "弹体步长限制到配置射程"); shot.CommitDistance(step); Check(shot.Ended, "飞满射程结束");

        world = World(d => { Health(d, 1000); Config<RulesDefinition>(d, "combat.rules").PublishZeroDamage = true; });
        player = world.Spawn("player"); enemy = world.Spawn("enemy"); notifications = 0; enemy.DamageResolved += _ => ++notifications;
        Apply(enemy, "buff.projectileDamage", new AttackSnapshot(player.Identity, player.Faction, 0, 0, 2)); Check(notifications == 1, "零伤害通知可通过配置开启");
        int deaths = 0; enemy.HealthChanged += enemy.Invalidate; enemy.Died += _ => ++deaths;
        Apply(enemy, "buff.projectileDamage", new AttackSnapshot(player.Identity, player.Faction, 10000, 0, 2)); Check(deaths == 1, "生命通知退休也不丢失已确定死亡事件");

        // 属性和导入策略错误必须在有副作用之前拦住。
        var invalid = SampleConfiguration.Create(); Config<SkillDefinition>(invalid, "skill.starter").Pierce = (PiercePolicy)99;
        Check(CombatCatalog.Validate(invalid).Any(x => x.Contains("unknown strategy")), "SO非法枚举与CSV使用同一拒绝规则");
        invalid = SampleConfiguration.Create(); Config<RulesDefinition>(invalid, "combat.rules").ReductionCap = 1;
        Check(CombatCatalog.Validate(invalid).Any(x => x.Contains("ReductionCap")), "独立减伤不配置为100%无敌");
    }
}
