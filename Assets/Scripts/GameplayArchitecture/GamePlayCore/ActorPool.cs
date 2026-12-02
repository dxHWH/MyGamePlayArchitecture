using System;
using System.Collections.Generic;
using UnityEngine;

namespace GamePlayArchitecture
{
    /// <summary>
    /// Scene-owned pool. Factories must return complete, inactive Actors.
    /// Configure runs before activation; BeginPlay runs once, pool hooks run per lease.
    /// Release retires immediately but only makes the object available at the end of World.LateUpdate.
    /// Raw Actor references are not lease handles: do not retain them across rentals.
    /// Delayed returns created by this pool capture and validate their original rental.
    /// </summary>
    public sealed class ActorPool<T> : IDisposable where T : AActor
    {
        private sealed class Entry : IPoolable
        {
            private readonly ActorPool<T> _owner;
            internal readonly T Actor;
            internal Entry(ActorPool<T> owner, T actor) { _owner = owner; Actor = actor; }
            public void OnSpawn()
            {
                // Throw inside the generic pool callback so it discards this Entry and
                // recreates the slot on the next Acquire, rather than circulating a dead Actor.
                if (Actor == null)
                    throw new InvalidOperationException("A pooled Actor was destroyed externally. Use Despawn instead.");
            }
            public void OnRecycle()
            {
                if (Actor == null) return;
                ++_owner._callbackDepth;
                try
                {
                    Actor.gameObject.SetActive(false);
                    Actor.PrepareForPoolRelease();
                }
                finally
                {
                    // Keep the expired rental delegate while idle. A stale Despawn then
                    // fails lease validation instead of falling back to Unity Destroy.
                    --_owner._callbackDepth;
                }
            }
        }

        private sealed class Rental
        {
            internal PoolObject<Entry> Lease;
            internal T Actor;
            internal bool Returning;
            internal TimerHandle Timer = TimerHandle.Invalid;
        }

        private readonly ObjectPool<Entry> _pool;
        private readonly World _world;
        private readonly Dictionary<T, Rental> _rentals = new Dictionary<T, Rental>();
        private int _callbackDepth;
        private bool _disposed;

        private bool HasWorld => _world != null && World.HasInstance && World.Instance == _world;

        public int Capacity => _pool.Capacity;
        public int CountActive => _pool.CountActive;
        public int CountInactive => _pool.CountInactive;

        public ActorPool(int initialCapacity, Func<T> factory, int maxCapacity = int.MaxValue)
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            _world = World.Instance;
            if (_world == null) throw new InvalidOperationException("Cannot create an Actor pool without a World.");
            _pool = new ObjectPool<Entry>(initialCapacity, () =>
            {
                ++_callbackDepth;
                try
                {
                    T actor = factory();
                    if (actor == null) throw new InvalidOperationException("Actor factory returned null.");
                    if (actor.gameObject.activeSelf)
                    {
                        UnityEngine.Object.Destroy(actor.gameObject);
                        throw new InvalidOperationException("Actor factory must return an inactive GameObject.");
                    }
                    return new Entry(this, actor);
                }
                finally { --_callbackDepth; }
            }, DestroyEntry, maxCapacity);
        }

        /// <summary>Returns null at the capacity limit. Never retain a raw Actor reference across rentals.</summary>
        public T Acquire(Action<T> configure = null)
        {
            if (_disposed) throw new ObjectDisposedException(nameof(ActorPool<T>));
            if (!HasWorld) throw new InvalidOperationException("This Actor pool belongs to a World that has been destroyed.");
            if (!_pool.Acquire(out var lease)) return null;
            T actor = lease.Value.Actor;

            var rental = new Rental { Actor = actor, Lease = lease };
            _rentals.Add(actor, rental);
            actor.PoolReturnRequested = delay => RequestReturn(rental, delay);
            try
            {
                ++_callbackDepth;
                try
                {
                    actor.PrepareForPoolAcquire();
                    if (!CanActivate(rental)) return AbandonActivation(rental);
                    configure?.Invoke(actor);
                    if (!CanActivate(rental)) return AbandonActivation(rental);
                    actor.gameObject.SetActive(true);
                    // OnEnable is also user code and can retire the Actor.
                    return CanActivate(rental) ? actor : AbandonActivation(rental);
                }
                finally { --_callbackDepth; }
            }
            catch (Exception error)
            {
                // The failed instance is never exposed to gameplay. Release through the same safe boundary.
                try { RequestReturn(rental, 0f); }
                catch (Exception cleanupError) { throw new AggregateException(error, cleanupError); }
                throw;
            }
        }

