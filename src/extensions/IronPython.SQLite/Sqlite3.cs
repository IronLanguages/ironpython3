// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace IronPython.SQLite
{
    /// <summary>
    /// Binding to the native SQLite library: the one that comes with the operating system,
    /// or the one given by the IRONPYTHON_SQLITE3_LIBRARY environment variable.
    /// </summary>
    /// <remarks>
    /// The functions are looked up at run time rather than declared with DllImport,
    /// because the name of the library differs from one platform to another
    /// (libsqlite3.dylib, libsqlite3.so.0, sqlite3.dll, winsqlite3.dll...)
    /// and .NET Framework cannot be told where to find it.
    /// Strings are passed to and from SQLite as UTF-8.
    /// </remarks>
    internal static unsafe class Sqlite3
    {
        #region Constants

        public const int SQLITE_OK = 0;
        public const int SQLITE_ERROR = 1;
        public const int SQLITE_INTERNAL = 2;
        public const int SQLITE_PERM = 3;
        public const int SQLITE_ABORT = 4;
        public const int SQLITE_BUSY = 5;
        public const int SQLITE_LOCKED = 6;
        public const int SQLITE_NOMEM = 7;
        public const int SQLITE_READONLY = 8;
        public const int SQLITE_INTERRUPT = 9;
        public const int SQLITE_IOERR = 10;
        public const int SQLITE_CORRUPT = 11;
        public const int SQLITE_NOTFOUND = 12;
        public const int SQLITE_FULL = 13;
        public const int SQLITE_CANTOPEN = 14;
        public const int SQLITE_PROTOCOL = 15;
        public const int SQLITE_EMPTY = 16;
        public const int SQLITE_SCHEMA = 17;
        public const int SQLITE_TOOBIG = 18;
        public const int SQLITE_CONSTRAINT = 19;
        public const int SQLITE_MISMATCH = 20;
        public const int SQLITE_MISUSE = 21;
        public const int SQLITE_NOLFS = 22;
        public const int SQLITE_AUTH = 23;
        public const int SQLITE_FORMAT = 24;
        public const int SQLITE_RANGE = 25;
        public const int SQLITE_NOTADB = 26;
        public const int SQLITE_ROW = 100;
        public const int SQLITE_DONE = 101;

        public const int SQLITE_INTEGER = 1;
        public const int SQLITE_FLOAT = 2;
        public const int SQLITE_TEXT = 3;
        public const int SQLITE_BLOB = 4;
        public const int SQLITE_NULL = 5;

        public const int SQLITE_UTF8 = 1;

        private const int SQLITE_OPEN_READWRITE = 0x00000002;
        private const int SQLITE_OPEN_CREATE = 0x00000004;
        private const int SQLITE_OPEN_URI = 0x00000040;
        private const int SQLITE_OPEN_FULLMUTEX = 0x00010000;

        private static readonly IntPtr SQLITE_TRANSIENT = new IntPtr(-1);

        #endregion

        #region Handles

        /// <summary>A database connection.</summary>
        /// <remarks>
        /// Every native call holds a reference on the handle (see <see cref="Lease"/>), so closing the connection
        /// on another thread waits for the calls in progress, and each statement holds a reference on its connection,
        /// so the connection is closed only once all its statements are finalized.
        ///
        /// SQLite is never called on the finalizer thread for a connection that is still open:
        /// even with SQLITE_OPEN_FULLMUTEX, a call there would change the error code of the connection
        /// between a failed call on the owning thread and the reading of its error.
        /// So the statements that are collected are finalized by the connection, the next time it prepares one, or when it is closed.
        ///
        /// The callbacks are referenced from here, a managed object, and SQLite only gets weak handles to them,
        /// so that a callback that references its connection does not keep it alive.
        /// SQLite only calls them while a statement of the connection is prepared, stepped or finalized,
        /// when the connection is reachable, or while the connection is released, when the handles still track it.
        /// </remarks>
        internal sealed class sqlite3 : SafeHandle
        {
            private readonly object sync = new object();
            private List<IntPtr> collectedStatements;

            private readonly HashSet<object> callbacks = new HashSet<object>(); // FunctionData and CollationData, compared by reference
            private readonly Dictionary<long, object> aggregates = new Dictionary<long, object>();
            private long lastAggregate;

            internal dxProgress progress;
            internal dxAuthorizer authorizer;
            internal dxTrace trace;

            /// <summary>The user data of the hooks.</summary>
            internal GCHandle self;

            /// <summary>An exception raised by a callback, to raise once SQLite returns.</summary>
            internal Exception callbackException;

            /// <summary>Whether the connection is finalizing statements that were collected (or is closed): aggregates are then only released.</summary>
            internal bool InCleanup => IsClosed || finalizingCollected;
            private bool finalizingCollected;

            internal sqlite3(IntPtr handle) : base(IntPtr.Zero, ownsHandle: true)
            {
                SetHandle(handle);
                self = GCHandle.Alloc(this, GCHandleType.WeakTrackResurrection);
            }

            public override bool IsInvalid => handle == IntPtr.Zero;

            protected override bool ReleaseHandle()
            {
                lock(sync)
                {
                    // every statement is finalized or queued, so this closes the connection at once
                    // (it calls the destructors of the functions and collations)
                    FinalizeCollectedStatements();
                    Native.close_v2(handle);
                }
                self.Free();
                return true;
            }

            /// <summary>Called when a statement of this connection is collected.</summary>
            internal void StatementCollected(IntPtr stmt)
            {
                lock(sync)
                {
                    if(IsClosed)
                        Native.finalize(stmt); // the connection is no longer used
                    else
                        (collectedStatements ??= new List<IntPtr>()).Add(stmt);
                }
            }

            /// <summary>Finalizes the statements that have been collected, on the thread that uses the connection.</summary>
            internal void FinalizeCollectedStatements()
            {
                lock(sync)
                {
                    if(collectedStatements == null)
                        return;
                    finalizingCollected = true;
                    try
                    {
                        foreach(IntPtr stmt in collectedStatements)
                            Native.finalize(stmt);
                    }
                    finally
                    {
                        finalizingCollected = false;
                        collectedStatements = null;
                    }
                }
            }

            internal void AddCallback(object data)
            {
                lock(sync)
                    callbacks.Add(data);
            }

            internal void RemoveCallback(object data)
            {
                lock(sync)
                    callbacks.Remove(data);
            }

            internal object GetAggregate(long id)
            {
                lock(sync)
                    return aggregates.TryGetValue(id, out object state) ? state : null;
            }

            internal long AddAggregate(object state)
            {
                lock(sync)
                {
                    aggregates[++lastAggregate] = state;
                    return lastAggregate;
                }
            }

            internal void RemoveAggregate(long id)
            {
                lock(sync)
                    aggregates.Remove(id);
            }
        }

        /// <summary>A prepared statement, finalized when it is collected.</summary>
        internal sealed class sqlite3_stmt : SafeHandle
        {
            internal readonly sqlite3 db;
            private bool finalizeNow;
            private int finalizeResult;

            /// <remarks>
            /// The statement holds a reference on its connection until it is finalized or queued for finalization;
            /// the connection finalizes the queued statements, under the same lock, before it closes.
            /// So sqlite3_close_v2 never leaves a zombie connection behind.
            /// </remarks>
            internal sqlite3_stmt(sqlite3 db, IntPtr handle) : base(IntPtr.Zero, ownsHandle: true)
            {
                bool added = false;
                try
                {
                    db.DangerousAddRef(ref added);
                }
                finally
                {
                    if(!added)
                        Native.finalize(handle); // the connection has just been closed
                }
                this.db = db;
                SetHandle(handle);
            }

            public override bool IsInvalid => handle == IntPtr.Zero;

            /// <summary>Finalizes the statement, once the calls in progress on other threads are done.</summary>
            internal int FinalizeNow()
            {
                finalizeNow = true;
                Dispose();
                return finalizeResult;
            }

            protected override bool ReleaseHandle()
            {
                if(finalizeNow)
                    finalizeResult = Native.finalize(handle);
                else
                    db.StatementCollected(handle);
                db.DangerousRelease();
                return true;
            }
        }

        internal readonly struct sqlite3_context
        {
            internal readonly IntPtr handle;
            internal sqlite3_context(IntPtr handle) { this.handle = handle; }
        }

        internal readonly struct sqlite3_value
        {
            internal readonly IntPtr handle;
            internal sqlite3_value(IntPtr handle) { this.handle = handle; }
        }

        /// <summary>
        /// Holds a reference on a handle during a native call, so that it is not released meanwhile,
        /// by another thread or by a finalizer. A null handle gives a null pointer.
        /// </summary>
        /// <remarks>
        /// Only used as <c>using var l = new Lease(handle);</c>: a copy would release the reference twice,
        /// and being a ref struct, it cannot be boxed, captured or stored in a field.
        /// </remarks>
        private readonly ref struct Lease
        {
            private readonly SafeHandle safeHandle;
            public readonly IntPtr Handle;

            public Lease(SafeHandle safeHandle)
            {
                this.safeHandle = null;
                Handle = IntPtr.Zero;
                if(safeHandle == null)
                    return;

                bool added = false;
                safeHandle.DangerousAddRef(ref added); // throws ObjectDisposedException if the handle is closed
                this.safeHandle = safeHandle;
                Handle = safeHandle.DangerousGetHandle();
            }

            public void Dispose() => safeHandle?.DangerousRelease();
        }

        #endregion

        #region Library and connections

        /// <summary>
        /// Loads the native library, if not already done.
        /// Returns null on success, else a message saying why it could not be loaded.
        /// </summary>
        public static string TryLoad()
        {
            try
            {
                Native.EnsureLoaded();
                return null;
            }
            catch(TypeInitializationException e)
            {
                return e.InnerException?.Message ?? e.Message;
            }
        }

        public static string sqlite3_libversion() => FromUtf8(Native.libversion());

        /// <summary>The name or path of the native library that was loaded.</summary>
        public static string LibraryName => Native.LibraryName;

        public static int sqlite3_open(string filename, out sqlite3 db, bool uri = false)
        {
            int flags = SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE | SQLITE_OPEN_FULLMUTEX;
            if(uri)
                flags |= SQLITE_OPEN_URI;

            byte[] name = ToUtf8z(filename);
            IntPtr handle;
            int rc;
            fixed(byte* p = name)
                rc = Native.open_v2(p, out handle, flags, IntPtr.Zero);

            // even on failure, SQLite usually allocates a handle that holds the error message
            db = handle == IntPtr.Zero ? null : new sqlite3(handle);
            return rc;
        }

        /// <summary>Closes the connection, once its statements are finalized and the calls in progress are done.</summary>
        public static void sqlite3_close(sqlite3 db) => db?.Dispose();

        public static int sqlite3_errcode(sqlite3 db)
        {
            using var l = new Lease(db);
            return Native.errcode(l.Handle);
        }

        public static string sqlite3_errmsg(sqlite3 db)
        {
            using var l = new Lease(db);
            return FromUtf8(Native.errmsg(l.Handle));
        }

        public static int sqlite3_busy_timeout(sqlite3 db, int ms)
        {
            using var l = new Lease(db);
            return Native.busy_timeout(l.Handle, ms);
        }

        public static int sqlite3_total_changes(sqlite3 db)
        {
            using var l = new Lease(db);
            return Native.total_changes(l.Handle);
        }

        public static int sqlite3_changes(sqlite3 db)
        {
            using var l = new Lease(db);
            return Native.changes(l.Handle);
        }

        public static long sqlite3_last_insert_rowid(sqlite3 db)
        {
            using var l = new Lease(db);
            return Native.last_insert_rowid(l.Handle);
        }

        public static int sqlite3_get_autocommit(sqlite3 db)
        {
            using var l = new Lease(db);
            return Native.get_autocommit(l.Handle);
        }

        /// <summary>Interrupts the query in progress, usually from another thread; a closed connection is ignored.</summary>
        public static void sqlite3_interrupt(sqlite3 db)
        {
            // the lease keeps the connection open during the call, without waiting for the query
            bool added = false;
            try
            {
                db?.DangerousAddRef(ref added);
            }
            catch(ObjectDisposedException)
            {
                return;
            }
            try
            {
                if(added)
                    Native.interrupt(db.DangerousGetHandle());
            }
            finally
            {
                if(added)
                    db.DangerousRelease();
            }
        }

        /// <summary>Whether a NUL-terminated UTF-8 script, from the given offset, ends with a complete statement.</summary>
        public static int sqlite3_complete(byte[] sql, int offset)
        {
            fixed(byte* p = sql)
                return Native.complete(p + offset);
        }

        #endregion

        #region Statements

        public static int sqlite3_prepare(sqlite3 db, string sql, ref sqlite3_stmt stmt, ref string tail)
        {
            byte[] bytes = ToUtf8z(sql);
            int rc = sqlite3_prepare(db, bytes, 0, ref stmt, out int tailOffset);
            tail = utf8.GetString(bytes, tailOffset, bytes.Length - 1 - tailOffset);
            return rc;
        }

        /// <summary>
        /// Prepares the first statement of a NUL-terminated UTF-8 script, starting at the given offset.
        /// </summary>
        public static int sqlite3_prepare(sqlite3 db, byte[] sql, int offset, ref sqlite3_stmt stmt, out int tailOffset)
        {
            using var l = new Lease(db);
            db?.FinalizeCollectedStatements();

            IntPtr handle, tail;
            int rc;
            fixed(byte* p = sql)
            {
                rc = Native.prepare_v2(l.Handle, p + offset, sql.Length - offset, out handle, out tail);
                tailOffset = tail == IntPtr.Zero ? sql.Length - 1 : (int)((byte*)tail - p);
            }

            // SQLite returns no statement for an empty statement, e.g. only a comment
            stmt = handle == IntPtr.Zero ? null : new sqlite3_stmt(db, handle);
            return rc;
        }

        public static int sqlite3_finalize(sqlite3_stmt stmt)
            => stmt == null || stmt.IsClosed ? SQLITE_OK : stmt.FinalizeNow();

        /// <summary>
        /// Steps the statement. An exception that a callback raised meanwhile is returned in <paramref name="callbackException"/>;
        /// it is kept per connection, and nested steps (a callback that runs a query) do not lose it.
        /// </summary>
        public static int sqlite3_step(sqlite3_stmt stmt, out Exception callbackException)
        {
            if(stmt == null)
            {
                callbackException = null;
                return SQLITE_MISUSE;
            }

            using var l = new Lease(stmt);
            Exception outer = stmt.db.callbackException;
            stmt.db.callbackException = null;
            try
            {
                return Native.step(l.Handle);
            }
            finally
            {
                callbackException = stmt.db.callbackException;
                stmt.db.callbackException = outer;
            }
        }

        public static int sqlite3_reset(sqlite3_stmt stmt)
        {
            using var l = new Lease(stmt);
            return Native.reset(l.Handle);
        }

        public static int sqlite3_clear_bindings(sqlite3_stmt stmt)
        {
            using var l = new Lease(stmt);
            return Native.clear_bindings(l.Handle);
        }

        public static int sqlite3_bind_parameter_count(sqlite3_stmt stmt)
        {
            using var l = new Lease(stmt);
            return Native.bind_parameter_count(l.Handle);
        }

        public static string sqlite3_bind_parameter_name(sqlite3_stmt stmt, int index)
        {
            using var l = new Lease(stmt);
            return FromUtf8(Native.bind_parameter_name(l.Handle, index));
        }

        public static int sqlite3_bind_null(sqlite3_stmt stmt, int index)
        {
            using var l = new Lease(stmt);
            return Native.bind_null(l.Handle, index);
        }

        public static int sqlite3_bind_int64(sqlite3_stmt stmt, int index, long value)
        {
            using var l = new Lease(stmt);
            return Native.bind_int64(l.Handle, index, value);
        }

        public static int sqlite3_bind_double(sqlite3_stmt stmt, int index, double value)
        {
            using var l = new Lease(stmt);
            return Native.bind_double(l.Handle, index, value);
        }

        public static int sqlite3_bind_text(sqlite3_stmt stmt, int index, string value)
        {
            byte[] bytes = ToUtf8z(value); // never empty, so that the pointer is never NULL
            using var l = new Lease(stmt);
            fixed(byte* p = bytes)
                return Native.bind_text(l.Handle, index, p, bytes.Length - 1, SQLITE_TRANSIENT);
        }

        public static int sqlite3_bind_blob(sqlite3_stmt stmt, int index, ReadOnlySpan<byte> value)
        {
            using var l = new Lease(stmt);

            // a NULL pointer would bind NULL rather than an empty blob
            if(value.Length == 0)
                return Native.bind_zeroblob(l.Handle, index, 0);

            fixed(byte* p = value)
                return Native.bind_blob(l.Handle, index, p, value.Length, SQLITE_TRANSIENT);
        }

        public static int sqlite3_column_count(sqlite3_stmt stmt)
        {
            using var l = new Lease(stmt);
            return Native.column_count(l.Handle);
        }

        public static int sqlite3_data_count(sqlite3_stmt stmt)
        {
            using var l = new Lease(stmt);
            return Native.data_count(l.Handle);
        }

        public static string sqlite3_column_name(sqlite3_stmt stmt, int index)
        {
            using var l = new Lease(stmt);
            return FromUtf8(Native.column_name(l.Handle, index));
        }

        public static string sqlite3_column_decltype(sqlite3_stmt stmt, int index)
        {
            using var l = new Lease(stmt);
            return FromUtf8(Native.column_decltype(l.Handle, index));
        }

        public static int sqlite3_column_type(sqlite3_stmt stmt, int index)
        {
            using var l = new Lease(stmt);
            return Native.column_type(l.Handle, index);
        }

        public static long sqlite3_column_int64(sqlite3_stmt stmt, int index)
        {
            using var l = new Lease(stmt);
            return Native.column_int64(l.Handle, index);
        }

        public static double sqlite3_column_double(sqlite3_stmt stmt, int index)
        {
            using var l = new Lease(stmt);
            return Native.column_double(l.Handle, index);
        }

        public static string sqlite3_column_text(sqlite3_stmt stmt, int index)
        {
            using var l = new Lease(stmt);
            // the pointer has to be fetched before the length, see https://sqlite.org/c3ref/column_blob.html
            IntPtr p = Native.column_text(l.Handle, index);
            return p == IntPtr.Zero ? null : utf8.GetString((byte*)p, Native.column_bytes(l.Handle, index));
        }

        /// <summary>The value as bytes (UTF-8 for text), or null for NULL and empty values.</summary>
        public static byte[] sqlite3_column_blob(sqlite3_stmt stmt, int index)
        {
            using var l = new Lease(stmt);
            IntPtr p = Native.column_blob(l.Handle, index);
            return p == IntPtr.Zero ? null : ToArray(p, Native.column_bytes(l.Handle, index));
        }

        #endregion

        #region User-defined functions

        public delegate void dxFunc(sqlite3_context ctx, int argc, sqlite3_value[] argv);
        public delegate void dxFinal(sqlite3_context ctx);
        public delegate int dxCompare(string a, string b);
        public delegate int dxProgress();
        public delegate int dxAuthorizer(int action, string arg1, string arg2, string dbName, string triggerName);
        public delegate void dxTrace(string sql);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void xFunc(IntPtr ctx, int argc, IntPtr argv);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void xFinal(IntPtr ctx);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void xDestroy(IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int xCompare(IntPtr data, int lenA, IntPtr a, int lenB, IntPtr b);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int xProgress(IntPtr data);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate int xAuthorizer(IntPtr data, int action, IntPtr arg1, IntPtr arg2, IntPtr dbName, IntPtr triggerName);
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate void xTrace(IntPtr data, IntPtr sql);

        /// <summary>The user data of a function or an aggregate, referenced by its connection, given to SQLite as a weak handle.</summary>
        private sealed class FunctionData
        {
            public sqlite3 Connection;
            public object UserData;
            public dxFunc Func, Step;
            public dxFinal Final;
        }

        /// <summary>The user data of a collation, referenced by its connection, given to SQLite as a weak handle.</summary>
        private sealed class CollationData
        {
            public sqlite3 Connection;
            public dxCompare Compare;
        }

        // the native callbacks dispatch to the managed delegate stored in the callback's user data (a GCHandle);
        // they are kept in static fields so that they are never collected
        private static readonly xFunc funcCallback = OnFunc;
        private static readonly xFunc stepCallback = OnStep;
        private static readonly xFinal finalCallback = OnFinal;
        private static readonly xDestroy destroyCallback = OnDestroy;
        private static readonly xCompare compareCallback = OnCompare;
        private static readonly xProgress progressCallback = OnProgress;
        private static readonly xAuthorizer authorizerCallback = OnAuthorizer;
        private static readonly xTrace traceCallback = OnTrace;

        private static readonly IntPtr funcPtr = Marshal.GetFunctionPointerForDelegate(funcCallback);
        private static readonly IntPtr stepPtr = Marshal.GetFunctionPointerForDelegate(stepCallback);
        private static readonly IntPtr finalPtr = Marshal.GetFunctionPointerForDelegate(finalCallback);
        private static readonly IntPtr destroyPtr = Marshal.GetFunctionPointerForDelegate(destroyCallback);
        private static readonly IntPtr comparePtr = Marshal.GetFunctionPointerForDelegate(compareCallback);
        private static readonly IntPtr progressPtr = Marshal.GetFunctionPointerForDelegate(progressCallback);
        private static readonly IntPtr authorizerPtr = Marshal.GetFunctionPointerForDelegate(authorizerCallback);
        private static readonly IntPtr tracePtr = Marshal.GetFunctionPointerForDelegate(traceCallback);

        /// <summary>A weak handle that still gives its target while the target is finalized.</summary>
        private static IntPtr WeakHandle(object target) => GCHandle.ToIntPtr(GCHandle.Alloc(target, GCHandleType.WeakTrackResurrection));

        private static object Target(IntPtr handle) => handle == IntPtr.Zero ? null : GCHandle.FromIntPtr(handle).Target;

        /// <summary>
        /// Registers a scalar function (<paramref name="func"/>) or an aggregate (<paramref name="step"/> and <paramref name="final"/>).
        /// The callbacks must not throw.
        /// </summary>
        public static int sqlite3_create_function(sqlite3 db, string name, int nArg, object userData, dxFunc func, dxFunc step, dxFinal final)
        {
            var data = new FunctionData { Connection = db, UserData = userData, Func = func, Step = step, Final = final };
            using var l = new Lease(db);
            db.AddCallback(data);

            // SQLite calls xDestroy when the function is replaced, deleted or the connection closed,
            // and also when the registration fails
            fixed(byte* p = ToUtf8z(name))
                return Native.create_function_v2(l.Handle, p, nArg, SQLITE_UTF8, WeakHandle(data),
                    func != null ? funcPtr : IntPtr.Zero,
                    step != null ? stepPtr : IntPtr.Zero,
                    final != null ? finalPtr : IntPtr.Zero,
                    destroyPtr);
        }

        private static FunctionData GetFunctionData(IntPtr ctx) => (FunctionData)Target(Native.user_data(ctx));

        public static object sqlite3_user_data(sqlite3_context ctx) => GetFunctionData(ctx.handle)?.UserData;

        /// <summary>Records an exception of a callback, which the step of the statement will raise.</summary>
        public static void SetCallbackException(sqlite3_context ctx, Exception e)
        {
            FunctionData data = GetFunctionData(ctx.handle);
            if(data != null)
                data.Connection.callbackException = e;
        }

        /// <summary>The object stored for the current aggregate group, or null.</summary>
        public static object GetAggregateState(sqlite3_context ctx)
        {
            long* slot = (long*)Native.aggregate_context(ctx.handle, 0);
            return slot == null || *slot == 0 ? null : GetFunctionData(ctx.handle)?.Connection.GetAggregate(*slot);
        }

        /// <summary>Stores an object for the current aggregate group, released after the final callback.</summary>
        /// <remarks>The connection keeps it, rather than a strong GCHandle, so that it does not keep the connection alive.</remarks>
        public static bool SetAggregateState(sqlite3_context ctx, object state)
        {
            FunctionData data = GetFunctionData(ctx.handle);
            long* slot = (long*)Native.aggregate_context(ctx.handle, sizeof(long));
            if(data == null || slot == null)
                return false;

            if(*slot != 0)
                data.Connection.RemoveAggregate(*slot);
            *slot = data.Connection.AddAggregate(state);
            return true;
        }

        private static sqlite3_value[] GetValues(int argc, IntPtr argv)
        {
            var values = new sqlite3_value[argc];
            for(int i = 0; i < argc; i++)
                values[i] = new sqlite3_value(((IntPtr*)argv)[i]);
            return values;
        }

        // A dead weak handle while SQLite runs a callback would break the invariant described in the remarks of sqlite3:
        // the callbacks then fail (an error, a denied access, an aborted query) rather than give a wrong result.

        private static void OnFunc(IntPtr ctx, int argc, IntPtr argv)
        {
            try { GetFunctionData(ctx).Func(new sqlite3_context(ctx), argc, GetValues(argc, argv)); }
            catch(Exception) { ResultError(ctx, "user-defined function raised exception"); }
        }

        private static void OnStep(IntPtr ctx, int argc, IntPtr argv)
        {
            try { GetFunctionData(ctx).Step(new sqlite3_context(ctx), argc, GetValues(argc, argv)); }
            catch(Exception) { ResultError(ctx, "user-defined aggregate's 'step' method raised error"); }
        }

        private static void OnFinal(IntPtr ctx)
        {
            FunctionData data = GetFunctionData(ctx);
            try
            {
                // SQLite also calls it for an aggregate whose query was aborted, when its statement is reset or finalized;
                // for a statement that was collected, or once the connection is closed (e.g. on the finalizer thread),
                // the state of the aggregate is only released, and no Python code is run
                if(data == null)
                    ResultError(ctx, "user-defined aggregate is no longer registered"); // see the remarks of sqlite3
                else if(!data.Connection.InCleanup)
                    data.Final(new sqlite3_context(ctx));
            }
            catch(Exception)
            {
                ResultError(ctx, "user-defined aggregate's 'finalize' method raised error");
            }
            finally
            {
                long* slot = (long*)Native.aggregate_context(ctx, 0);
                if(slot != null && *slot != 0)
                {
                    data?.Connection.RemoveAggregate(*slot);
                    *slot = 0;
                }
            }
        }

        private static void OnDestroy(IntPtr data)
        {
            if(data == IntPtr.Zero)
                return;

            GCHandle handle = GCHandle.FromIntPtr(data);
            switch(handle.Target)
            {
                case FunctionData f: f.Connection.RemoveCallback(f); break;
                case CollationData c: c.Connection.RemoveCallback(c); break;
            }
            handle.Free();
        }

        private static void ResultError(IntPtr ctx, string message)
        {
            fixed(byte* p = ToUtf8z(message))
                Native.result_error(ctx, p, -1);
        }

        #endregion

        #region Collations and hooks

        public static int sqlite3_create_collation(sqlite3 db, string name, dxCompare compare)
        {
            CollationData data = compare == null ? null : new CollationData { Connection = db, Compare = compare };
            IntPtr handle = data == null ? IntPtr.Zero : WeakHandle(data);
            using var l = new Lease(db);
            if(data != null)
                db.AddCallback(data);

            fixed(byte* p = ToUtf8z(name))
            {
                int rc = Native.create_collation_v2(l.Handle, p, SQLITE_UTF8, handle,
                    data == null ? IntPtr.Zero : comparePtr,
                    data == null ? IntPtr.Zero : destroyPtr);
                // unlike for functions, SQLite does not call xDestroy when the registration fails
                if(rc != SQLITE_OK && data != null)
                    OnDestroy(handle);
                return rc;
            }
        }

        private static int OnCompare(IntPtr data, int lenA, IntPtr a, int lenB, IntPtr b)
        {
            // a collation cannot report an error: like CPython, a failing one compares equal
            try { return ((CollationData)Target(data)).Compare(utf8.GetString((byte*)a, lenA), utf8.GetString((byte*)b, lenB)); }
            catch(Exception) { return 0; }
        }

        // the hooks get the connection, through a weak handle, and call the delegate it references

        public static void sqlite3_progress_handler(sqlite3 db, int n, dxProgress handler)
        {
            using var l = new Lease(db);
            db.progress = handler;
            Native.progress_handler(l.Handle, n, handler == null ? IntPtr.Zero : progressPtr, handler == null ? IntPtr.Zero : GCHandle.ToIntPtr(db.self));
        }

        private static int OnProgress(IntPtr data)
        {
            try { return ((sqlite3)Target(data)).progress(); }
            catch(Exception) { return 1; } // abort the query
        }

        public static int sqlite3_set_authorizer(sqlite3 db, dxAuthorizer authorizer)
        {
            using var l = new Lease(db);
            db.authorizer = authorizer;
            return Native.set_authorizer(l.Handle, authorizer == null ? IntPtr.Zero : authorizerPtr, authorizer == null ? IntPtr.Zero : GCHandle.ToIntPtr(db.self));
        }

        private static int OnAuthorizer(IntPtr data, int action, IntPtr arg1, IntPtr arg2, IntPtr dbName, IntPtr triggerName)
        {
            const int SQLITE_DENY = 1;
            try
            {
                return ((sqlite3)Target(data)).authorizer(action, FromUtf8(arg1), FromUtf8(arg2), FromUtf8(dbName), FromUtf8(triggerName));
            }
            catch(Exception) { return SQLITE_DENY; }
        }

        public static bool HasTrace => Native.trace != null;

        public static void sqlite3_trace(sqlite3 db, dxTrace trace)
        {
            using var l = new Lease(db);
            db.trace = trace;
            Native.trace(l.Handle, trace == null ? IntPtr.Zero : tracePtr, trace == null ? IntPtr.Zero : GCHandle.ToIntPtr(db.self));
        }

        private static void OnTrace(IntPtr data, IntPtr sql)
        {
            try { ((sqlite3)Target(data)).trace(FromUtf8(sql)); }
            catch(Exception) { }
        }

        #endregion

        #region Results and values

        public static void sqlite3_result_null(sqlite3_context ctx) => Native.result_null(ctx.handle);

        public static void sqlite3_result_int64(sqlite3_context ctx, long value) => Native.result_int64(ctx.handle, value);

        public static void sqlite3_result_double(sqlite3_context ctx, double value) => Native.result_double(ctx.handle, value);

        public static void sqlite3_result_text(sqlite3_context ctx, string value)
        {
            byte[] bytes = ToUtf8z(value);
            fixed(byte* p = bytes)
                Native.result_text(ctx.handle, p, bytes.Length - 1, SQLITE_TRANSIENT);
        }

        public static void sqlite3_result_blob(sqlite3_context ctx, ReadOnlySpan<byte> value)
        {
            if(value.Length == 0)
            {
                Native.result_zeroblob(ctx.handle, 0);
                return;
            }

            fixed(byte* p = value)
                Native.result_blob(ctx.handle, p, value.Length, SQLITE_TRANSIENT);
        }

        public static void sqlite3_result_error(sqlite3_context ctx, string message) => ResultError(ctx.handle, message);

        public static int sqlite3_value_type(sqlite3_value value) => Native.value_type(value.handle);

        public static long sqlite3_value_int64(sqlite3_value value) => Native.value_int64(value.handle);

        public static double sqlite3_value_double(sqlite3_value value) => Native.value_double(value.handle);

        public static string sqlite3_value_text(sqlite3_value value)
        {
            IntPtr p = Native.value_text(value.handle);
            return p == IntPtr.Zero ? null : utf8.GetString((byte*)p, Native.value_bytes(value.handle));
        }

        public static byte[] sqlite3_value_blob(sqlite3_value value)
        {
            IntPtr p = Native.value_blob(value.handle);
            return p == IntPtr.Zero ? Array.Empty<byte>() : ToArray(p, Native.value_bytes(value.handle));
        }

        #endregion

        #region Marshalling

        private static readonly UTF8Encoding utf8 = new UTF8Encoding(false);

        /// <summary>The UTF-8 encoding of the string, followed by a NUL byte.</summary>
        internal static byte[] ToUtf8z(string s)
        {
            int n = utf8.GetByteCount(s);
            byte[] bytes = new byte[n + 1];
            utf8.GetBytes(s, 0, s.Length, bytes, 0);
            return bytes;
        }

        private static string FromUtf8(IntPtr p)
        {
            if(p == IntPtr.Zero)
                return null;

            byte* s = (byte*)p;
            int n = 0;
            while(s[n] != 0)
                n++;
            return utf8.GetString(s, n);
        }

        private static byte[] ToArray(IntPtr p, int length)
        {
            byte[] bytes = new byte[length];
            Marshal.Copy(p, bytes, 0, length);
            return bytes;
        }

        #endregion

        #region Native functions

        private static class Native
        {
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr d_ptr();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_int();
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_open(byte* filename, out IntPtr db, int flags, IntPtr vfs);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_int_h(IntPtr h);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void d_void_h(IntPtr h);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate long d_long_h(IntPtr h);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr d_ptr_h(IntPtr h);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_int_h_int(IntPtr h, int i);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_int_h_int_int(IntPtr h, int i, int n);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate long d_long_h_int(IntPtr h, int i);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate double d_double_h(IntPtr h);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate double d_double_h_int(IntPtr h, int i);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr d_ptr_h_int(IntPtr h, int i);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_int_h_int_long(IntPtr h, int i, long v);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_int_h_int_double(IntPtr h, int i, double v);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_bind_bytes(IntPtr h, int i, byte* p, int n, IntPtr destructor);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_int_bytes(byte* p);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_prepare(IntPtr db, byte* sql, int n, out IntPtr stmt, out IntPtr tail);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_create_function(IntPtr db, byte* name, int nArg, int textRep, IntPtr data, IntPtr func, IntPtr step, IntPtr final, IntPtr destroy);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_create_collation(IntPtr db, byte* name, int textRep, IntPtr data, IntPtr compare, IntPtr destroy);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void d_progress(IntPtr db, int n, IntPtr callback, IntPtr data);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate int d_authorizer(IntPtr db, IntPtr callback, IntPtr data);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate IntPtr d_trace(IntPtr db, IntPtr callback, IntPtr data);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void d_void_h_long(IntPtr h, long v);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void d_void_h_int(IntPtr h, int v);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void d_void_h_double(IntPtr h, double v);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void d_result_bytes(IntPtr h, byte* p, int n, IntPtr destructor);
            [UnmanagedFunctionPointer(CallingConvention.Cdecl)] public delegate void d_result_error(IntPtr h, byte* p, int n);

            public static readonly string LibraryName;
            private static readonly IntPtr library = NativeLibraryLoader.Load(out LibraryName);

            public static readonly d_int initialize = Get<d_int>("sqlite3_initialize");
            public static readonly d_ptr libversion = Get<d_ptr>("sqlite3_libversion");
            public static readonly d_open open_v2 = Get<d_open>("sqlite3_open_v2");
            public static readonly d_int_h close_v2 = Get<d_int_h>("sqlite3_close_v2");
            public static readonly d_int_h errcode = Get<d_int_h>("sqlite3_errcode");
            public static readonly d_ptr_h errmsg = Get<d_ptr_h>("sqlite3_errmsg");
            public static readonly d_int_h_int busy_timeout = Get<d_int_h_int>("sqlite3_busy_timeout");
            public static readonly d_int_h total_changes = Get<d_int_h>("sqlite3_total_changes");
            public static readonly d_int_h changes = Get<d_int_h>("sqlite3_changes");
            public static readonly d_long_h last_insert_rowid = Get<d_long_h>("sqlite3_last_insert_rowid");
            public static readonly d_int_h get_autocommit = Get<d_int_h>("sqlite3_get_autocommit");
            public static readonly d_void_h interrupt = Get<d_void_h>("sqlite3_interrupt");
            public static readonly d_int_bytes complete = Get<d_int_bytes>("sqlite3_complete");

            public static readonly d_prepare prepare_v2 = Get<d_prepare>("sqlite3_prepare_v2");
            public static readonly d_int_h step = Get<d_int_h>("sqlite3_step");
            public static readonly d_int_h reset = Get<d_int_h>("sqlite3_reset");
            public static readonly d_int_h finalize = Get<d_int_h>("sqlite3_finalize");
            public static readonly d_int_h clear_bindings = Get<d_int_h>("sqlite3_clear_bindings");
            public static readonly d_int_h bind_parameter_count = Get<d_int_h>("sqlite3_bind_parameter_count");
            public static readonly d_ptr_h_int bind_parameter_name = Get<d_ptr_h_int>("sqlite3_bind_parameter_name");
            public static readonly d_int_h_int bind_null = Get<d_int_h_int>("sqlite3_bind_null");
            public static readonly d_int_h_int_long bind_int64 = Get<d_int_h_int_long>("sqlite3_bind_int64");
            public static readonly d_int_h_int_double bind_double = Get<d_int_h_int_double>("sqlite3_bind_double");
            public static readonly d_bind_bytes bind_text = Get<d_bind_bytes>("sqlite3_bind_text");
            public static readonly d_bind_bytes bind_blob = Get<d_bind_bytes>("sqlite3_bind_blob");
            public static readonly d_int_h_int_int bind_zeroblob = Get<d_int_h_int_int>("sqlite3_bind_zeroblob");

            public static readonly d_int_h column_count = Get<d_int_h>("sqlite3_column_count");
            public static readonly d_int_h data_count = Get<d_int_h>("sqlite3_data_count");
            public static readonly d_ptr_h_int column_name = Get<d_ptr_h_int>("sqlite3_column_name");
            public static readonly d_ptr_h_int column_decltype = Get<d_ptr_h_int>("sqlite3_column_decltype");
            public static readonly d_int_h_int column_type = Get<d_int_h_int>("sqlite3_column_type");
            public static readonly d_long_h_int column_int64 = Get<d_long_h_int>("sqlite3_column_int64");
            public static readonly d_double_h_int column_double = Get<d_double_h_int>("sqlite3_column_double");
            public static readonly d_ptr_h_int column_text = Get<d_ptr_h_int>("sqlite3_column_text");
            public static readonly d_ptr_h_int column_blob = Get<d_ptr_h_int>("sqlite3_column_blob");
            public static readonly d_int_h_int column_bytes = Get<d_int_h_int>("sqlite3_column_bytes");

            public static readonly d_create_function create_function_v2 = Get<d_create_function>("sqlite3_create_function_v2");
            public static readonly d_create_collation create_collation_v2 = Get<d_create_collation>("sqlite3_create_collation_v2");
            public static readonly d_progress progress_handler = Get<d_progress>("sqlite3_progress_handler");
            public static readonly d_authorizer set_authorizer = Get<d_authorizer>("sqlite3_set_authorizer");
            public static readonly d_trace trace = Get<d_trace>("sqlite3_trace", optional: true); // deprecated, may be omitted
            public static readonly d_ptr_h user_data = Get<d_ptr_h>("sqlite3_user_data");
            public static readonly d_ptr_h_int aggregate_context = Get<d_ptr_h_int>("sqlite3_aggregate_context");

            public static readonly d_void_h result_null = Get<d_void_h>("sqlite3_result_null");
            public static readonly d_void_h_long result_int64 = Get<d_void_h_long>("sqlite3_result_int64");
            public static readonly d_void_h_double result_double = Get<d_void_h_double>("sqlite3_result_double");
            public static readonly d_result_bytes result_text = Get<d_result_bytes>("sqlite3_result_text");
            public static readonly d_result_bytes result_blob = Get<d_result_bytes>("sqlite3_result_blob");
            public static readonly d_void_h_int result_zeroblob = Get<d_void_h_int>("sqlite3_result_zeroblob");
            public static readonly d_result_error result_error = Get<d_result_error>("sqlite3_result_error");

            public static readonly d_int_h value_type = Get<d_int_h>("sqlite3_value_type");
            public static readonly d_long_h value_int64 = Get<d_long_h>("sqlite3_value_int64");
            public static readonly d_double_h value_double = Get<d_double_h>("sqlite3_value_double");
            public static readonly d_ptr_h value_text = Get<d_ptr_h>("sqlite3_value_text");
            public static readonly d_ptr_h value_blob = Get<d_ptr_h>("sqlite3_value_blob");
            public static readonly d_int_h value_bytes = Get<d_int_h>("sqlite3_value_bytes");

            static Native()
            {
                // some builds of SQLite, e.g. winsqlite3.dll, are compiled with SQLITE_OMIT_AUTOINIT
                int rc = initialize();
                if(rc != SQLITE_OK)
                    throw new InvalidOperationException($"could not initialize {LibraryName} (error {rc})");
            }

            public static void EnsureLoaded() { }

            private static T Get<T>(string name, bool optional = false) where T : Delegate
            {
                IntPtr p = NativeLibraryLoader.GetExport(library, name);
                if(p == IntPtr.Zero && optional)
                    return null;
                if(p == IntPtr.Zero)
                    throw new EntryPointNotFoundException($"{LibraryName} has no function {name}: SQLite 3.7.14 or newer is required");
                return (T)Marshal.GetDelegateForFunctionPointer(p, typeof(T));
            }
        }

        #endregion
    }
}
