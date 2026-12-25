// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using System.Threading;

using IronPython.Runtime.Operations;
using IronPython.Runtime.Types;

using Microsoft.Scripting.Runtime;

namespace IronPython.Runtime {
    /// <summary>
    /// General purpose storage used for most PythonDictionarys.
    ///
    /// This dictionary storage is thread safe for multiple readers or writers.
    ///
    /// Mutations to the dictionary involves a simple locking strategy of
    /// locking on the DictionaryStorage object to ensure that only one
    /// mutation happens at a time.
    ///
    /// Reads against the dictionary happen lock free.  When the dictionary is mutated
    /// it is either adding or removing buckets in a thread-safe manner so that the readers
    /// will either see a consistent picture as if the read occured before or after the mutation.
    ///
    /// When resizing the dictionary the buckets are replaced atomically so that the reader
    /// sees the new buckets or the old buckets.  When reading the reader first reads
    /// the buckets and then calls a static helper function to do the read from the bucket
    /// array to ensure that readers are not seeing multiple bucket arrays.
    /// </summary>
    [Serializable]
    internal sealed class CommonDictionaryStorage : DictionaryStorage, ISerializable, IDeserializationCallback {
        private Table _table;
        private int _count;
        private int _version;

        private const int FREE = 0;
        private const int DUMMY = -1;

        private Func<object, int> _hashFunc;
        private Func<object, object, bool> _eqFunc;
        private Type _keyType;

        private const int InitialBucketSize = 7;
        private const int ResizeMultiplier = 3;
        private const double Load = .7;
        private const int MaxRestarts = 6;
        private const int NullHash = -1;

        // pre-created delegate instances shared by all homogeneous dictionaries for primitive types.
        private static readonly Func<object, int> _primitiveHash = PrimitiveHash, _doubleHash = DoubleHash, _intHash = IntHash, _tupleHash = TupleHash, _genericHash = GenericHash;
        private static readonly Func<object, object, bool> _intEquals = IntEquals, _doubleEquals = DoubleEquals, _stringEquals = StringEquals, _tupleEquals = TupleEquals, _genericEquals = GenericEquals, _objectEq = System.Object.ReferenceEquals;

        // marker type used to indicate we've gone megamorphic
        private static readonly Type HeterogeneousType = typeof(CommonDictionaryStorage);   // a type we can never see here.

        /// <summary>
        /// Creates a new dictionary storage with no buckets
        /// </summary>
        public CommonDictionaryStorage() { }

        /// <summary>
        /// Creates a new dictionary storage with buckets
        /// </summary>
        public CommonDictionaryStorage(int count) {
            _table = new Table((int)(count / Load + 2));
        }

        /// <summary>
        /// Creates a new dictionary getting keys/values from the
        /// items array
        /// </summary>
        public CommonDictionaryStorage(object[] items, bool isHomogeneous)
            : this(Math.Max(items.Length / 2, InitialBucketSize)) {
            // always called w/ items, and items should be even (key/value pairs)
            Debug.Assert(items.Length > 0 && (items.Length & 0x01) == 0);

            PythonType t = DynamicHelpers.GetPythonType(items[0]);

            if (!isHomogeneous) {
                for (int i = 1; i < items.Length / 2; i++) {
                    if (DynamicHelpers.GetPythonType(items[i * 2]) != t) {
                        SetHeterogeneousSites();
                        t = null;
                        break;
                    }
                }
            }

            if (t != null) {
                // homogeneous collection
                UpdateHelperFunctions(t, items[0]);
            }

            for (int i = 0; i < items.Length / 2; i++) {
                AddOne(items[i * 2], items[i * 2 + 1]);
            }
        }

        public int Version => _version;

