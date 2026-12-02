using System;
using System.Collections.Generic;

namespace GamePlayArchitecture
{
    public interface IPoolable
    {
        void OnSpawn();
        void OnRecycle();
    }

    /// <summary>A lease for one use of an object. Copies expire together when it is returned.</summary>
    public readonly struct PoolObject<T> where T : class, IPoolable
    {
        internal readonly ObjectPool<T> Owner;
        public int Index { get; }
        public ulong Generation { get; }
        public static PoolObject<T> Invalid => default;
        public bool IsValid => Owner != null && Owner.IsValid(this);
        public T Value => Owner != null && Owner.TryGet(this, out T value) ? value : null;

        // Read-only aliases keep existing callers source compatible.
        public T elem => Value;
        public int index => Index;

        internal PoolObject(ObjectPool<T> owner, int index, ulong generation)
        {
            Owner = owner;
            Index = index;
            Generation = generation;
        }
    }

    /// <summary>
    /// Main-thread object pool. The factory must return a fresh instance. OnSpawn prepares
    /// a lease; callers may configure and activate the object after Acquire returns.
    /// Failed lifecycle callbacks discard the affected instance, leaving the slot reusable.
    /// </summary>
    public sealed class ObjectPool<T> : IDisposable where T : class, IPoolable
    {
        private enum EntryState { Available, Acquiring, InUse, Releasing }

        private struct Entry
        {
            public T Value;
            public ulong Generation;
            public EntryState State;
        }

        private readonly Func<T> _factory;
        private readonly Action<T> _onDestroy;
        private readonly int _maxCapacity;
        private Entry[] _entries = Array.Empty<Entry>();
        private Stack<int> _available = new Stack<int>();
        private int _countActive;
        private int _callbackDepth;
        private bool _growing;
        private bool _disposed;

        public int Capacity => _entries.Length;
        public int CountActive => _countActive;
        public int CountInactive => _available.Count;
        public bool IsDisposed => _disposed;

        public ObjectPool(int initialCapacity, Func<T> factory = null,
            Action<T> onDestroy = null, int maxCapacity = int.MaxValue)
        {
            if (initialCapacity < 0) throw new ArgumentOutOfRangeException(nameof(initialCapacity));
            if (maxCapacity < 1 || initialCapacity > maxCapacity)
                throw new ArgumentOutOfRangeException(nameof(maxCapacity));
            _factory = factory ?? (() => Activator.CreateInstance<T>());
            _onDestroy = onDestroy;
            _maxCapacity = maxCapacity;
            if (initialCapacity > 0) Grow(initialCapacity);
        }

        public bool Acquire(out PoolObject<T> obj)
        {
            obj = default;
            ThrowIfUnavailable();
            if (_available.Count == 0)
            {
                if (Capacity == _maxCapacity) return false;
                int nextCapacity = (int)Math.Min(_maxCapacity, Math.Max(1L, (long)Capacity * 2));
                Grow(nextCapacity);
            }

            int index = _available.Peek();
            ulong generation = checked(_entries[index].Generation + 1);
            _available.Pop();
            _entries[index].Generation = generation;
            _entries[index].State = EntryState.Acquiring;
            ++_countActive;
            try
            {
                if (_entries[index].Value == null)
                {
                    T value = CreateInstance();
                    _entries[index].Value = value;
                }
                ++_callbackDepth;
                try { _entries[index].Value.OnSpawn(); }
                finally { --_callbackDepth; }

                // Callbacks may have acquired other objects and grown the backing array.
                _entries[index].State = EntryState.InUse;
                obj = new PoolObject<T>(this, index, generation);
                return true;
            }
            catch (Exception error)
            {
                DiscardAndReturn(index, error);
                throw;
            }
        }

        public bool IsValid(PoolObject<T> obj)
        {
            return !_disposed && ReferenceEquals(obj.Owner, this) &&
                obj.Index >= 0 && obj.Index < Capacity && obj.Generation != 0 &&
                _entries[obj.Index].State == EntryState.InUse &&
                _entries[obj.Index].Generation == obj.Generation;
        }

        public bool TryGet(PoolObject<T> obj, out T value)
        {
            value = IsValid(obj) ? _entries[obj.Index].Value : null;
            return value != null;
        }

        public bool Recycle(ref PoolObject<T> obj)
        {
            if (_growing || !IsValid(obj)) return false;
            PoolObject<T> lease = obj;
            obj = default;
            return Recycle(lease);
        }

