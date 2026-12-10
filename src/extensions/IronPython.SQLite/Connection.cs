// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.
//
// Copyright (c) Jeff Hardy 2010-2012.
//

using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using IronPython.Runtime;
using IronPython.Runtime.Operations;
using IronPython.Runtime.Types;
using Microsoft.Scripting;
using Microsoft.Scripting.Runtime;
using Microsoft.Scripting.Utils;

using sqlite3_stmt = IronPython.SQLite.Sqlite3.sqlite3_stmt;
using sqlite3_value = IronPython.SQLite.Sqlite3.sqlite3_value;


namespace IronPython.SQLite
{
    public static partial class PythonSQLite
    {
        /// <summary>An exception raised by a callback, to raise once SQLite returns.</summary>
        [ThreadStatic]
        internal static Exception callbackException;

        [PythonType]
        public class Connection
        {
            public bool autocommit = false;
            public int total_changes { get { return Sqlite3.sqlite3_total_changes(this.db); } }
            
            public int detect_types { get; set; }
            public bool check_same_thread { get; set; }

            private double _timeout;
            public double timeout
            {
                get { return _timeout; }
                set { _timeout = value; Sqlite3.sqlite3_busy_timeout(this.db, (int)(_timeout * 1000)); }
            }

            private string _isolation_level;
            public string isolation_level
            {
                get { return _isolation_level; }
                set { setIsolationLevel(value); }
            }

            public string begin_statement { get; private set; }

            public object row_factory { get; set; }
            public object text_factory { get; set; }

            public IDictionary collations = new PythonDictionary();

            private List<WeakReference> statements = new List<WeakReference>();
            private int created_statements = 0;

            internal Sqlite3.sqlite3 db;

            internal bool inTransaction => this.db != null && Sqlite3.sqlite3_get_autocommit(this.db) == 0;

            public bool in_transaction => inTransaction;

            internal int thread_ident = Environment.CurrentManagedThreadId;

            private static readonly Dictionary<object, object> emptyKwargs= new Dictionary<object, object>();

            public PythonType Warning = PythonSQLite.Warning;
            public PythonType Error = PythonSQLite.Error;
            public PythonType InterfaceError = PythonSQLite.InterfaceError;
            public PythonType DataError = PythonSQLite.DataError;
            public PythonType DatabaseError = PythonSQLite.DatabaseError;
            public PythonType OperationalError = PythonSQLite.OperationalError;
            public PythonType InternalError = PythonSQLite.InternalError;
            public PythonType IntegrityError = PythonSQLite.IntegrityError;
            public PythonType ProgrammingError = PythonSQLite.ProgrammingError;
            public PythonType NotSupportedError = PythonSQLite.NotSupportedError;

            private enum AllStatmentsAction
            {
                Reset, Finalize
            }

            public Connection(string database,
                double timeout=0.0,
                int detect_types=0,
                string isolation_level="",
                bool check_same_thread=true,
                object factory=null,
                int cached_statements=0,
                bool uri=false)
            {
                this.text_factory = typeof(string);

                int rc = Sqlite3.sqlite3_open(database, out this.db, uri);
                if(rc != Sqlite3.SQLITE_OK)
                    throw GetSqliteError(this.db, null);

                setIsolationLevel(isolation_level);

                this.detect_types = detect_types;
                this.timeout = timeout;
                this.check_same_thread = check_same_thread;
            }

            [Documentation("Closes the connection.")]
            public void close()
            {
                checkThread();

                doAllStatements(AllStatmentsAction.Finalize);

                if(this.db != null)
                {
                    // statements that are still open are finalized when they are collected
                    int rc = Sqlite3.sqlite3_close(this.db);
                    if(rc != Sqlite3.SQLITE_OK)
                        throw GetSqliteError(this.db, null);

                    this.db = null;
                }
            }

            internal void begin()
            {
                sqlite3_stmt statement = null;
                string tail = null;
                int rc = Sqlite3.sqlite3_prepare(this.db, this.begin_statement, ref statement, ref tail);
                if(rc != Sqlite3.SQLITE_OK)
                    throw GetSqliteError(this.db, statement);

                rc = Util.Step(statement);
                if(rc != Sqlite3.SQLITE_DONE)
                    throw GetSqliteError(this.db, statement);

                rc = Sqlite3.sqlite3_finalize(statement);
                if(rc != Sqlite3.SQLITE_OK)
                    GetSqliteError(this.db, null);
            }

