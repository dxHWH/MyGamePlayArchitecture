using System;
using System.Collections.Generic;
using GamePlayArchitecture.Combat;

/// <summary>测试夹具与初始样例导出数据，仅位于 Tests。交付后 CSV 才是表配置权威，不用于日常重生成。</summary>
internal static class SampleConfiguration
{
    internal static string Stat(StatRole role) => "stat." + role;
    internal static ModifierDefinition Mod(StatRole role, double value, ModifierScope scope = ModifierScope.Character, ModifierOperation operation = ModifierOperation.Flat)
        => new ModifierDefinition { Stat = Stat(role), Value = value, Scope = scope, Operation = operation };
    internal static BuffDefinition Attribute(string id, params ModifierDefinition[] modifiers)
        => new BuffDefinition { Id = id, Lifetime = BuffLifetime.UntilRemoved, Modifiers = modifiers };
    internal static BuffDefinition Damage(string id, double coefficient, bool crit, double fixedDamage = 0)
        => new BuffDefinition { Id = id, Operations = new[] { new BuffOperation { Action = BuffAction.Damage, Fixed = fixedDamage, AttackCoefficient = coefficient, CanCrit = crit } } };

    internal static List<Definition> Create()
    {
        var items = new List<Definition>();
        foreach (StatRole role in Enum.GetValues(typeof(StatRole)))
        {
            if (role == StatRole.Custom) continue;
            var stat = new StatDefinition { Id = Stat(role), Role = role, Unit = "value", AllowFlat = true, AllowPercent = role != StatRole.CritChance, HasMinimum = true };
            if (role == StatRole.MaxHealth || role == StatRole.CritMultiplier || role == StatRole.ProjectileCount) stat.Minimum = 1;
            if (role == StatRole.ProjectileSpeed || role == StatRole.Range) stat.Minimum = 0.001;
            if (role == StatRole.CritChance) { stat.HasMaximum = true; stat.Maximum = 1; }
            if (role == StatRole.ProjectileCount || role == StatRole.ExtraPierce) stat.Rounding = RoundingPolicy.Floor;
            items.Add(stat);
        }
        items.Add(new RulesDefinition
        {
            Id = "combat.rules", DefenseK = 100, ReductionCap = 0.9, PeriodBudget = 64,
            ProjectilePoolInitial = 16, ProjectilePoolCapacity = 512, HitLayerMask = -1, RandomSeed = 8102,
            HostilePairs = new[] { new FactionPair { Attacker = "player", Target = "enemy" }, new FactionPair { Attacker = "enemy", Target = "player" } }
        });
        items.Add(Character("player", "player", 100, 10, 5, 0.1, "buff.hurtInvulnerability"));
        items.Add(Character("enemy", "enemy", 20, 10, 2, 0, null));
        items.Add(Character("fastEnemy", "enemy", 10, 8, 3.5, 0, null));
        items.Add(Damage("buff.projectileDamage", 1, true));
        items.Add(Damage("buff.contactDamage", 1, false));
        items.Add(new BuffDefinition { Id = "buff.levelHeal", Operations = new[] { new BuffOperation { Action = BuffAction.Heal, MaximumHealthFraction = 0.1 } } });
        items.Add(new BuffDefinition { Id = "buff.hurtInvulnerability", Lifetime = BuffLifetime.Timed, Duration = 0.5, Invulnerable = true });

        // 以下演示定义用于回归和手动试验，未挂到默认武器，不暗示这些内容已成为正式玩法。
        var dot = Damage("demo.dot", 0.2, false); dot.Lifetime = BuffLifetime.Timed; dot.Duration = 3; dot.Periodic = true; dot.Interval = 1; items.Add(dot);
        var attack = Attribute("demo.attack", Mod(StatRole.Attack, 0.2, ModifierScope.AllWeapons, ModifierOperation.Percent)); attack.Lifetime = BuffLifetime.Timed; attack.Duration = 3; items.Add(attack);
        var slow = Attribute("demo.slow", Mod(StatRole.MoveSpeed, -0.3, ModifierScope.Character, ModifierOperation.Percent)); slow.Lifetime = BuffLifetime.Timed; slow.Duration = 3; items.Add(slow);
        items.Add(Attribute("test.health", Mod(StatRole.MaxHealth, 50)));
        items.Add(Attribute("test.defense", Mod(StatRole.Defense, 100)));
        items.Add(Attribute("test.reduction", new ModifierDefinition { Operation = ModifierOperation.IndependentReduction, Value = 0.8 }));
        items.Add(Attribute("test.attackFlat", Mod(StatRole.Attack, 20, ModifierScope.AllWeapons)));
        items.Add(Attribute("test.attackPercent", Mod(StatRole.Attack, 0.3, ModifierScope.AllWeapons, ModifierOperation.Percent)));
        items.Add(Attribute("test.crit", Mod(StatRole.CritChance, 0.05, ModifierScope.AllWeapons)));
        items.Add(Attribute("test.frequency", Mod(StatRole.AttackFrequency, 1, ModifierScope.WeaponInstance, ModifierOperation.Percent)));
        AddGrowth(items, "growth.damage", StatRole.Attack, 2, ModifierScope.WeaponInstance, false, 0);
        AddGrowth(items, "growth.multishot", StatRole.ProjectileCount, 1, ModifierScope.WeaponInstance, true, 3);
        AddGrowth(items, "growth.pierce", StatRole.ExtraPierce, 1, ModifierScope.WeaponInstance, true, 3);
        AddGrowth(items, "growth.permanentDamage", StatRole.Attack, 1, ModifierScope.AllWeapons, true, 5);
        AddGrowth(items, "growth.permanentHealth", StatRole.MaxHealth, 10, ModifierScope.Character, true, 5);
        AddGrowth(items, "growth.permanentPickup", StatRole.PickupRadius, 0.2, ModifierScope.Character, true, 5);
        AddGrowth(items, "growth.frequency", StatRole.AttackFrequency, 0, ModifierScope.WeaponInstance, true, 5);
        var frequency = (GrowthDefinition)items.Find(x => x.Id == "growth.frequency");
        frequency.Policy = GrowthPolicy.IntervalToFrequency; frequency.BaseInterval = 0.6; frequency.IntervalReductionPerLevel = 0.05;
        items.Add(Skill("skill.starter", DeliveryPolicy.StraightProjectile, "buff.projectileDamage"));
        items.Add(Skill("skill.contact", DeliveryPolicy.InstantArea, "buff.contactDamage"));
        var demo = Skill("demo.area", DeliveryPolicy.InstantArea, "buff.projectileDamage");
        demo.Entries = new[] { demo.Entries[0], new SkillEntry { Id = "dot", Order = 1, Trigger = SkillTrigger.Hit, Buff = "demo.dot", Target = SkillTarget.HitTarget, Condition = SkillCondition.PreviousDamageDealt, DependsOn = "damage" } };
        items.Add(demo);
        items.Add(new WeaponDefinition
        {
            Id = "weapon.starter", Skill = "skill.starter",
            Stats = new[] { Base(StatRole.Attack, 10), Base(StatRole.AttackFrequency, 1 / 0.6), Base(StatRole.Range, 6), Base(StatRole.ProjectileSpeed, 12), Base(StatRole.ProjectileCount, 1), Base(StatRole.ExtraPierce, 0) }
        });
        AddAbilitySamples(items);
        return items;
    }
    internal static void AddAbilitySamples(List<Definition> items)
    {
        foreach (string id in new[] { "State", "State.Control", "State.Control.Stunned", "Ability", "Ability.Attack", "Ability.Cast", "Event", "Event.Release" })
            items.Add(new TagDefinition { Id = id, Description = "GAS 风格能力样例标签，可按项目配置扩充" });
        items.Add(new BuffDefinition { Id = "demo.stun", Lifetime = BuffLifetime.Timed, Duration = 1,
            GrantedTags = new[] { new TagReference { Tag = "State.Control.Stunned" } } });
        foreach (string id in new[] { "skill.starter", "skill.contact" })
            ((SkillDefinition)items.Find(x => x.Id == id)).TagRules = AttackTagRules();
        var windup = Skill("demo.windup", DeliveryPolicy.StraightProjectile, "buff.projectileDamage");
        windup.WindupSeconds = 0.3; windup.RecoverySeconds = 0.2; windup.CooldownSeconds = 0.6;
        windup.TagRules = AttackTagRules(); items.Add(windup);
        var gated = (SkillDefinition)windup.Copy(); gated.Id = "demo.event";
        gated.ReleaseEvent = "Event.Release"; gated.EventTimeoutSeconds = 1; items.Add(gated);
    }
    internal static SkillTagRule[] AttackTagRules() => new[]
    {
        new SkillTagRule { Use = SkillTagUse.Identity, Tag = "Ability.Attack" },
        new SkillTagRule { Use = SkillTagUse.SourceBlocked, Tag = "State.Control", Match = TagMatchPolicy.IncludeDescendants },
        new SkillTagRule { Use = SkillTagUse.CancelOnSource, Tag = "State.Control", Match = TagMatchPolicy.IncludeDescendants }
    };
    internal static SkillDefinition Skill(string id, DeliveryPolicy delivery, string damage)
        => new SkillDefinition
        {
            Id = id, Delivery = delivery, FanAngleDegrees = 10, ProjectileRadius = 0.08, AreaRadius = 2,
            Entries = new[] { new SkillEntry { Id = "damage", Trigger = SkillTrigger.Hit, Target = SkillTarget.HitTarget, Buff = damage } }
        };
    internal static BaseStat Base(StatRole role, double value) => new BaseStat { Stat = Stat(role), Value = value };
    private static CharacterDefinition Character(string id, string faction, double health, double attack, double speed, double crit, string hurt)
        => new CharacterDefinition
        {
            Id = id, Faction = faction, InitialHealthFraction = 1, HurtInvulnerabilityBuff = hurt,
            Stats = new[] { Base(StatRole.MaxHealth, health), Base(StatRole.Attack, attack), Base(StatRole.MoveSpeed, speed), Base(StatRole.CritChance, crit), Base(StatRole.CritMultiplier, 2), Base(StatRole.Defense, 0), Base(StatRole.AttackFrequency, 1 / 0.6), Base(StatRole.ProjectileCount, 1), Base(StatRole.ExtraPierce, 0), Base(StatRole.Range, 6), Base(StatRole.ProjectileSpeed, 12), Base(StatRole.PickupRadius, 1.2) }
        };
    private static void AddGrowth(List<Definition> items, string id, StatRole role, double amount, ModifierScope scope, bool capped, int cap)
    {
        items.Add(Attribute("buff." + id, Mod(role, amount, scope)));
        items.Add(new GrowthDefinition { Id = id, Buff = "buff." + id, HasLevelCap = capped, LevelCap = cap });
    }
}
