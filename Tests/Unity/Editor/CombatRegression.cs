using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using GamePlayArchitecture;
using GamePlayArchitecture.Combat;
using GamePlayArchitecture.Combat.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

/// <summary>临时工程里的真实 Unity 回归；正式工程不包含此脚本，也不提供场景装配菜单。</summary>
[InitializeOnLoad]
public static class CombatRegression
{
    private const string CatalogPath = "Assets/CombatConfig/CombatCatalog.asset";
    private static readonly List<string> Results = new List<string>();
    private static int failed;
    static CombatRegression()
    {
        EditorApplication.playModeStateChanged += state =>
        {
            if (state != PlayModeStateChange.EnteredPlayMode || !SessionState.GetBool("CombatRegressionPending", false)) return;
            SessionState.EraseBool("CombatRegressionPending");
            Results.AddRange(SessionState.GetString("CombatEditorResults", "").Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries));
            RunRuntime();
        };
    }
    public static void RunPlayMode()
    {
        try
        {
            ImportChecks();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            SessionState.SetString("CombatEditorResults", string.Join("\n", Results));
            SessionState.SetBool("CombatRegressionPending", true);
            EditorApplication.EnterPlaymode();
        }
        catch (Exception error) { Fail(error); Finish(); }
    }
    private static void Check(bool condition, string name)
    {
        if (!condition) ++failed;
        Results.Add((condition ? "PASS " : "FAIL ") + name);
        Debug.Log("[CombatRegression] " + Results[Results.Count - 1]);
    }
    private static void Fail(Exception error) { ++failed; Results.Add("HARNESS_EXCEPTION " + error); Debug.LogError(error); }
    private static void Finish()
    {
        failed = Math.Max(failed, Results.Count(x => x.StartsWith("FAIL ", StringComparison.Ordinal)));
        Results.Add("SUMMARY passed=" + Results.Count(x => x.StartsWith("PASS ", StringComparison.Ordinal)) + " failures=" + failed);
        File.WriteAllLines("combat-regression-results.txt", Results);
        EditorApplication.Exit(failed == 0 ? 0 : 1);
    }
    private static CombatCsvImporter.PreparedImport Prepare(string folder = "Assets/CombatConfig/Tables")
        => CombatCsvImporter.Prepare(folder, "Assets/CombatConfig/Definitions", CatalogPath);
    private static void ImportChecks()
    {
        var catalog = Prepare().Commit();
        Check(catalog != null && catalog.CreateRuntimeCatalog().Rules.DefenseK == 100, "CSV创建可编辑SO并读取配置");
        var original = catalog.Definitions.ToDictionary(x => x.Definition.Id);
        var guids = original.ToDictionary(x => x.Key, x => AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(x.Value)));
        Prepare().Commit();
        Check(catalog.Definitions.All(x => original[x.Definition.Id] == x && guids[x.Definition.Id] == AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(x))), "重复导入保留对象引用与GUID");
        var first = original["player"];
        first.Definition.Source = DefinitionSource.ScriptableObject;
        bool rejected = false;
        try { Prepare(); } catch (ConfigurationException) { rejected = true; }
        Check(rejected, "CSV不能覆盖SO编辑来源"); first.Definition.Source = DefinitionSource.Csv;
        var paths = catalog.Definitions.Select(AssetDatabase.GetAssetPath).Concat(new[] { CatalogPath }).ToArray();
        var bytes = paths.ToDictionary(x => x, File.ReadAllBytes);
        var before = catalog.Definitions.ToDictionary(x => x, x => EditorJsonUtility.ToJson(x));
        string folder = Path.GetFullPath("CombatCsvRegression"); Directory.CreateDirectory(folder);
        var changed = catalog.Definitions.Select(x => x.Definition.Copy()).ToArray();
        foreach (var stat in changed.OfType<StatDefinition>()) stat.Unit += "-changed-before-failure";
        foreach (var pair in CombatCsv.Write(changed)) File.WriteAllText(Path.Combine(folder, pair.Key), pair.Value);
        rejected = false;
        try { Prepare(folder).Commit(i => { if (i == 2) throw new IOException("EXPECTED_IMPORT_FAILURE"); }); }
        catch (IOException) { rejected = true; }
        Check(rejected && paths.All(x => bytes[x].SequenceEqual(File.ReadAllBytes(x))) && before.All(x => EditorJsonUtility.ToJson(x.Key) == x.Value), "中途写入失败回滚内存与磁盘整批");
        var definitions = catalog.Definitions.Select(x => x.Definition).Where(x => x.Id != "demo.attack").ToArray();
        foreach (var pair in CombatCsv.Write(definitions)) File.WriteAllText(Path.Combine(folder, pair.Key), pair.Value);
        var deleted = Prepare(folder);
        Check(deleted.Report.Contains("demo.attack"), "删行预检报告差异");
        deleted.Commit();
        Check(catalog.Definitions.Contains(original["demo.attack"]) && AssetDatabase.LoadAssetAtPath<CombatDefinitionAsset>(AssetDatabase.GetAssetPath(original["demo.attack"])) != null, "删行不删除资产或引用");
        Prepare().Commit();
        var old = File.ReadAllBytes(CatalogPath);
        File.AppendAllText(Path.Combine(folder, "rules.csv"), "broken,row\n"); rejected = false;
        try { Prepare(folder); } catch (ConfigurationException) { rejected = true; }
        Check(rejected && old.SequenceEqual(File.ReadAllBytes(CatalogPath)), "非法CSV预检不留下部分更新");
    }
    private static CombatantBehaviour Spawn(string id, Vector3 position, CombatSessionBehaviour session, bool armed)
    {
        var go = new GameObject(id); go.transform.position = position; go.AddComponent<APawn>();
        go.AddComponent<CircleCollider2D>().radius = 0.25f;
        var combat = go.AddComponent<CombatantBehaviour>();
        combat.ConfigureAssets(session.CatalogAsset.Definitions.OfType<CombatCharacterAsset>().Single(x => x.Data.Id == id),
            armed ? session.CatalogAsset.Definitions.OfType<CombatWeaponAsset>().Single(x => x.Data.Id == "weapon.starter") : null);
        combat.Initialize(session); return combat;
    }
    private static void RunRuntime()
    {
        try
        {
            Time.timeScale = 1; Physics2D.simulationMode = SimulationMode2D.Script;
            var prefabObject = new GameObject("Test Projectile Prefab"); prefabObject.SetActive(false);
            var prefab = prefabObject.AddComponent<CombatProjectileActor>();
            var session = new GameObject("Combat Session").AddComponent<CombatSessionBehaviour>();
            session.ConfigureAssets(AssetDatabase.LoadAssetAtPath<CombatCatalogAsset>(CatalogPath), prefab); session.StartSession();
            var player = Spawn("player", Vector3.zero, session, true);
            var enemy = Spawn("enemy", Vector3.right * 2, session, false);
            // 同目标额外碰撞体不能使一枚弹体扣两次血。
            enemy.gameObject.AddComponent<BoxCollider2D>().size = Vector2.one * 0.3f;
            Physics2D.SyncTransforms();
            session.StepCombat(0.02); Check(session.ActiveProjectiles == 1, "真实自动武器创建ActorPool弹体");
            var timers = TimerSystem.Instance;
            Check(timers.OwnsScope(session.Runtime.Timers) && session.Runtime.Timers.Count == 1, "战斗域由自研TimerSystem创建并持有真实冷却任务");
            bool frameFired = false;
            timers.CreateTimer(0.1f, () => frameFired = true);
            typeof(TimerSystem).GetMethod("Tick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(timers, new object[] { 1f, 1f });
            Check(frameFired && session.Runtime.Time == 0.02 && player.Weapon.Progress == 0, "普通帧计时仍生效且不会重复推进战斗域");
            var shot = Object.FindObjectsOfType<CombatProjectileActor>().Single(x => x.gameObject.activeInHierarchy);
            var oldShot = shot.Delivery;
            double hp = enemy.Runtime.Health; Vector3 position = shot.transform.position;
            session.SetPaused("observation", true); session.StepCombat(1);
            Check(enemy.Runtime.Health == hp && shot.transform.position == position && session.Runtime.Time == 0.02, "观察台暂停阻止弹体和战斗时钟");
            session.SetPaused("upgrade", true); session.SetPaused("observation", false); session.StepCombat(1);
            Check(shot.transform.position == position, "嵌套暂停释放一个原因仍不恢复"); session.SetPaused("upgrade", false);
            session.StepCombat(0.2);
            Check(enemy.Runtime.Health == 10 && shot.IsRetiring, "真实CircleCast命中去重并按名额退休");
            typeof(World).GetMethod("LateUpdate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(World.Instance, null);
            session.StepCombat(0.4); Check(session.ActiveProjectiles == 1, "冷却完成再次投递");
            var second = Object.FindObjectsOfType<CombatProjectileActor>().Single(x => x.gameObject.activeInHierarchy);
            Check(second == shot && second.Delivery != oldShot && second.Delivery.RemainingTargets == 1, "弹体物理实例复用但快照和记录重新创建");
            int deaths = 0; enemy.Runtime.Died += _ => ++deaths;
            session.StepCombat(0.2); Check(deaths == 1 && enemy.Runtime.Health == 0, "实际投递死亡只结算一次");

            var pool = new ActorPool<APawn>(1, () =>
            {
                var go = new GameObject("Pooled Target"); go.SetActive(false);
                var pawn = go.AddComponent<APawn>(); go.AddComponent<CombatantBehaviour>().ConfigureAssets(enemy.CharacterAsset); return pawn;
            }, 1);
            AbilityHandle pooledAbility = default;
            APawn body = pool.Acquire(p => p.GetComponent<CombatantBehaviour>().Initialize(session,
                afterCreate: c => pooledAbility = c.Abilities.Grant("demo.windup")));
            Check(body.GetComponent<CombatantBehaviour>().Abilities.Find(pooledAbility) != null, "非激活池对象在出生初始化范围内完成附属技能授予");
            var oldTarget = body.GetComponent<CombatantBehaviour>().Target;
            body.Despawn(); Check(!oldTarget.IsValid, "退休立即使目标句柄失效");
            typeof(World).GetMethod("LateUpdate", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(World.Instance, null);
            APawn reuse = pool.Acquire(p => p.GetComponent<CombatantBehaviour>().Initialize(session));
            var newTarget = reuse.GetComponent<CombatantBehaviour>().Target;
            Check(newTarget.Entity.Abilities.Find(pooledAbility) == null, "池复用后旧附属技能授予失效");
            Check(reuse == body && !newTarget.Identity.Equals(oldTarget.Identity) && newTarget.Entity.Health == 20 && newTarget.Entity.Buffs.Count == 0, "角色池复用重新出生满血且无旧Buff");
            pool.Dispose();
            AbilityRuntimeChecks(session, player);
            session.EndSession(); Check(!player.Target.IsValid && session.ActiveProjectiles == 0, "结束对局清理角色与投递");
            Check(session.Runtime.Timers.IsDisposed && session.Runtime.Timers.Count == 0 && !timers.OwnsScope(session.Runtime.Timers), "结束对局从TimerSystem注销计时域");
        }
        catch (Exception error) { Fail(error); }
        Finish();
    }

    private static void AbilityRuntimeChecks(CombatSessionBehaviour session, CombatantBehaviour player)
    {
        player.Weapon.Dispose();
        var target = Spawn("enemy", Vector3.right * 5, session, false);
        Physics2D.SyncTransforms();
        var handle = player.Abilities.Grant("demo.windup");
        var run = session.TryActivate(player, handle, target.Target).Execution;
        Check(run != null && run.Phase == AbilityPhase.Preparing && session.ActiveProjectiles == 0,
            "Unity统一主动入口前摇期间不生成弹体");
        var stun = player.Runtime.Buffs.Apply("demo.stun", target.Runtime.Capture(), new EffectExecution(), "cancel");
        session.StepCombat(0.4);
        Check(run.Phase == AbilityPhase.Cancelled && run.TaskCount == 0 && session.ActiveProjectiles == 0,
            "真实Buff标签取消待投递能力并撤销计时任务");
        player.Runtime.Buffs.Remove(stun.Handle);
        run = session.TryActivate(player, handle, target.Target).Execution;
        session.SetPaused("ability", true); session.StepCombat(1);
        Check(run.Phase == AbilityPhase.Preparing && session.ActiveProjectiles == 0, "真实会话暂停冻结技能前摇");
        session.SetPaused("ability", false); session.StepCombat(0.4);
        var shot = Object.FindObjectsOfType<CombatProjectileActor>().Single(x => x.gameObject.activeInHierarchy && !x.IsRetiring);
        Check(run.Committed && run.Phase == AbilityPhase.Recovery && Math.Abs(shot.Delivery.Distance - 1.2) < 0.00001,
            "前摇在步中提交的新弹体只飞出生后的剩余时间");
        run.Cancel(); Vector3 position = shot.transform.position; session.StepCombat(0.1);
        Check(shot.transform.position.x > position.x && session.ActiveProjectiles == 1, "取消后摇保留已发射弹体继续飞行");
        session.StepCombat(0.3);
        var eventHandle = player.Abilities.Grant("demo.event");
        var waiting = session.TryActivate(player, eventHandle, target.Target).Execution;
        session.StepCombat(0.3);
        Check(waiting.Phase == AbilityPhase.WaitingForEvent && !player.Abilities.SendSignal(eventHandle, waiting.Id + 1, "Event.Release"),
            "真实投递等待指定运行实例的事件票据");
        Check(player.Abilities.SendSignal(eventHandle, waiting.Id, "Event.Release") && waiting.Committed && session.ActiveProjectiles == 1,
            "正确事件通过同一投递管线创建弹体");
    }
}