            [Documentation("Commit the current transaction.")]
            public void commit()
            {
                checkThread(); checkConnection();

                if(inTransaction)
                {
                    sqlite3_stmt statement = null;
                    string tail = null;
                    int rc = Sqlite3.sqlite3_prepare(this.db, "COMMIT", ref statement, ref tail);
                    if(rc != Sqlite3.SQLITE_OK)
                        throw GetSqliteError(this.db, null);

                    rc = Util.Step(statement);
                    if(rc != Sqlite3.SQLITE_DONE)
                        throw GetSqliteError(this.db, statement);

                    rc = Sqlite3.sqlite3_finalize(statement);
                    if(rc != Sqlite3.SQLITE_OK)
                        GetSqliteError(this.db, null);
                }
            }

            [Documentation("Roll back the current transaction.")]
            public void rollback()
            {
                checkThread(); checkConnection();

                if(inTransaction)
                {
                    doAllStatements(AllStatmentsAction.Reset);

                    sqlite3_stmt statement = null;
                    string tail = null;
                    int rc = Sqlite3.sqlite3_prepare(this.db, "ROLLBACK", ref statement, ref tail);
                    if(rc != Sqlite3.SQLITE_OK)
                        throw GetSqliteError(this.db, null);

                    rc = Util.Step(statement);
                    if(rc != Sqlite3.SQLITE_DONE)
                        throw GetSqliteError(this.db, statement);

                    rc = Sqlite3.sqlite3_finalize(statement);
                    if(rc != Sqlite3.SQLITE_OK)
                        GetSqliteError(this.db, null);
                }
            }

            [Documentation("Return a cursor for the connection.")]
            public object cursor(CodeContext context, object factory=null)
            {
                checkThread(); checkConnection();

                object cursor = factory == null ? new Cursor(context, this) : PythonCalls.Call(context, factory, this);

                if(this.row_factory != null)
                    context.LanguageContext.Operations.SetMember(cursor, "row_factory", this.row_factory);

                return cursor;
            }

            [Documentation("Executes a SQL statement. Non-standard.")]
            public object execute(CodeContext context, [ParamDictionary]IDictionary<object, object> kwargs, params object[] args)
            {
                object c = cursor(context, null);
                object execute = context.LanguageContext.Operations.GetMember(c, "execute");
                return PythonCalls.CallWithKeywordArgs(context, execute, args, kwargs);
            }

            [Documentation("Repeatedly executes a SQL statement. Non-standard.")]
            public object executemany(CodeContext context, [ParamDictionary]IDictionary<object, object> kwargs, params object[] args)
            {
                object c = cursor(context, null);
                object executemany = context.LanguageContext.Operations.GetMember(c, "executemany");
                return PythonCalls.CallWithKeywordArgs(context, executemany, args, kwargs);
            }

            [Documentation("Executes a multiple SQL statements at once. Non-standard.")]
            public object executescript(CodeContext context, [ParamDictionary]IDictionary<object, object> kwargs, params object[] args)
            {
                object c = cursor(context, null);
                object executescript = context.LanguageContext.Operations.GetMember(c, "executescript");
                return PythonCalls.CallWithKeywordArgs(context, executescript, args, kwargs);
            }

            public object __call__(string sql)
            {
                checkThread(); checkConnection();

                dropUnusedStatementReferences();

                Statement statement = new Statement(this, sql);
                this.statements.Add(new WeakReference(statement));
                return statement;
            }

            private void dropUnusedStatementReferences()
            {
                if(this.created_statements++ < 200)
                    return;

                this.created_statements = 0;

                List<WeakReference> new_list = new List<WeakReference>();

                foreach(WeakReference weakref in this.statements)
                    if(weakref.IsAlive)
                        new_list.Add(weakref);

                this.statements = new_list;
            }

            #region User functions

            [Documentation("Creates a new function. Non-standard.")]
            public void create_function(CodeContext context, string name, int narg, object func)
            {
                checkThread(); checkConnection();

                int rc = Sqlite3.sqlite3_create_function(this.db,
                    name, narg,
                    new object[] { context, func },
                    callUserFunction,
                    null, null);

                if(rc != Sqlite3.SQLITE_OK)
                    throw MakeOperationalError("Error creating function");
            }