        /// <summary>
        /// Creates a new dictionary storage with the given table
        /// and size.  Used when cloning the dictionary storage.
        /// </summary>
        private CommonDictionaryStorage(Table table, int count, Type keyType, Func<object, int> hashFunc, Func<object, object, bool> eqFunc) {
            _table = table;
            _count = count;
            _keyType = keyType;
            _hashFunc = hashFunc;
            _eqFunc = eqFunc;
        }

#if FEATURE_SERIALIZATION
        private SerializationInfo _serializationInfo;

        private CommonDictionaryStorage(SerializationInfo info, StreamingContext context) {
            // Remember the serialization info, we'll deserialize when we get the callback.  This
            // enables special types like DBNull.Value to successfully be deserialized inside of us.
            _serializationInfo = info;
        }
#endif

        public override void Add(ref DictionaryStorage storage, object key, object value)
            => Add(key, value);

        /// <summary>
        /// Adds a new item to the dictionary, replacing an existing one if it already exists.
        /// </summary>
        public void Add(object key, object value) {
            lock (this) {
                AddNoLock(key, value);
            }
        }

        public override void AddNoLock(ref DictionaryStorage storage, object key, object value)
            => AddNoLock(key, value);

        public void AddNoLock(object key, object value) {
            if (_table == null) {
                _table = new Table(InitialBucketSize);
            }

            if (key != null && key.GetType() != _keyType && _keyType != HeterogeneousType) {
                UpdateHelperFunctions(key.GetType(), key);
            }

            AddOne(key, value);
        }

        private void AddOne(object key, object value) {
            Debug.Assert(key is null || _keyType == HeterogeneousType || key.GetType() == _keyType);
            AddWorker(key, value, key is null ? NullHash : _hashFunc(key) & int.MaxValue);
        }

        private void UpdateHelperFunctions(Type t, object key) {
            Debug.Assert(_table != null);

            if (_keyType == null) {
                // first time through, get the sites for this specific type...
                if (t == typeof(int)) {
                    _hashFunc = _intHash;
                    _eqFunc = _intEquals;
                } else if (t == typeof(string)) {
                    _hashFunc = _primitiveHash;
                    _eqFunc = _stringEquals;
                } else if (t == typeof(double)) {
                    _hashFunc = _doubleHash;
                    _eqFunc = _doubleEquals;
                } else if (t == typeof(PythonTuple)) {
                    _hashFunc = _tupleHash;
                    _eqFunc = _tupleEquals;
                } else if (t == typeof(Type).GetType()) {    // this odd check checks for RuntimeType.
                    _hashFunc = _primitiveHash;
                    _eqFunc = _objectEq;
                } else {
                    // random type, but still homogeneous... get a shared site for this type.
                    PythonType pt = DynamicHelpers.GetPythonType(key);
                    var hashSite = PythonContext.GetHashSite(pt);
                    var equalSite = DefaultContext.DefaultPythonContext.GetEqualSite(pt);

                    AssignSiteDelegates(hashSite, equalSite);
                }

                _keyType = t;
            } else if (_keyType != HeterogeneousType) {
                // 2nd time through, we're adding a new type so we have mutliple types now,
                // make a new site for this storage

                SetHeterogeneousSites();

                // we need to clone the table so any lock-free readers will only see
                // the old buckets which are homogeneous
                _table = _table.Clone();
            }
            // else we have already created a new site this dictionary
        }

        private void SetHeterogeneousSites() {
            var hashSite = DefaultContext.DefaultPythonContext.MakeHashSite();
            var equalSite = DefaultContext.DefaultPythonContext.MakeEqualSite();

            AssignSiteDelegates(hashSite, equalSite);

            _keyType = HeterogeneousType;
        }

        private void AssignSiteDelegates(CallSite<Func<CallSite, object, int>> hashSite, CallSite<Func<CallSite, object, object, bool>> equalSite) {
            _hashFunc = (o) => hashSite.Target(hashSite, o);
            _eqFunc = (o1, o2) => equalSite.Target(equalSite, o1, o2);
        }

        private void EnsureSize(int newSize) {
            if (_table.Indices.Length < newSize) {
                Rebuild(newSize);
            }
        }

