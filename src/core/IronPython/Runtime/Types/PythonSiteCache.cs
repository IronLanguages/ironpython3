// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

using Microsoft.Scripting;
using Microsoft.Scripting.Actions;
using Microsoft.Scripting.Utils;

using IronPython.Runtime.Operations;

namespace IronPython.Runtime.Types {
    /// <summary>
    /// Cached CallSites.  User types are cached on the PythonType and System types are cached on the
    /// PythonContext to avoid cross-runtime contamination due to the binder on the site.
    /// </summary>
    internal class PythonSiteCache {
        private Dictionary<string, CallSite<Func<CallSite, object, CodeContext, object>>> _tryGetMemSite;
        private Dictionary<string, CallSite<Func<CallSite, object, CodeContext, object>>> _tryGetMemSiteShowCls;
        private Dictionary<string, CallSite<Func<CallSite, object, CodeContext, object>>> _getMemSite;
        private Dictionary<string, CallSite<Func<CallSite, object, CodeContext, object>>> _getMemSiteShowCls;
        private CallSite<Func<CallSite, CodeContext, object, object>> _dirSite;
        private CallSite<Func<CallSite, CodeContext, object, string, object>> _getAttributeSite;
        private CallSite<Func<CallSite, CodeContext, object, object, string, object, object>> _setAttrSite;
        private CallSite<Func<CallSite, CodeContext, object, object>> _lenSite;

        /// <summary>
        /// A site that gets a member and returns OperationFailed.Value if it is missing.
        /// </summary>
        internal CallSite<Func<CallSite, object, CodeContext, object>> GetTryGetMemberSite(CodeContext context, string name)
            => PythonOps.IsClsVisible(context)
                ? GetMemberSite(ref _tryGetMemSiteShowCls, context, name, isNoThrow: true)
                : GetMemberSite(ref _tryGetMemSite, context, name, isNoThrow: true);

        /// <summary>
        /// A site that gets a member and throws if it is missing, like the attribute access operator.
        /// </summary>
        internal CallSite<Func<CallSite, object, CodeContext, object>> GetGetMemberSite(CodeContext context, string name)
            => PythonOps.IsClsVisible(context)
                ? GetMemberSite(ref _getMemSiteShowCls, context, name, isNoThrow: false)
                : GetMemberSite(ref _getMemSite, context, name, isNoThrow: false);

        private static CallSite<Func<CallSite, object, CodeContext, object>> GetMemberSite(
                ref Dictionary<string, CallSite<Func<CallSite, object, CodeContext, object>>> sites,
                CodeContext context, string name, bool isNoThrow) {
            if (sites == null) {
                Interlocked.CompareExchange(
                    ref sites,
                    new Dictionary<string, CallSite<Func<CallSite, object, CodeContext, object>>>(StringComparer.Ordinal),
                    null
                );
            }

            lock (sites) {
                if (!sites.TryGetValue(name, out CallSite<Func<CallSite, object, CodeContext, object>> site)) {
                    sites[name] = site = CallSite<Func<CallSite, object, CodeContext, object>>.Create(
                        context.LanguageContext.GetMember(
                            name,
                            isNoThrow
                        )
                    );
                }
                return site;
            }
        }

        internal CallSite<Func<CallSite, CodeContext, object, object>> GetDirSite(CodeContext context) {
            if (_dirSite == null) {
                Interlocked.CompareExchange(
                    ref _dirSite,
                    CallSite<Func<CallSite, CodeContext, object, object>>.Create(
                        context.LanguageContext.InvokeNone
                    ),
                    null);
            }
            return _dirSite;
        }

        internal CallSite<Func<CallSite, CodeContext, object, string, object>> GetGetAttributeSite(CodeContext context) {
            if (_getAttributeSite == null) {
                Interlocked.CompareExchange(
                    ref _getAttributeSite,
                    CallSite<Func<CallSite, CodeContext, object, string, object>>.Create(
                        context.LanguageContext.InvokeOne
                    ),
                    null
                );
            }
            return _getAttributeSite;
        }

        internal CallSite<Func<CallSite, CodeContext, object, object, string, object, object>> GetSetAttrSite(CodeContext context) {
            if (_setAttrSite == null) {
                Interlocked.CompareExchange(
                    ref _setAttrSite,
                    CallSite<Func<CallSite, CodeContext, object, object, string, object, object>>.Create(
                        context.LanguageContext.Invoke(
                            new CallSignature(4)
                        )
                    ),
                    null
                );
            }
            return _setAttrSite;
        }

        internal CallSite<Func<CallSite, CodeContext, object, object>> GetLenSite(CodeContext context) {
            if (_lenSite == null) {
                Interlocked.CompareExchange(
                    ref _lenSite,
                    CallSite<Func<CallSite, CodeContext, object, object>>.Create(
                        context.LanguageContext.InvokeNone
                    ),
                    null
                );
            }
            return _lenSite;
        }
    }
}
