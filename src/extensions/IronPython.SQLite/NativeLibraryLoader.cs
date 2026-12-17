// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace IronPython.SQLite
{
    /// <summary>
    /// Finds and loads the native SQLite library.
    /// </summary>
    internal static class NativeLibraryLoader
    {
        /// <summary>Path or name of the library to load instead of the one that comes with the system.</summary>
        public const string LibraryVariable = "IRONPYTHON_SQLITE3_LIBRARY";

        private static IEnumerable<string> Candidates()
        {
            string library = Environment.GetEnvironmentVariable(LibraryVariable);
            if(!string.IsNullOrEmpty(library))
            {
                yield return library;
                yield break;
            }

            if(RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                // a sqlite3.dll that the user put next to ipy or on the PATH,
                // else the one that comes with Windows 10 and later,
                // which uses the stdcall convention on 32-bit x86
                yield return "sqlite3.dll";
                if(IntPtr.Size == 8)
                    yield return "winsqlite3.dll";
                // the library of the SQLitePCLRaw.lib.e_sqlite3 package, if the application ships it
                yield return "e_sqlite3.dll";
            }
            else if(RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {
                yield return "libsqlite3.dylib"; // /usr/lib/libsqlite3.dylib, part of macOS
                yield return "libe_sqlite3.dylib";
            }
            else
            {
                yield return "libsqlite3.so.0"; // without the version, it is only in the development package
                yield return "libsqlite3.so";
                yield return "libe_sqlite3.so";
            }
        }

        public static IntPtr Load(out string name)
        {
            var tried = new List<string>();
            foreach(string candidate in Candidates())
            {
                IntPtr handle = TryLoad(candidate);
                if(handle != IntPtr.Zero)
                {
                    name = candidate;
                    return handle;
                }
                tried.Add(candidate);
            }

            throw new DllNotFoundException($"could not load the SQLite library (tried {string.Join(", ", tried)}); set {LibraryVariable} to its path");
        }

#if NETCOREAPP
        private static IntPtr TryLoad(string name)
            => NativeLibrary.TryLoad(name, out IntPtr handle) ? handle : IntPtr.Zero;

        public static IntPtr GetExport(IntPtr library, string name)
            => NativeLibrary.TryGetExport(library, name, out IntPtr address) ? address : IntPtr.Zero;
#else
        private static bool IsWindows => RuntimeInformation.IsOSPlatform(OSPlatform.Windows);

        private static IntPtr TryLoad(string name)
        {
            try
            {
                return IsWindows ? Kernel32.LoadLibraryW(name) : Dl.Open(name);
            }
            catch(Exception e) when(e is DllNotFoundException || e is EntryPointNotFoundException)
            {
                return IntPtr.Zero;
            }
        }

        public static IntPtr GetExport(IntPtr library, string name)
            => IsWindows ? Kernel32.GetProcAddress(library, name) : Dl.Sym(library, name);

        private static class Kernel32
        {
            [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
            public static extern IntPtr LoadLibraryW(string fileName);

            [DllImport("kernel32", CharSet = CharSet.Ansi, ExactSpelling = true, SetLastError = true)]
            public static extern IntPtr GetProcAddress(IntPtr module, string procName);
        }

        /// <summary>
        /// dlopen and dlsym, which are in libdl.so.2 on older Linux, in libc.so.6 since glibc 2.34
        /// (libdl.so.2 remains, for compatibility), and in libSystem on macOS (which libc.dylib points to).
        /// </summary>
        private static class Dl
        {
            private const int RTLD_NOW = 2;

            private static bool useLibc;

            public static IntPtr Open(string name)
            {
                if(!useLibc)
                {
                    try { return LibDl.dlopen(name, RTLD_NOW); }
                    catch(DllNotFoundException) { useLibc = true; }
                }
                return LibC.dlopen(name, RTLD_NOW);
            }

            public static IntPtr Sym(IntPtr library, string name)
                => useLibc ? LibC.dlsym(library, name) : LibDl.dlsym(library, name);

            private static class LibDl
            {
                [DllImport("libdl.so.2")]
                public static extern IntPtr dlopen(string fileName, int flags);

                [DllImport("libdl.so.2")]
                public static extern IntPtr dlsym(IntPtr handle, string symbol);
            }

            private static class LibC
            {
                [DllImport("libc")]
                public static extern IntPtr dlopen(string fileName, int flags);

                [DllImport("libc")]
                public static extern IntPtr dlsym(IntPtr handle, string symbol);
            }
        }
#endif
    }
}