            private static void callUserFunction(Sqlite3.sqlite3_context ctx, int argc, sqlite3_value[] argv)
            {
                object[] data = (object[])Sqlite3.sqlite3_user_data(ctx);
                CodeContext context = (CodeContext)data[0];
                object func = data[1];

                try
                {
                    object[] args = buildPyParams(argv);
                    object result = PythonCalls.CallWithKeywordArgs(context, func, args, emptyKwargs);
                    if(setResult(ctx, result))
                        return;
                }
                catch(Exception)
                {
                }

                Sqlite3.sqlite3_result_error(ctx, "user-defined function raised exception");
            }

            private static object[] buildPyParams(sqlite3_value[] argv)
            {
                object[] args = new object[argv.Length];

                for(int i = 0; i < argv.Length; ++i)
                {
                    sqlite3_value cur_value = argv[i];
                    object cur_py_value = null;

                    switch(Sqlite3.sqlite3_value_type(cur_value))
                    {
                        case Sqlite3.SQLITE_INTEGER:
                            long l = Sqlite3.sqlite3_value_int64(cur_value);
                            cur_py_value = l < int.MinValue || l > int.MaxValue ? (object)(System.Numerics.BigInteger)l : (int)l;
                            break;

                        case Sqlite3.SQLITE_FLOAT:
                            cur_py_value = Sqlite3.sqlite3_value_double(cur_value);
                            break;

                        case Sqlite3.SQLITE_TEXT:
                            cur_py_value = Sqlite3.sqlite3_value_text(cur_value);
                            break;

                        case Sqlite3.SQLITE_BLOB:
                            cur_py_value = new Bytes(Sqlite3.sqlite3_value_blob(cur_value));
                            break;

                        case Sqlite3.SQLITE_NULL:
                        default:
                            cur_py_value = null;
                            break;
                    }

                    args[i] = cur_py_value;
                }

                return args;
            }

            /// <summary>Sets the result of a user-defined function, returns false if its type is not supported.</summary>
            private static bool setResult(Sqlite3.sqlite3_context ctx, object result)
            {
                if(result == null)
                    Sqlite3.sqlite3_result_null(ctx);
                else if(result is bool)
                    Sqlite3.sqlite3_result_int64(ctx, ((bool)result) ? 1 : 0);
                else if(result is int)
                    Sqlite3.sqlite3_result_int64(ctx, (int)result);
                else if(result is long)
                    Sqlite3.sqlite3_result_int64(ctx, (long)result);
                else if(result is System.Numerics.BigInteger)
                    Sqlite3.sqlite3_result_int64(ctx, (long)(System.Numerics.BigInteger)result);
                else if(result is float)
                    Sqlite3.sqlite3_result_double(ctx, (float)result);
                else if(result is double)
                    Sqlite3.sqlite3_result_double(ctx, (double)result);
                else if(result is string)
                    Sqlite3.sqlite3_result_text(ctx, (string)result);
                else if(result is byte[])
                    Sqlite3.sqlite3_result_blob(ctx, (byte[])result);
                else if(result is IBufferProtocol bufferProtocol)
                {
                    // bytes, bytearray, memoryview...
                    using IPythonBuffer buffer = bufferProtocol.GetBuffer();
                    Sqlite3.sqlite3_result_blob(ctx, buffer.AsReadOnlySpan());
                }
                else
                    return false;

                return true;
            }

            #endregion

            #region User aggregates

            private class UserAggregateThunk
            {
                public UserAggregateThunk(CodeContext context, string name, object aggregate_class)
                {
                    this.context = context;
                    this.aggregate_class = aggregate_class;
                    this.name = name;
                }

                public void stepCallback(Sqlite3.sqlite3_context ctx, int argc, sqlite3_value[] param)
                {
                    // each group of the query has its own instance of the aggregate class
                    object instance = Sqlite3.GetAggregateState(ctx);
                    if(instance == null)
                    {
                        try
                        {
                            instance = PythonCalls.Call(context, aggregate_class);
                        }
                        catch(Exception)
                        {
                            Sqlite3.sqlite3_result_error(ctx, "user-defined aggregate's '__init__' method raised error");
                            return;
                        }

                        Sqlite3.SetAggregateState(ctx, instance);
                    }

                    object step;
                    try
                    {
                        step = PythonOps.GetBoundAttr(context, instance, "step");
                    }
                    catch(Exception e)
                    {
                        // raised once the statement has been stepped
                        callbackException = e;
                        Sqlite3.sqlite3_result_error(ctx, "user-defined aggregate has no 'step' method");
                        return;
                    }

                    try
                    {
                        object[] args = buildPyParams(param);

                        PythonCalls.CallWithKeywordArgs(context, step, args, emptyKwargs);
                    }
                    catch(Exception)
                    {
                        Sqlite3.sqlite3_result_error(ctx, "user-defined aggregate's 'step' method raised error");
                    }
                }

