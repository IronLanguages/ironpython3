// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

#nullable enable

using System.Text;

using NotNullAttribute = System.Diagnostics.CodeAnalysis.NotNullAttribute;

namespace IronPython.Runtime.Operations {
    public static partial class StringOps {
        public static string casefold([NotNone] this string self) {
            StringBuilder? sb = null;
            for (int i = 0; i < self.Length; i++) {
                char c = self[i];
                int cp = c;
                int width = 1;
                if (char.IsHighSurrogate(c) && i + 1 < self.Length && char.IsLowSurrogate(self[i + 1])) {
                    cp = char.ConvertToUtf32(c, self[i + 1]);
                    width = 2;
                }

                string? folded = CaseFold(cp);
                if (folded is not null) {
                    sb ??= new StringBuilder(self, 0, i, self.Length + 8);
                    sb.Append(folded);
                } else {
                    sb?.Append(self, i, width);
                }
                i += width - 1;
            }
            return sb?.ToString() ?? self;
        }
    }
}