        /// <summary>
        /// Replaces the table by one of the given size, without the removed buckets.
        /// </summary>
        private void Rebuild(int newSize) {
            Table oldTable = _table;
            var newTable = new Table(newSize);

            for (int i = 0; i < oldTable.Used; i++) {
                if (oldTable.Buckets[i].IsRemoved) {
                    continue;
                }

                newTable.Buckets[newTable.Used++] = oldTable.Buckets[i];
                newTable.Indices[FindFree(newTable, oldTable.Buckets[i].HashCode)] = newTable.Used;
            }

            _table = newTable;
        }

        private static int FindFree(Table table, int hashCode) {
            int position = (hashCode & int.MaxValue) % table.Indices.Length;
            while (table.Indices[position] != FREE) {
                if (++position == table.Indices.Length) {
                    position = 0;
                }
            }
            return position;
        }

        public override void EnsureCapacityNoLock(int size) {
            if (_table == null) {
                _table = new Table((int)(size / Load) + 2);
            } else {
                EnsureSize((int)(size / Load) + 2);
            }
        }

        /// <summary>
        /// Looks for the key and returns the index of the bucket, or -1 if it wasn't found. The
        /// position is where its index is, or can be added, in the indices.
        ///
        /// As indices and buckets are not reused when they are removed, anything added to the table
        /// by the comparison of the keys is still ahead of the search.
        /// </summary>
        private static int LookupIndex(Table table, object key, int hashCode, Func<object, object, bool> eqFunc, out int position) {
            int[] indices = table.Indices;
            Bucket[] buckets = table.Buckets;
            int index = (hashCode & int.MaxValue) % indices.Length;
            for (; ; ) {
                int idx = indices[index];
                if (idx == FREE) {
                    // no entry was ever here, nothing more to probe
                    position = index;
                    return -1;
                }
                if (idx != DUMMY) {
                    ref Bucket cur = ref buckets[idx - 1];
                    object curKey = cur.Key;
                    if (object.ReferenceEquals(key, curKey) || (hashCode == cur.HashCode && curKey != Bucket.RemovedKey && eqFunc(key, curKey) && !cur.IsRemoved)) {
                        // this bucket is a key match
                        position = index;
                        return idx - 1;
                    }
                }

                // keep walking
                if (++index == indices.Length) {
                    index = 0;
                }
            }
        }

        /// <summary>
        /// Looks for the key in the current table, starting over if the comparison of the keys has
        /// caused it to be replaced. If this happens repeatedly then the table is made larger, to have
        /// room for the changes made during a whole search. Gives up if that doesn't help.
        /// </summary>
        private int LookupIndexForUpdate(object key, int hashCode, Func<object, object, bool> eqFunc, out int position) {
            for (int restarts = 0; ; restarts++) {
                Table table = _table;
                int index = LookupIndex(table, key, hashCode, eqFunc, out position);
                if (table == _table) {
                    return index;
                }

                if (restarts == MaxRestarts) {
                    Rebuild(Math.Max(InitialBucketSize, (int)(_count / Load) * 2));
                    throw PythonOps.RuntimeError("dictionary changed during key comparison");
                }
                if (restarts > 0) {
                    EnsureSize(_table.Indices.Length * 2);
                }
            }
        }

        /// <summary>
        /// Add helper which adds the given key/value with a pre-computed hash code.
        /// </summary>
        private void AddWorker(object key, object value, int hashCode) {
            int index = LookupIndexForUpdate(key, hashCode, _eqFunc, out int position);
            if (index >= 0) {
                _version++;
                _table.Buckets[index].Value = value;
                return;
            }

            if (_table.Used == _table.Buckets.Length) {
                // grow the hash table, or just drop the removed buckets if there are enough of them
                Rebuild(_table.Used == _count
                    ? (int)(_table.Indices.Length / Load) * ResizeMultiplier
                    : Math.Max(_table.Indices.Length, (int)(_count / Load) * 2));
                position = FindFree(_table, hashCode);
            }

            Table table = _table;
            _version++;
            table.Buckets[table.Used++] = new Bucket(key, value, hashCode);
            Volatile.Write(ref table.Indices[position], table.Used);
            _count++;
        }

