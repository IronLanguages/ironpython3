// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System.Collections.Generic;

using IronPython.Runtime;

using NUnit.Framework;

namespace IronPythonTest {
    [TestFixture]
    public class PythonDictionaryTest {
        [Test]
        public void ImplementsIReadOnlyDictionary() {
            var dict = new PythonDictionary {
                ["a"] = 1,
                ["b"] = 2
            };

            IReadOnlyDictionary<object, object> readOnly = dict;

            Assert.That(readOnly.Count, Is.EqualTo(2));
            Assert.That(readOnly["a"], Is.EqualTo(1));
            Assert.That(readOnly.TryGetValue("b", out object value), Is.True);
            Assert.That(value, Is.EqualTo(2));
            Assert.That(readOnly.TryGetValue("c", out _), Is.False);
            Assert.That(readOnly.Keys, Is.EquivalentTo(new object[] { "a", "b" }));
            Assert.That(readOnly.Values, Is.EquivalentTo(new object[] { 1, 2 }));
        }
    }
}