        public bool Recycle(PoolObject<T> obj)
        {
            if (_growing || !IsValid(obj)) return false;
            int index = obj.Index;
            // Invalidate all lease copies before invoking user code.
            _entries[index].State = EntryState.Releasing;
            try
            {
                ++_callbackDepth;
                try { _entries[index].Value.OnRecycle(); }
                finally { --_callbackDepth; }
            }
            catch (Exception error)
            {
                DiscardAndReturn(index, error);
                throw;
            }
            ReturnSlot(index);
            return true;
        }

        /// <summary>Destroys a failed instance without OnRecycle; its slot is recreated on next use.</summary>
        public bool Discard(ref PoolObject<T> obj)
        {
            if (_growing || !IsValid(obj)) return false;
            PoolObject<T> lease = obj;
            obj = default;
            return Discard(lease);
        }

        public bool Discard(PoolObject<T> obj)
        {
            if (_growing || !IsValid(obj)) return false;
            int index = obj.Index;
            _entries[index].State = EntryState.Releasing;
            T value = _entries[index].Value;
            _entries[index].Value = null;
            try { DestroyInstance(value); }
            finally { ReturnSlot(index); }
            return true;
        }

        private T CreateInstance()
        {
            ++_callbackDepth;
            try { return _factory() ?? throw new InvalidOperationException("Pool factory returned null."); }
            finally { --_callbackDepth; }
        }

        private void ReturnSlot(int index)
        {
            _entries[index].State = EntryState.Available;
            --_countActive;
            _available.Push(index);
        }

        private void DiscardAndReturn(int index, Exception error)
        {
            T value = _entries[index].Value;
            _entries[index].Value = null;
            _entries[index].State = EntryState.Releasing;
            try { DestroyInstance(value); }
            catch (Exception cleanupError) { throw new AggregateException(error, cleanupError); }
            finally { ReturnSlot(index); }
        }

        private void Grow(int newCapacity)
        {
            int oldCapacity = Capacity;
            Entry[] expanded = new Entry[newCapacity];
            _growing = true;
            int created = oldCapacity;
            try
            {
                Array.Copy(_entries, expanded, oldCapacity);
                for (; created < newCapacity; ++created)
                    expanded[created].Value = CreateInstance();

                // Publish storage and free indices together, only after every factory succeeds.
                int[] oldIndices = _available.ToArray();
                var available = new Stack<int>(newCapacity);
                for (int i = oldIndices.Length - 1; i >= 0; --i) available.Push(oldIndices[i]);
                for (int i = oldCapacity; i < newCapacity; ++i) available.Push(i);
                _entries = expanded;
                _available = available;
            }
            catch (Exception error)
            {
                List<Exception> errors = null;
                for (int i = oldCapacity; i < created; ++i)
                {
                    try { DestroyInstance(expanded[i].Value); }
                    catch (Exception cleanupError)
                    {
                        if (errors == null) errors = new List<Exception> { error };
                        errors.Add(cleanupError);
                    }
                }
                if (errors != null) throw new AggregateException(errors);
                throw;
            }
            finally { _growing = false; }
        }

        private void DestroyInstance(T value)
        {
            if (value == null) return;
            ++_callbackDepth;
            try
            {
                if (_onDestroy != null) _onDestroy(value);
                else if (value is IDisposable disposable) disposable.Dispose();
            }
            finally { --_callbackDepth; }
        }

        private void ThrowIfUnavailable()
        {
            if (_disposed) throw new ObjectDisposedException(GetType().Name);
            if (_growing) throw new InvalidOperationException("Cannot acquire while the pool factory is expanding storage.");
        }

        /// <summary>Invalidates all leases and destroys both idle and borrowed objects.</summary>
        public void Dispose()
        {
            if (_disposed) return;
            if (_callbackDepth != 0 || _growing)
                throw new InvalidOperationException("Cannot dispose a pool from one of its callbacks.");
            _disposed = true;
            Entry[] entries = _entries;
            _entries = Array.Empty<Entry>();
            _available.Clear();
            _countActive = 0;
            List<Exception> errors = null;
            foreach (Entry entry in entries)
            {
                try { DestroyInstance(entry.Value); }
                catch (Exception error)
                {
                    if (errors == null) errors = new List<Exception>();
                    errors.Add(error);
                }
            }
            if (errors != null) throw new AggregateException(errors);
        }
    }
}