                public void finalCallback(Sqlite3.sqlite3_context ctx)
                {
                    object instance = Sqlite3.GetAggregateState(ctx);
                    if(instance == null)
                        return; // __init__ failed, the error is already set

                    try
                    {
                        object function_result = PythonCalls.Call(context, PythonOps.GetBoundAttr(context, instance, "finalize"));
                        if(setResult(ctx, function_result))
                            return;
                    }
                    catch(Exception)
                    {
                    }

                    Sqlite3.sqlite3_result_error(ctx, "user-defined aggregate's 'finalize' method raised error");
                }

                private CodeContext context;
                private string name;
                private object aggregate_class;
            }

            [Documentation("Creates a new aggregate. Non-standard.")]
            public void create_aggregate(CodeContext context, string name, int n_arg, object aggregate_class)
            {
                checkThread(); checkConnection();

                UserAggregateThunk thunk = new UserAggregateThunk(context, name, aggregate_class);

                int rc = Sqlite3.sqlite3_create_function(this.db,
                    name, n_arg,
                    thunk,
                    null,
                    thunk.stepCallback,
                    thunk.finalCallback);

                if(rc != Sqlite3.SQLITE_OK)
                    throw MakeOperationalError("Error creating aggregate");
            }

            #endregion

            #region Collations and hooks

