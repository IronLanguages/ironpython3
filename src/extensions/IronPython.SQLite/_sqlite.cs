// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.
//
// Copyright (c) Jeff Hardy 2010-2012.
//

using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using IronPython.Runtime;
using IronPython.Runtime.Exceptions;
using IronPython.Runtime.Operations;
using IronPython.Runtime.Types;
using Microsoft.Scripting.Runtime;
using Microsoft.Scripting.Utils;

[assembly: PythonModule("_sqlite3", typeof(IronPython.SQLite.PythonSQLite))]

namespace IronPython.SQLite
{
    public static partial class PythonSQLite
    {
        public static readonly string version = typeof(PythonSQLite).Assembly.GetName().Version.ToString(3);

        public static PythonDictionary converters = new PythonDictionary();
        public static PythonDictionary adapters = new PythonDictionary();

        public static readonly Type OptimizedUnicode = typeof(string);

        [SpecialName]
        public static void PerformModuleReload(PythonContext context, PythonDictionary dict)
        {
            // like CPython's _sqlite3, the module cannot be imported without the SQLite library
            string error = Sqlite3.TryLoad();
            if(error != null)
                throw PythonOps.ImportError(error);

            dict["sqlite_version"] = Sqlite3.sqlite3_libversion();
            dict["_sqlite_library"] = Sqlite3.LibraryName;

            InitModuleExceptions(context, dict);
        }

        public static object connect(CodeContext context,
            string database,
            double timeout=0.0,
            int detect_types=0,
            string isolation_level="",
            bool check_same_thread=true,
            object factory=null,
            int cached_statements=0,
            bool uri=false)
        {
            if(factory == null)
                return new Connection(database, timeout, detect_types, isolation_level, check_same_thread, factory, cached_statements, uri);
            else
                return PythonCalls.Call(context, factory, database, timeout, detect_types, isolation_level, check_same_thread, factory, cached_statements);
        }

        [Documentation(@"register_adapter(type, callable)

Registers an adapter with pysqlite's adapter registry. Non-standard.")]
        public static void register_adapter(CodeContext context, PythonType type, object adapter)
        {
            object proto = DynamicHelpers.GetPythonTypeFromType(typeof(PrepareProtocol));
            object key = new PythonTuple(DefaultContext.Default, new object[] { type, proto });
            adapters[key] = adapter;
        }

        [Documentation(@"register_converter(typename, callable)

Registers a converter with pysqlite. Non-standard.")]
        public static void register_converter(CodeContext context, string type, object converter)
        {
            converters[type.ToUpperInvariant()] = converter;
        }

        [Documentation("adapt(obj, protocol, alternate)\n\nAdapt given object to given protocol. Non-standard.")]
        public static object adapt(CodeContext context, object obj, [Optional] object proto, [Optional] object alt)
        {
            if(proto is Missing)
                proto = DynamicHelpers.GetPythonTypeFromType(typeof(PrepareProtocol));

            object key = new PythonTuple(DefaultContext.Default, new[] { DynamicHelpers.GetPythonType(obj), proto });
            if(adapters.TryGetValue(key, out object adapter))
                return PythonCalls.Call(context, adapter, obj);

            // let the protocol adapt the object, then the object adapt itself
            if(TryAdapt(context, proto, "__adapt__", obj, out object adapted))
                return adapted;

            if(TryAdapt(context, obj, "__conform__", proto, out adapted))
                return adapted;

            if(alt is Missing)
                throw MakeProgrammingError("can't adapt");

            return alt;
        }

        private static bool TryAdapt(CodeContext context, object target, string method, object arg, out object adapted)
        {
            adapted = null;
            if(!PythonOps.TryGetBoundAttr(context, target, method, out object func))
                return false;

            try
            {
                adapted = PythonCalls.Call(context, func, arg);
            }
            catch(Exception e) when(PythonOps.IsInstance(context, PythonExceptions.ToPython(e), PythonExceptions.TypeError))
            {
                // like CPython, a TypeError means that this way of adapting does not apply
                return false;
            }

            return adapted != null;
        }

        public class PrepareProtocol { }
    }
}
