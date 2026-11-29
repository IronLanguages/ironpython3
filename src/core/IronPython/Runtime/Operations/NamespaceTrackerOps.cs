// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

#nullable enable

using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Text;

using Microsoft.Scripting;
using Microsoft.Scripting.Actions;
using Microsoft.Scripting.Runtime;

using IronPython.Runtime.Types;

namespace IronPython.Runtime.Operations {
    public static class NamespaceTrackerOps {
        [SpecialName, PropertyMethod]
        public static object? Get__file__(NamespaceTracker self) {
            if (self.PackageAssemblies.Count == 1) {
                return self.PackageAssemblies[0].FullName;
            }

            StringBuilder res = new StringBuilder();
            for (int i = 0; i < self.PackageAssemblies.Count; i++) {
                if (i != 0) {
                    res.Append(", ");
                }
                res.Append(self.PackageAssemblies[i].FullName);
            }
            return res.ToString();
        }

        public static string __repr__(NamespaceTracker self) {
            return __str__(self);
        }

        public static string __str__(NamespaceTracker self) {
            if (self.PackageAssemblies.Count != 1) {
                return string.Format("<module '{0}' (CLS module, {1} assemblies loaded)>", self.Name, self.PackageAssemblies.Count);
            }
            return string.Format("<module '{0}' (CLS module from {1})>", self.Name, self.PackageAssemblies[0].FullName);
        }

        /// <summary>
        /// Namespaces are packages for importlib, but their children are not found on the file system,
        /// so there are no locations to search.
        /// </summary>
        [SpecialName, PropertyMethod]
        public static PythonList Get__path__(NamespaceTracker self) => new PythonList();

        [SpecialName, PropertyMethod]
        public static PythonDictionary Get__dict__(CodeContext context, NamespaceTracker self) {
            PythonDictionary res = new PythonDictionary();
            foreach (var kvp in self) {
                if (kvp.Value is TypeGroup || kvp.Value is NamespaceTracker) {
                    res[kvp.Key] = kvp.Value;
                } else {
                    res[kvp.Key] = DynamicHelpers.GetPythonTypeFromType(((TypeTracker)kvp.Value).Type);
                }
            }
            return res;
        }

        /// <summary>
        /// The full name of the namespace.
        /// </summary>
        [SpecialName, PropertyMethod]
        public static string Get__name__(CodeContext context, NamespaceTracker self) {
            return self.Name;
        }

        [SpecialName]
        public static object GetCustomMember(CodeContext/*!*/ context, NamespaceTracker/*!*/ self, string name) {
            if (self.TryGetValue(name, out MemberTracker? mt)) {
                if (mt.MemberType == TrackerTypes.Namespace || mt.MemberType == TrackerTypes.TypeGroup) {
                    return mt;
                }

                PythonTypeSlot pts = PythonTypeOps.GetSlot(new MemberGroup(mt), name, context.LanguageContext.Binder.PrivateBinding);
                if (pts != null && pts.TryGetValue(context, null, TypeCache.PythonType, out object value)) {
                    return value;
                }
            }

            return OperationFailed.Value;
        }
    }
}
