# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

"""
Test that frames report their current line.

In IronPython, so far only compiled code does, other than generators and async code, so the test needs code compiled
up front: -X NoAdaptiveCompilation or -X Debug.
"""

import subprocess
import sys
import threading
import traceback
import unittest
import warnings

from iptest import IronPythonTestCase, is_cli, run_test, skipUnlessIronPython

if is_cli:
    import clr
    runtime = clr.GetCurrentRuntime()
    no_adaptive_compilation = runtime.GetLanguageByName('python').Options.NoAdaptiveCompilation
    debug_mode = runtime.Configuration.DebugMode
else:
    no_adaptive_compilation = True
    debug_mode = False

def caller_line():
    return sys._getframe(1).f_lineno

def first_line(func):
    return func.__code__.co_firstlineno

def identity(obj):
    return obj

def module_line_marker(): pass
module_line = sys._getframe().f_lineno

@unittest.skipUnless(no_adaptive_compilation or debug_mode, 'requires -X NoAdaptiveCompilation or -X Debug')
class FrameLinenoTest(IronPythonTestCase):
    def test_current_frame(self):
        line = sys._getframe().f_lineno
        self.assertEqual(line, first_line(self.test_current_frame) + 1)

    def test_caller_frame(self):
        lines = [caller_line()]
        lines.append(caller_line())
        start = first_line(self.test_caller_frame)
        self.assertEqual(lines, [start + 1, start + 2])

    def test_extract_stack(self):
        line = traceback.extract_stack()[-1][1]
        self.assertEqual(line, first_line(self.test_extract_stack) + 1)

    def test_warnings(self):
        def warn():
            warnings.warn("message")
            warnings.warn("message")

        with warnings.catch_warnings(record=True) as caught:
            warnings.simplefilter("default")
            warn()
        # the warnings differ only by line, so they are both shown
        self.assertEqual([w.lineno for w in caught], [first_line(warn) + 1, first_line(warn) + 2])

    def test_frame_after_return(self):
        # IronPython updates the line only at statements that can throw, so the last line runs a call
        def get_frame():
            frame = sys._getframe()
            return identity(frame)

        self.assertEqual(get_frame().f_lineno, first_line(get_frame) + 2)

    def test_frame_in_other_thread(self):
        frame = sys._getframe()
        lines = []
        thread = threading.Thread(target=lambda: lines.append(frame.f_lineno))
        thread.start()
        thread.join()
        self.assertIsInstance(lines[0], int)
        self.assertEqual(frame.f_lineno, first_line(self.test_frame_in_other_thread) + 7)

    def test_class_body(self):
        class C:
            line = sys._getframe().f_lineno

        self.assertEqual(C.line, first_line(self.test_class_body) + 2)

    def test_module(self):
        self.assertEqual(module_line, first_line(module_line_marker) + 1)

    @unittest.skipUnless(no_adaptive_compilation, 'with -X Debug, exec code starts interpreted')
    def test_exec(self):
        ns = {'sys': sys}
        exec('x = 1\nline = sys._getframe().f_lineno', ns)
        self.assertEqual(ns['line'], 2)

@skipUnlessIronPython()
@unittest.skipIf(debug_mode, 'already in debug mode')
class DebugFrameLinenoTest(IronPythonTestCase):
    def test_debug(self):
        # runs the tests above in debug mode, which compiles the code with debug symbols
        process = subprocess.Popen([sys.executable, '-X', 'Debug', __file__], stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        output = process.communicate()[0]
        self.assertEqual(process.returncode, 0, output.decode())
        self.assertIn(b'OK (skipped=2)', output) # only this test and test_exec are skipped there

run_test(__name__)
