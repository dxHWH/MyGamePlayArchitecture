using System;
using System.Collections.Generic;
using GamePlayArchitecture;

internal static class Program
{
    private static int _checks;

    private sealed class Item : IPoolable
    {
        public Action Spawn;
        public Action Recycle;
        public int Spawns;
        public int Recycles;
        public void OnSpawn() { ++Spawns; Spawn?.Invoke(); }
        public void OnRecycle() { ++Recycles; Recycle?.Invoke(); }
    }

    private sealed class FactoryOnlyItem : IPoolable
    {
        public readonly int Id;
        public FactoryOnlyItem(int id) { Id = id; }
        public void OnSpawn() { }
        public void OnRecycle() { }
    }

    private static void Check(bool condition, string message)
    {
        ++_checks;
        if (!condition) throw new Exception(message);
    }

    private static void Throws<T>(Action action, string message) where T : Exception
    {
        ++_checks;
        try { action(); }
        catch (T) { return; }
        throw new Exception(message);
    }

    private static int Main()
    {
        var tests = new Action[]
        {
            ZeroCapacityAndFactory, InvalidAndCopiedLeases, ForeignLeases,
            ReentrantReturn, NestedAcquireDuringSpawn, NestedAcquireDuringReturn,
            SpawnFailure, ReturnFailure, AtomicGrowthFailure, ConstructorFailure,
            NullFactory, CleanupFailure, Disposal, DisposalFailure,
            CallbackDisposal, CapacityLimit, ReentrantFactory, ReplacementFactoryReentry,
            DiscardValidation, ReentrantDiscard, DiscardCleanupFailure, LeaseStress
        };
        try
        {
            foreach (Action test in tests)
            {
                test();
                Console.WriteLine("PASS " + test.Method.Name);
            }
            Console.WriteLine($"PASS: {tests.Length} cases, {_checks} assertions");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }

    private static void ZeroCapacityAndFactory()
    {
        using var pool = new ObjectPool<Item>(0);
        Check(pool.Acquire(out var lease), "Zero capacity must grow.");
        Check(pool.Capacity == 1 && lease.Value.Spawns == 1, "First lease must initialize once.");
        Check(pool.Recycle(ref lease) && !lease.IsValid, "Returning clears lease.");
        using var factoryPool = new ObjectPool<FactoryOnlyItem>(0, () => new FactoryOnlyItem(42));
        factoryPool.Acquire(out var custom);
        Check(custom.Value.Id == 42, "Factory supports types without a parameterless constructor.");
        Throws<ArgumentOutOfRangeException>(() => new ObjectPool<Item>(-1), "Negative capacity rejected.");
    }

    private static void InvalidAndCopiedLeases()
    {
        using var pool = new ObjectPool<Item>(1);
        pool.Acquire(out var first);
        var copy = first;
        var item = first.Value;
        var invalid = default(PoolObject<Item>);
        Check(!pool.Recycle(ref invalid), "Default lease cannot release occupied slot zero.");
        Check(pool.Recycle(ref first), "Initial lease returns.");
        Check(!copy.IsValid && copy.Value == null && !pool.Recycle(copy), "Copies expire together.");
        pool.Acquire(out var next);
        Check(ReferenceEquals(item, next.Value) && next.Generation != copy.Generation, "Reuse changes generation.");
        Check(!pool.Recycle(copy) && next.IsValid, "Stale lease cannot return a later use.");
        Check(pool.CountActive == 1 && pool.CountInactive == 0, "Stale return preserves inventory.");
    }

    private static void ForeignLeases()
    {
        using var a = new ObjectPool<Item>(1);
        using var b = new ObjectPool<Item>(1);
        a.Acquire(out var first);
        b.Acquire(out var foreign);
        Check(!a.Recycle(foreign) && !a.TryGet(foreign, out _), "Foreign lease rejected.");
        Check(first.IsValid && foreign.IsValid && foreign.Value.Recycles == 0, "Neither owner is changed.");
    }

    private static void ReentrantReturn()
    {
        using var pool = new ObjectPool<Item>(1);
        pool.Acquire(out var lease);
        var copy = lease;
        var item = lease.Value;
        bool innerAccepted = true;
        item.Recycle = () => innerAccepted = pool.Recycle(copy);
        Check(pool.Recycle(ref lease), "Outer return succeeds.");
        Check(!innerAccepted && item.Recycles == 1, "Reentrant return cannot invoke callback again.");
        Check(pool.CountInactive == 1 && pool.CountActive == 0, "No duplicate free index.");
    }

    private static void NestedAcquireDuringSpawn()
    {
        using var pool = new ObjectPool<Item>(1);
        pool.Acquire(out var setup);
        Item item = setup.Value;
        pool.Recycle(ref setup);
        PoolObject<Item> nested = default;
        item.Spawn = () => pool.Acquire(out nested);
        pool.Acquire(out var outer);
        Check(outer.IsValid && nested.IsValid && !ReferenceEquals(outer.Value, nested.Value), "Nested acquire survives growth.");
        Check(pool.CountActive == 2 && pool.Capacity == 2, "Nested leases counted once.");
    }

    private static void NestedAcquireDuringReturn()
    {
        using var pool = new ObjectPool<Item>(1);
        pool.Acquire(out var lease);
        PoolObject<Item> nested = default;
        lease.Value.Recycle = () => pool.Acquire(out nested);
        pool.Recycle(ref lease);
        Check(nested.IsValid && pool.CountActive == 1 && pool.CountInactive == 1, "Release callbacks may grow other slots.");
        pool.Acquire(out var next);
        Check(!ReferenceEquals(nested.Value, next.Value), "Releasing slot was not prematurely acquired.");
    }

    private static void SpawnFailure()
    {
        int created = 0, destroyed = 0;
        using var pool = new ObjectPool<Item>(1, () =>
        {
            ++created;
            return new Item { Spawn = created == 1 ? (Action)(() => throw new InvalidOperationException()) : null };
        }, _ => ++destroyed);
        Throws<InvalidOperationException>(() => pool.Acquire(out _), "Spawn failure propagates.");
        Check(destroyed == 1 && pool.CountActive == 0 && pool.CountInactive == 1, "Failed spawn discards instance and releases slot.");
        pool.Acquire(out var recovered);
        Check(created == 2 && recovered.IsValid && pool.Capacity == 1, "Retry replaces poisoned object without growing.");
    }

    private static void ReturnFailure()
    {
        int destroyed = 0;
        using var pool = new ObjectPool<Item>(1, onDestroy: _ => ++destroyed);
        pool.Acquire(out var lease);
        var stale = lease;
        var failed = lease.Value;
        failed.Recycle = () => throw new InvalidOperationException();
        Throws<InvalidOperationException>(() => pool.Recycle(ref lease), "Release failure propagates.");
        Check(!lease.IsValid && !stale.IsValid && destroyed == 1 && pool.CountInactive == 1, "Failed return invalidates all copies and discards.");
        pool.Acquire(out var replacement);
        Check(replacement.IsValid && !ReferenceEquals(replacement.Value, failed), "Failed object is not reused.");
    }

    private static void AtomicGrowthFailure()
    {
        int creates = 0, destroys = 0;
        bool fail = true;
        using var pool = new ObjectPool<Item>(2, () =>
        {
            if (++creates == 4 && fail) throw new InvalidOperationException();
            return new Item();
        }, _ => ++destroys);
        pool.Acquire(out var first);
        pool.Acquire(out var second);
        Throws<InvalidOperationException>(() => pool.Acquire(out _), "Growth factory failure propagates.");
        Check(pool.Capacity == 2 && pool.CountActive == 2 && pool.CountInactive == 0, "Failed growth publishes no storage or indices.");
        Check(first.IsValid && second.IsValid && destroys == 1, "Failed growth destroys only unpublished new objects.");
        fail = false;
        pool.Acquire(out var next);
        Check(next.IsValid && pool.Capacity == 4 && pool.CountActive == 3, "Retry can grow after failure.");
    }

    private static void ConstructorFailure()
    {
        int creates = 0, destroys = 0;
        Throws<InvalidOperationException>(() => new ObjectPool<Item>(3, () =>
        {
            if (++creates == 3) throw new InvalidOperationException();
            return new Item();
        }, _ => ++destroys), "Constructor failure propagates.");
        Check(destroys == 2, "Constructor cleans up completed factory objects.");
    }

    private static void NullFactory()
    {
        using var pool = new ObjectPool<Item>(0, () => null);
        Throws<InvalidOperationException>(() => pool.Acquire(out _), "Null factory result rejected.");
        Check(pool.Capacity == 0 && pool.CountActive == 0, "Null result does not publish an entry.");
    }

    private static void CleanupFailure()
    {
        using var pool = new ObjectPool<Item>(1, onDestroy: _ => throw new ApplicationException());
        pool.Acquire(out var lease);
        lease.Value.Recycle = () => throw new InvalidOperationException();
        Throws<AggregateException>(() => pool.Recycle(ref lease), "Both lifecycle and cleanup errors retained.");
        Check(pool.CountActive == 0 && pool.CountInactive == 1 && !lease.IsValid, "Cleanup failure still restores inventory.");
        // The slot is empty, so disposal has no remaining instance to destroy.
    }

    private static void Disposal()
    {
        int destroys = 0;
        var pool = new ObjectPool<Item>(3, onDestroy: _ => ++destroys);
        pool.Acquire(out var lease);
        var item = lease.Value;
        pool.Dispose();
        pool.Dispose();
        Check(destroys == 3 && item.Recycles == 0, "Dispose destroys idle and active instances once.");
        Check(!lease.IsValid && lease.Value == null && !pool.Recycle(lease), "Dispose invalidates outstanding leases.");
        Check(pool.IsDisposed && pool.Capacity == 0 && pool.CountActive == 0 && pool.CountInactive == 0, "Disposed inventory empty.");
        Throws<ObjectDisposedException>(() => pool.Acquire(out _), "Disposed acquire rejected.");
    }

    private static void DisposalFailure()
    {
        int destroys = 0;
        var pool = new ObjectPool<Item>(3, onDestroy: _ => { ++destroys; throw new ApplicationException(); });
        Throws<AggregateException>(pool.Dispose, "Disposal reports destruction failures.");
        Check(destroys == 3 && pool.IsDisposed, "Disposal continues cleanup after failure.");
        pool.Dispose();
        Check(destroys == 3, "Failed disposal remains idempotent.");
    }

    private static void CallbackDisposal()
    {
        using var pool = new ObjectPool<Item>(1);
        pool.Acquire(out var lease);
        lease.Value.Recycle = () => Throws<InvalidOperationException>(pool.Dispose, "Reentrant dispose rejected before mutation.");
        pool.Recycle(ref lease);
        Check(!pool.IsDisposed && pool.CountInactive == 1, "Rejected disposal leaves pool usable.");
    }

    private static void CapacityLimit()
    {
        using var pool = new ObjectPool<Item>(0, maxCapacity: 3);
        pool.Acquire(out var first);
        pool.Acquire(out var second);
        pool.Acquire(out var third);
        Check(!pool.Acquire(out var rejected) && !rejected.IsValid, "Max capacity rejects excess leases.");
        Check(pool.Capacity == 3 && pool.CountActive == 3, "Growth clamps to configured maximum.");
        pool.Recycle(ref second);
        Check(pool.Acquire(out _), "Capacity limit allows reusing returned slots.");
    }

    private static void ReentrantFactory()
    {
        ObjectPool<Item> pool = null;
        bool reenter = false;
        pool = new ObjectPool<Item>(1, () =>
        {
            if (reenter) pool.Acquire(out _);
            return new Item();
        });
        using (pool)
        {
            pool.Acquire(out var first);
            reenter = true;
            Throws<InvalidOperationException>(() => pool.Acquire(out _), "Factory cannot mutate inventory while growth is unpublished.");
            Check(first.IsValid && pool.Capacity == 1, "Reentrant growth leaves original inventory intact.");
            reenter = false;
            Check(pool.Acquire(out _), "Pool remains usable after rejected factory reentry.");
        }
    }

    private static void ReplacementFactoryReentry()
    {
        ObjectPool<Item> pool = null;
        PoolObject<Item> nested = default;
        bool reenter = false;
        pool = new ObjectPool<Item>(1, () =>
        {
            if (reenter)
            {
                reenter = false;
                pool.Acquire(out nested);
            }
            return new Item();
        });
        using (pool)
        {
            pool.Acquire(out var first);
            first.Value.Recycle = () => throw new InvalidOperationException();
            Throws<InvalidOperationException>(() => pool.Recycle(ref first), "Create vacant slot for replacement.");
            reenter = true;
            pool.Acquire(out var replacement);
            Check(nested.IsValid && replacement.IsValid && replacement.Value != null, "Replacement assignment survives factory-triggered growth.");
            Check(!ReferenceEquals(nested.Value, replacement.Value) && pool.CountActive == 2, "Replacement owns a distinct slot.");
        }
    }

    private static void DiscardValidation()
    {
        int destroyed = 0;
        using var pool = new ObjectPool<Item>(1, onDestroy: _ => ++destroyed);
        using var foreignPool = new ObjectPool<Item>(1);
        pool.Acquire(out var lease);
        foreignPool.Acquire(out var foreign);
        Item original = lease.Value;
        var copy = lease;
        var invalid = default(PoolObject<Item>);
        Check(!pool.Discard(ref invalid) && !pool.Discard(foreign), "Discard rejects default and foreign leases.");
        Check(lease.IsValid && foreign.IsValid && destroyed == 0, "Rejected discard leaves both pools intact.");
        Check(pool.Discard(ref lease), "Valid discard succeeds.");
        Check(!lease.IsValid && !copy.IsValid && original.Recycles == 0 && destroyed == 1,
            "Discard invalidates all copies and destroys without recycle callback.");
        Check(pool.CountActive == 0 && pool.CountInactive == 1, "Discard returns exactly one vacant slot.");
        pool.Acquire(out var replacement);
        Check(replacement.IsValid && !ReferenceEquals(original, replacement.Value) && pool.Capacity == 1,
            "Discarded instance is replaced without expanding capacity.");
        Check(!pool.Discard(copy) && replacement.IsValid, "Old generation cannot discard replacement.");
    }

    private static void ReentrantDiscard()
    {
        ObjectPool<Item> pool = null;
        PoolObject<Item> copy = default;
        PoolObject<Item> nested = default;
        bool discardAccepted = true, recycleAccepted = true, handleExpiredDuringCallback = false;
        pool = new ObjectPool<Item>(1, onDestroy: _ =>
        {
            if (pool.IsDisposed) return;
            handleExpiredDuringCallback = !copy.IsValid;
            discardAccepted = pool.Discard(copy);
            recycleAccepted = pool.Recycle(copy);
            pool.Acquire(out nested);
        });
        using (pool)
        {
            pool.Acquire(out var lease);
            copy = lease;
            pool.Discard(ref lease);
            Check(handleExpiredDuringCallback && !discardAccepted && !recycleAccepted,
                "Discard invalidates lease before cleanup reentry.");
            Check(nested.IsValid && pool.CountActive == 1 && pool.CountInactive == 1 && pool.Capacity == 2,
                "Nested acquire cannot borrow slot while destruction is in progress.");
            pool.Acquire(out var replacement);
            Check(replacement.IsValid && !ReferenceEquals(nested.Value, replacement.Value),
                "Returned vacant slot stays distinct after callback-triggered growth.");
        }
    }

    private static void DiscardCleanupFailure()
    {
        using var pool = new ObjectPool<Item>(1, onDestroy: _ => throw new ApplicationException());
        pool.Acquire(out var lease);
        var copy = lease;
        Throws<ApplicationException>(() => pool.Discard(ref lease), "Discard reports cleanup failure.");
        Check(!lease.IsValid && !copy.IsValid && pool.CountActive == 0 && pool.CountInactive == 1,
            "Cleanup exception still invalidates lease and frees vacant slot.");
        Check(!pool.Discard(copy), "Failed destruction cannot be attempted twice through old lease.");
    }

    private static void LeaseStress()
    {
        using var pool = new ObjectPool<Item>(0, maxCapacity: 32);
        var random = new Random(1807);
        var active = new List<PoolObject<Item>>();
        var expired = new List<PoolObject<Item>>();
        for (int i = 0; i < 5000; ++i)
        {
            if (active.Count > 0 && (active.Count == 32 || random.Next(2) == 0))
            {
                int index = random.Next(active.Count);
                var lease = active[index];
                expired.Add(lease);
                Check(pool.Recycle(lease), "Stress return must succeed.");
                active.RemoveAt(index);
            }
            else
            {
                Check(pool.Acquire(out var lease), "Stress acquire must succeed.");
                foreach (var other in active)
                    Check(!ReferenceEquals(lease.Value, other.Value), "Active leases must never share an instance.");
                active.Add(lease);
            }
            if (expired.Count > 0)
                Check(!pool.Recycle(expired[random.Next(expired.Count)]), "Random expired lease remains invalid.");
            Check(pool.CountActive == active.Count && pool.CountActive + pool.CountInactive == pool.Capacity,
                "Inventory invariant survives repeated reuse and growth.");
        }
    }
}
