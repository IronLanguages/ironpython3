// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.ComponentModel;

using IronPython.Hosting;
using IronPython.Runtime.Exceptions;

using Microsoft.Scripting.Hosting;

using NUnit.Framework;

namespace IronPythonTest {
    public class CustomTypeDescriptorTest {
        private const string Source = @"
class Model(object):
    plain = 5

    @property
    def good(self):
        return 7

    @property
    def raises(self):
        raise ValueError('getter failed')

    @property
    def exits(self):
        raise SystemExit(3)

    @property
    def interrupts(self):
        raise KeyboardInterrupt()

class WithRaises(Model):
    @property
    def exits(self):
        return 1

    @property
    def interrupts(self):
        return 2

class WithExit(Model):
    @property
    def raises(self):
        return 1

    @property
    def interrupts(self):
        return 2

class WithInterrupt(Model):
    @property
    def raises(self):
        return 1

    @property
    def exits(self):
        return 2
";

        private static object CreateInstance(string className) {
            ScriptEngine engine = Python.CreateEngine();
            ScriptScope scope = engine.CreateScope();
            engine.Execute(Source, scope);
            return engine.Execute(className + "()", scope);
        }

        [Test]
        public void GetPropertiesTypesAGetterThatRaisesAsObject() {
            object instance = CreateInstance("WithRaises");

            PropertyDescriptorCollection properties = null;
            Assert.DoesNotThrow(() => properties = TypeDescriptor.GetProperties(instance));

            Assert.That(properties["raises"].PropertyType, Is.EqualTo(typeof(object)));
        }

        [Test]
        public void GetPropertiesKeepsTheTypesOfTheOtherProperties() {
            object instance = CreateInstance("WithRaises");

            PropertyDescriptorCollection properties = TypeDescriptor.GetProperties(instance);

            Assert.That(properties["good"].PropertyType, Is.EqualTo(typeof(int)));
            Assert.That(properties["plain"].PropertyType, Is.EqualTo(typeof(int)));
        }

        [Test]
        public void ReadingTheValueOfAGetterThatRaisesStillRaises() {
            object instance = CreateInstance("WithRaises");

            PropertyDescriptorCollection properties = TypeDescriptor.GetProperties(instance);

            Assert.That(() => properties["raises"].GetValue(instance), Throws.Exception);
        }

        [Test]
        public void GetPropertiesLetsSystemExitPropagate() {
            object instance = CreateInstance("WithExit");

            Assert.That(() => TypeDescriptor.GetProperties(instance), Throws.InstanceOf<SystemExitException>());
        }

        [Test]
        public void GetPropertiesLetsKeyboardInterruptPropagate() {
            object instance = CreateInstance("WithInterrupt");

            Assert.That(() => TypeDescriptor.GetProperties(instance), Throws.InstanceOf<Exception>());
        }
    }
}