            [Documentation("Creates a collation function. Non-standard.")]
            public void create_collation(CodeContext context, object name, object callable)
            {
                checkThread(); checkConnection();

                if(!(name is string s))
                    throw PythonOps.TypeError("create_collation() argument 1 must be str, not {0}", PythonType.Get__name__(DynamicHelpers.GetPythonType(name)));

                if(callable != null && !PythonOps.IsCallable(context, callable))
                    throw PythonOps.TypeError("parameter must be callable");

                string uppercase_name = s.ToUpperInvariant();
                foreach(char c in uppercase_name)
                {
                    if(!((c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || c == '_'))
                        throw MakeProgrammingError("invalid character in collation name");
                }

                Sqlite3.dxCompare compare = null;
                if(callable != null)
                {
                    compare = (a, b) => {
                        // like CPython, a collation that fails compares equal
                        try
                        {
                            object result = PythonCalls.Call(context, callable, a, b);
                            return result switch
                            {
                                int i => Math.Sign(i),
                                System.Numerics.BigInteger bi => bi.Sign,
                                bool flag => flag ? 1 : 0,
                                _ => 0
                            };
                        }
                        catch(Exception)
                        {
                            return 0;
                        }
                    };
                }

                int rc = Sqlite3.sqlite3_create_collation(this.db, uppercase_name, compare);
                if(rc != Sqlite3.SQLITE_OK)
                    throw GetSqliteError(this.db, null);

                if(callable != null)
                    this.collations[uppercase_name] = callable;
                else
                    this.collations.Remove(uppercase_name);
            }

            [Documentation("Sets progress handler callback. Non-standard.")]
            public void set_progress_handler(CodeContext context, object progress_handler, int n)
            {
                checkThread(); checkConnection();

                if(progress_handler == null)
                {
                    Sqlite3.sqlite3_progress_handler(this.db, 0, null);
                    return;
                }

                Sqlite3.sqlite3_progress_handler(this.db, n, () => {
                    // a true result, or an exception, aborts the query
                    try
                    {
                        return PythonOps.IsTrue(PythonCalls.Call(context, progress_handler)) ? 1 : 0;
                    }
                    catch(Exception)
                    {
                        return 1;
                    }
                });
            }

            [Documentation("Sets authorizer callback. Non-standard.")]
            public void set_authorizer(CodeContext context, object authorizer_callback)
            {
                checkThread(); checkConnection();

                Sqlite3.dxAuthorizer authorizer = null;
                if(authorizer_callback != null)
                {
                    authorizer = (action, arg1, arg2, dbName, triggerName) => {
                        // an exception or a result that is not a (small enough) int denies the access
                        try
                        {
                            return PythonCalls.Call(context, authorizer_callback, action, arg1, arg2, dbName, triggerName) switch
                            {
                                int i => i,
                                bool b => b ? 1 : 0,
                                System.Numerics.BigInteger bi when bi >= int.MinValue && bi <= int.MaxValue => (int)bi,
                                _ => SQLITE_DENY
                            };
                        }
                        catch(Exception)
                        {
                            return SQLITE_DENY;
                        }
                    };
                }

                int rc = Sqlite3.sqlite3_set_authorizer(this.db, authorizer);
                if(rc != Sqlite3.SQLITE_OK)
                    throw MakeOperationalError("Error setting authorizer callback");
            }

            [Documentation("Sets a trace callback called for each SQL statement (passed as unicode). Non-standard.")]
            public void set_trace_callback(CodeContext context, object trace_callback)
            {
                checkThread(); checkConnection();

                if(!Sqlite3.HasTrace)
                    throw MakeNotSupportedError("the SQLite library does not support trace callbacks");

                Sqlite3.sqlite3_trace(this.db, trace_callback == null ? null : (Sqlite3.dxTrace)(sql => {
                    try
                    {
                        PythonCalls.Call(context, trace_callback, sql);
                    }
                    catch(Exception)
                    {
                    }
                }));
            }

            [Documentation("Abort any pending database operation. Non-standard.")]
            public void interrupt()
            {
                checkConnection();

                Sqlite3.sqlite3_interrupt(this.db);
            }

            #endregion

            [Documentation("For context manager. Non-standard.")]
            public object __enter__()
            {
                return this;
            }

            [Documentation("For context manager. Non-standard.")]
            public object __exit__(CodeContext context, object exc_type, object exc_value, object exc_tb)
            {
                DynamicOperations ops = context.LanguageContext.Operations;
                if(exc_type == null && exc_value == null && exc_tb == null)
                {
                    object commitfn;
                    if(ops.TryGetMember(this, "commit", out commitfn))
                        ops.Invoke(commitfn);
                    else
                        commit();
                }
                else
                {
                    object rollbackfn;
                    if(ops.TryGetMember(this, "rollback", out rollbackfn))
                        ops.Invoke(rollbackfn);
                    else
                        rollback();
                }

                return false;
            }

            public object iterdump(CodeContext context)
            {
                object dump = PythonOps.ImportWithNames(context, "sqlite3.dump", new[] { "_iterdump" }, 0);
                object _iterdump = PythonOps.GetBoundAttr(context, dump, "_iterdump");
                return PythonCalls.Call(context, _iterdump, this);
            }

            internal void checkConnection()
            {
                if(this.db == null)
                    throw MakeProgrammingError("Cannot operate on a closed database.");
            }

            internal void checkThread()
            {
                if(this.check_same_thread)
                    if(this.thread_ident != Environment.CurrentManagedThreadId)
                        throw MakeProgrammingError("SQLite objects created in a thread can only be used in that same thread." +
                            "The object was created in thread id {0} and this is thread id {1}".Format(
                            this.thread_ident, Environment.CurrentManagedThreadId));
            }

            internal static void verify(Connection connection)
            {
                verify(connection, false);
            }

            internal static void verify(Connection connection, bool closed)
            {
                if(!closed && (connection == null || connection.db == null))
                    throw MakeProgrammingError("Cannot operate on a closed database.");

                connection.checkThread();
            }

            private void setIsolationLevel(string isolation_level)
            {
                this.begin_statement = null;

                if(isolation_level == null)
                {
                    this._isolation_level = null;
                    this.commit();
                }
                else
                {
                    this._isolation_level = isolation_level;
                    this.begin_statement = "BEGIN " + isolation_level;
                }
            }

            private void doAllStatements(AllStatmentsAction action)
            {
                foreach(WeakReference weakref in this.statements)
                {
                    if(weakref.IsAlive)
                    {
                        Statement statement = weakref.Target as Statement;

                        if(statement != null)
                        {
                            if(action == AllStatmentsAction.Reset)
                                statement.Reset();
                            else
                                statement.SqliteFinalize();
                        }
                    }
                }
            }
        }
    }
}