        /// <summary>
        /// Removes an entry from the dictionary and returns true if the
        /// entry was removed or false.
        /// </summary>
        public override bool Remove(ref DictionaryStorage storage, object key)
            => Remove(key);

        public bool Remove(object key)
            => TryRemoveValue(key, out _);

        /// <summary>
        /// Removes an entry from the dictionary and returns true if the
        /// entry was removed or false.  The key will always be hashed
        /// so if it is unhashable an exception will be thrown - even
        /// if the dictionary has no buckets.
        /// </summary>
        internal bool RemoveAlwaysHash(object key) {
            lock (this) {
                return TryRemoveNoLock(key, out _);
            }
        }

        public override bool TryRemoveValue(ref DictionaryStorage storage, object key, out object value)
            => TryRemoveValue(key, out value);

        public bool TryRemoveValue(object key, out object value) {
            lock (this) {
                if (_count == 0) {
                    value = null;
                    return false;
                }

                return TryRemoveNoLock(key, out value);
            }
        }

        private void GetHash(object key, out int hc, out Func<object, object, bool> eqFunc) {
            if (key is null) {
                hc = NullHash;
                eqFunc = _genericEquals;
                return;
            }

            Func<object, int> hashFunc;
            if (_keyType == HeterogeneousType || key.GetType() == _keyType) {
                hashFunc = _hashFunc;
                eqFunc = _eqFunc;
            } else {
                hashFunc = _genericHash;
                eqFunc = _genericEquals;
            }

            hc = hashFunc(key) & int.MaxValue;
        }

        private bool TryRemoveNoLock(object key, out object value) {
            GetHash(key, out var hc, out var eqFunc);

            if (_table == null) {
                value = null;
                return false;
            }

            int index = LookupIndexForUpdate(key, hc, eqFunc, out int position);
            if (index < 0) {
                value = null;
                return false;
            }

            ref Bucket bucket = ref _table.Buckets[index];
            value = bucket.Value;
            _version++;
            _table.Indices[position] = DUMMY;
            Volatile.Write(ref bucket.Key, Bucket.RemovedKey);
            Volatile.Write(ref bucket.Value, null);
            _count--;
            return true;
        }

        /// <summary>
        /// Since <see cref="CommonDictionaryStorage"/> is always mutable, this is a no-op.
        /// </summary>
        /// <param name="storage">Ignored.</param>
        /// <returns><c>this</c></returns>
        public override DictionaryStorage AsMutable(ref DictionaryStorage storage) => this;

        /// <summary>
        /// Checks to see if the key exists in the dictionary.
        /// </summary>
        public override bool Contains(object key) {
            if (!PythonContext.IsHashable(key))
                throw PythonOps.TypeErrorForUnhashableObject(key);
            return TryGetValue(key, out _);
        }

        /// <summary>
        /// Trys to get the value associated with the given key and returns true
        /// if it's found or false if it's not present.
        /// </summary>
        public override bool TryGetValue(object key, out object value) {
            Table table = _table;
            if (_count > 0 && table != null) {
                GetHash(key, out var hc, out var eqFunc);

                int index = LookupIndex(table, key, hc, eqFunc, out _);
                if (index >= 0) {
                    ref Bucket bucket = ref table.Buckets[index];
                    value = Volatile.Read(ref bucket.Value);
                    if (!bucket.IsRemoved) {
                        return true;
                    }
                }
            }

            value = null;
            return false;
        }

        /// <summary>
        /// Returns the number of key/value pairs currently in the dictionary.
        /// </summary>
        public override int Count => _count;

        /// <summary>
        /// Clears the contents of the dictionary.
        /// </summary>
        public override void Clear(ref DictionaryStorage storage) => Clear();