        private bool CanActivate(Rental rental)
        {
            return IsCurrent(rental) && !rental.Returning && rental.Actor != null &&
                !rental.Actor.IsRetiring && HasWorld;
        }

        private T AbandonActivation(Rental rental)
        {
            RequestReturn(rental, 0f);
            return null;
        }

        /// <summary>
        /// Release a currently owned Actor. The raw reference does not identify an older
        /// rental; use this pool's delay argument rather than scheduling Release yourself.
        /// </summary>
        public bool Release(T actor, float delay = 0f)
        {
            return !_disposed && actor != null && _rentals.TryGetValue(actor, out var rental)
                && RequestReturn(rental, delay);
        }

        private bool IsCurrent(Rental rental)
        {
            return !_disposed && _pool.IsValid(rental.Lease)
                && _rentals.TryGetValue(rental.Actor, out var current) && ReferenceEquals(current, rental);
        }

        private bool RequestReturn(Rental rental, float delay)
        {
            if (float.IsNaN(delay) || float.IsInfinity(delay) || delay < 0f)
                throw new ArgumentOutOfRangeException(nameof(delay));
            if (!IsCurrent(rental) || rental.Returning) return false;
            rental.Returning = true;
            ++_callbackDepth;
            try { if (rental.Actor != null) rental.Actor.Retire(); }
            finally
            {
                --_callbackDepth;
                if (HasWorld)
                {
                    if (delay > 0f && TimerSystem.Instance != null)
                    {
                        rental.Timer = TimerSystem.Instance.CreateTimer(delay, () =>
                        {
                            rental.Timer = TimerHandle.Invalid;
                            QueueReturn(rental);
                        });
                    }
                    else QueueReturn(rental);
                }
            }
            return true;
        }

        private void QueueReturn(Rental rental)
        {
            if (HasWorld && IsCurrent(rental)) World.Defer(() => CompleteReturn(rental));
        }

        private void CompleteReturn(Rental rental)
        {
            if (!IsCurrent(rental)) return;
            try
            {
                if (rental.Actor == null || rental.Actor.HasFailedBeginPlay)
                    _pool.Discard(ref rental.Lease);
                else _pool.Recycle(ref rental.Lease);
            }
            finally
            {
                // A failed callback invalidates/discards its pool slot too.
                if (!_pool.IsValid(rental.Lease)) _rentals.Remove(rental.Actor);
            }
        }

        private void DestroyEntry(Entry entry)
        {
            T actor = entry.Actor;
            if (actor == null) return;
            ++_callbackDepth;
            try
            {
                actor.PoolReturnRequested = null;
                try { actor.Retire(); }
                finally
                {
                    actor.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(actor.gameObject);
                }
            }
            finally
            {
                --_callbackDepth;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            if (_callbackDepth != 0)
                throw new InvalidOperationException("Cannot dispose an Actor pool from one of its callbacks.");
            _disposed = true;
            foreach (Rental rental in _rentals.Values)
            {
                if (rental.Timer != TimerHandle.Invalid && TimerSystem.HasInstance)
                    TimerSystem.Instance.StopTimer(rental.Timer);
            }
            _rentals.Clear();
            _pool.Dispose();
        }
    }
}