        public void Clear() {
            lock (this) {
                if (_table != null) {
                    _version++;
                    _table = new Table(8);
                    _count = 0;
                }
            }
        }

        public override List<KeyValuePair<object, object>> GetItems() {
            lock (this) {
                List<KeyValuePair<object, object>> res = new List<KeyValuePair<object, object>>(_count);
                if (_count > 0) {
                    Table table = _table;
                    for (int i = 0; i < table.Used; i++) {
                        ref Bucket bucket = ref table.Buckets[i];
                        if (!bucket.IsRemoved) {
                            res.Add(new KeyValuePair<object, object>(bucket.Key, bucket.Value));
                        }
                    }
                }
                return res;
            }
        }

        public override IEnumerable<object>/*!*/ GetKeys() {
            lock (this) {
                if (_count == 0) return Array.Empty<object>();

                object[] res = new object[_count];
                int index = 0;
                Table table = _table;
                for (int i = 0; i < table.Used; i++) {
                    ref Bucket bucket = ref table.Buckets[i];
                    if (!bucket.IsRemoved) {
                        res[index++] = bucket.Key;
                    }
                }
                return res;
            }
        }

        public override bool HasNonStringAttributes() {
            lock (this) {
                if (TryGetValue(null, out _)) {
                    return true;
                }
                if (_keyType != typeof(string) && _keyType != null && _count > 0 && _keyType != typeof(Extensible<string>) && !_keyType.IsSubclassOf(typeof(Extensible<string>))) {
                    Table table = _table;
                    for (int i = 0; i < table.Used; i++) {
                        ref Bucket bucket = ref table.Buckets[i];
                        if (!bucket.IsRemoved && bucket.Key is not string && bucket.Key is not Extensible<string>) {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Clones the storage returning a new DictionaryStorage object.
        /// </summary>
        public override DictionaryStorage Clone() {
            lock (this) {
                if (_table == null) {
                    return new CommonDictionaryStorage();
                }

                return new CommonDictionaryStorage(_table.Clone(), _count, _keyType, _hashFunc, _eqFunc);
            }
        }

        public override void CopyTo(ref DictionaryStorage/*!*/ into) {
            into = CopyTo(into);
        }

        public DictionaryStorage CopyTo(DictionaryStorage into) {
            Debug.Assert(into != null);

            if (_table != null) {
                using (new OrderedLocker(this, into)) {
                    if (@into is CommonDictionaryStorage commonInto) {
                        CommonCopyTo(commonInto);
                    } else {
                        UncommonCopyTo(ref into);
                    }
                }
            }

            return into;

            void CommonCopyTo(CommonDictionaryStorage into) {
                if (into._table == null) {
                    into._table = new Table(_table.Indices.Length);
                } else {
                    int curSize = into._table.Indices.Length;
                    int newSize = (int)((_count + into._count) / Load) + 2;
                    while (curSize < newSize) {
                        curSize *= ResizeMultiplier;
                    }
                    into.EnsureSize(curSize);
                }

                if (into._keyType == null) {
                    into._hashFunc = _hashFunc;
                    into._eqFunc = _eqFunc;
                    Volatile.Write(ref into._keyType, _keyType);
                } else if (_keyType != null && into._keyType != _keyType && into._keyType != HeterogeneousType) {
                    into.SetHeterogeneousSites();
                    into._table = into._table.Clone();
                }

                Table table = into._keyType == typeof(string) ? _table : _table.Clone();
                for (int i = 0, used = table.Used; i < used; i++) {
                    Bucket bucket = table.Buckets[i];
                    if (!bucket.IsRemoved) {
                        into.AddWorker(bucket.Key, bucket.Value, bucket.HashCode);
                    }
                }
            }

            void UncommonCopyTo(ref DictionaryStorage into) {
                Table table = _keyType == typeof(string) && into is EmptyDictionaryStorage ? _table : _table.Clone();
                for (int i = 0, used = table.Used; i < used; i++) {
                    Bucket bucket = table.Buckets[i];
                    if (!bucket.IsRemoved) {
                        into.Add(ref into, bucket.Key, bucket.Value);
                    }
                }
            }
        }

        /// <summary>
        /// Used to store a single hashed key/value.
        ///
        /// Bucket is not serializable because it stores the computed hash
        /// code which could change between serialization and deserialization.
        /// </summary>
        private struct Bucket {
            public object Key;              // the key to be hashed
            public object Value;            // the value associated with the key
            public readonly int HashCode;   // the hash code of the contained key.

            public static readonly object RemovedKey = new object();

            public bool IsRemoved => object.ReferenceEquals(Key, RemovedKey);

            public Bucket(object key, object value, int hashCode) {
                HashCode = hashCode;
                Key = key;
                Value = value;
            }
        }

        /// <summary>
        /// The buckets in insertion order, with a hash table of (one-based) indices into them.
        ///
        /// These always need to match, so when any of them has to be replaced then a new table is made
        /// which replaces the old one atomically. This way lock-free readers can keep using the table
        /// they started with. For the same reason removed indices and buckets are only marked as such
        /// and not reused within a table. There are always more indices than buckets, so that a search
        /// ends at a free one.
        /// </summary>
        private sealed class Table {
            public readonly int[] Indices;
            public readonly Bucket[] Buckets;
            public int Used;

            public Table(int size) {
                size = Math.Max(size, 2);
                Indices = new int[size];
                Buckets = new Bucket[Math.Min((int)Math.Ceiling(size * Load), size - 1)];
            }

            private Table(Table table) {
                Indices = new int[table.Indices.Length];
                Array.Copy(table.Indices, Indices, Indices.Length);
                Buckets = new Bucket[table.Buckets.Length];
                Array.Copy(table.Buckets, Buckets, table.Used);
                Used = table.Used;
            }

            public Table Clone() => new Table(this);
        }

        #region Hash/Equality Delegates

        private static int PrimitiveHash(object o) => o.GetHashCode();

        private static int IntHash(object o) => (int)o;

        private static int DoubleHash(object o) => DoubleOps.__hash__((double)o);

        private static int GenericHash(object o) => PythonOps.Hash(DefaultContext.Default, o);

        private static int TupleHash(object o)
            => ((IStructuralEquatable)o).GetHashCode(DefaultContext.DefaultPythonContext.EqualityComparerNonGeneric);

        private static bool StringEquals(object o1, object o2) => (string)o1 == (string)o2;

        private static bool IntEquals(object o1, object o2) {
            Debug.Assert(o1 is int && o2 is int);
            return (int)o1 == (int)o2;
        }

        private static bool DoubleEquals(object o1, object o2) => (double)o1 == (double)o2;

        private static bool TupleEquals(object o1, object o2)
            => ((IStructuralEquatable)o1).Equals(o2, DefaultContext.DefaultPythonContext.EqualityComparerNonGeneric);

        private static bool GenericEquals(object o1, object o2) => PythonOps.EqualRetBool(o1, o2);

        #endregion

#if FEATURE_SERIALIZATION
        #region ISerializable Members

        public void GetObjectData(SerializationInfo info, StreamingContext context) {
            info.AddValue("buckets", GetItems());
        }

        void IDeserializationCallback.OnDeserialization(object sender) {
            SerializationInfo info = _serializationInfo;
            if (info is null) {
                // we've received multiple OnDeserialization callbacks, only
                // deserialize after the 1st one
                return;
            }

            _serializationInfo = null;
            _table = null;
            _count = 0;

            var buckets = (List<KeyValuePair<object, object>>)info.GetValue("buckets", typeof(List<KeyValuePair<object, object>>));
            foreach (KeyValuePair<object, object> kvp in buckets) {
                AddNoLock(kvp.Key, kvp.Value);
            }
        }

        #endregion
#endif
    }
}
