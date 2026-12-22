# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

"""
Test that frames report their current line.

In IronPython, how a frame publishes its line depends on how its code runs: compiled code that can't suspend, interpreted
code, and the bodies of generators and async functions each do it their own way. The manifest runs this file with default
options, where code starts interpreted, test_frame_lineno_compiled with -X NoAdaptiveCompilation, where all code is
compiled up front, and test_frame_lineno_debug with -X Debug, where the code of this module is compiled with debug symbols.

The tests also run on CPython (checked with 3.6 and 3.12): put src/core/IronPython/Lib on PYTHONPATH for iptest.
"""

import os
import sys
import threading
import traceback
import unittest
import warnings

from iptest import IronPythonTestCase, is_cli, run_test

def caller_line():
    return sys._getframe(1).f_lineno

def first_line(func):
    return func.__code__.co_firstlineno

def identity(obj):
    return obj

def drive(coro):
    """Drive a coroutine to completion without an event loop."""
    try:
        while True:
            coro.send(None)
    except StopIteration:
        pass

class Suspend:
    """An awaitable that suspends the coroutine that awaits it once."""
    def __await__(self):
        yield

def _has_async_generators():
    ns = {}
    try:
        exec("async def agen():\n    yield", ns)
    except SyntaxError:
        return False
    # without .NET async, IronPython makes a coroutine of it
    return hasattr(ns['agen'](), '__aiter__')

has_async_generators = _has_async_generators()

def module_line_marker(): pass
module_line = sys._getframe().f_lineno

# Run by test_compiled_loop with -X CompilationThreshold=1, so that IronPython interprets each function the first time it runs,
# and compiles each loop at its second iteration, before the loop has run its course.
COMPILED_LOOP_SCRIPT = '''\
import sys

def identity(obj):
    return obj

def caller_line():
    return sys._getframe(1).f_lineno

def record_caller_line(lines, value=True):
    lines.add(sys._getframe(1).f_lineno)
    return value

def loop():
    lines = set()
    for i in range(10):
        lines.add(sys._getframe().f_lineno)
    return lines, sys._getframe().f_lineno

def nested_loops():
    lines = set()
    for i in range(10):
        for j in range(10):
            lines.add(sys._getframe().f_lineno)
    return lines

def handler_in_loop():
    lines = set()
    for i in range(10):
        try:
            raise ValueError
        except ValueError:
            lines.add(sys._getframe().f_lineno)
    return lines

def caller_in_loop():
    lines = set()
    for i in range(10):
        lines.add(caller_line())
    return lines

def frame_after_loop():
    for i in range(10):
        frame = sys._getframe()
    return identity(frame)

# compiled code reports the last line of the body here, since the condition doesn't store its line
def while_condition():
    lines = set()
    i = 0
    while record_caller_line(lines, i < 10):
        i += 1
    return lines

# compiled code reports the if here, since the test of the elif doesn't store its line
def elif_test():
    lines = set()
    for i in range(10):
        if i < 0:
            pass
        elif record_caller_line(lines):
            pass
    return lines

def default_in_loop():
    lines = set()
    for i in range(10):
        def f(arg=record_caller_line(lines)):
            pass
    return lines

def line(func, offset):
    return func.__code__.co_firstlineno + offset

result = loop()
assert result == ({line(loop, 3)}, line(loop, 4)), result
result = nested_loops()
assert result == {line(nested_loops, 4)}, result
result = handler_in_loop()
assert result == {line(handler_in_loop, 6)}, result
result = caller_in_loop()
assert result == {line(caller_in_loop, 3)}, result
result = frame_after_loop().f_lineno
assert result == line(frame_after_loop, 3), result
result = while_condition()
assert result == {line(while_condition, 3)}, result
result = elif_test()
assert result == {line(elif_test, 5)}, result
result = default_in_loop()
assert result == {line(default_in_loop, 3)}, result

def module_loop_marker(): pass
module_lines = set()
for i in range(10):
    module_lines.add(sys._getframe().f_lineno)
assert module_lines == {line(module_loop_marker, 3)}, module_lines
'''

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

    def test_recursion(self):
        def recurse(n):
            if n == 0:
                frame = sys._getframe()
                return [frame.f_lineno, frame.f_back.f_lineno, frame.f_back.f_back.f_lineno]
            return recurse(n - 1)

        start = first_line(recurse)
        self.assertEqual(recurse(2), [start + 3, start + 4, start + 4])

    def test_loop(self):
        # the interpreter compiles a loop that runs often enough, and the frame keeps reporting the line from the compiled loop
        ns = {'sys': sys}
        exec("lines = set()\nfor i in range(100000):\n    lines.add(sys._getframe().f_lineno)\nlast = sys._getframe().f_lineno", ns)
        self.assertEqual(ns['lines'], {3})
        self.assertEqual(ns['last'], 4)

    def test_compiled_loop(self):
        # the loops of COMPILED_LOOP_SCRIPT are surely compiled; CPython ignores the option
        script = os.path.join(self.temporary_dir, "frame_lineno_loop_%d.py" % os.getpid())
        self.write_to_file(script, COMPILED_LOOP_SCRIPT)
        try:
            self.assertEqual(self.launch(sys.executable, "-X", "CompilationThreshold=1", script), 0)
        finally:
            self.delete_files(script)

    def test_class_body(self):
        class C:
            line = sys._getframe().f_lineno

        self.assertEqual(C.line, first_line(self.test_class_body) + 2)

    def test_module(self):
        self.assertEqual(module_line, first_line(module_line_marker) + 1)

    def test_exec(self):
        ns = {'sys': sys}
        exec('x = 1\nline = sys._getframe().f_lineno', ns)
        self.assertEqual(ns['line'], 2)

    def test_generator(self):
        def gen():
            yield sys._getframe().f_lineno
            yield caller_line()

        start = first_line(gen)
        self.assertEqual(list(gen()), [start + 1, start + 2])

    def test_generator_suspended(self):
        def gen():
            yield 1
            yield 2

        g = gen()
        next(g)
        self.assertEqual(g.gi_frame.f_lineno, first_line(gen) + 1)
        next(g)
        self.assertEqual(g.gi_frame.f_lineno, first_line(gen) + 2)

    def test_generator_in_other_thread(self):
        def gen():
            yield sys._getframe().f_lineno
            yield sys._getframe().f_lineno

        g = gen()
        lines = [next(g)]
        thread = threading.Thread(target=lambda: lines.append(next(g)))
        thread.start()
        thread.join()
        self.assertEqual(lines, [first_line(gen) + 1, first_line(gen) + 2])

    def test_generator_expression(self):
        lines = list(sys._getframe().f_lineno for i in range(1))
        self.assertEqual(lines, [first_line(self.test_generator_expression) + 1])

    def test_generator_with_many_variables(self):
        # the variables of a generator with this many variables are kept in nested tuples
        source = "def gen():\n" + "".join("    v%d = %d\n" % (i, i) for i in range(200)) + "    yield sys._getframe().f_lineno\n"
        ns = {'sys': sys}
        exec(source, ns)
        self.assertEqual(list(ns['gen']()), [202])

    def test_coroutine(self):
        async def coro():
            lines.append(sys._getframe().f_lineno)
            await Suspend()
            lines.append(caller_line())

        lines = []
        drive(coro())
        self.assertEqual(lines, [first_line(coro) + 1, first_line(coro) + 3])

    @unittest.skipUnless(has_async_generators, 'requires async generators')
    def test_async_generator(self):
        ns = {'sys': sys, 'Suspend': Suspend, 'caller_line': caller_line}
        exec("async def agen():\n    yield sys._getframe().f_lineno\n    await Suspend()\n    yield caller_line()\n"
             "async def collect(lines):\n    async for line in agen():\n        lines.append(line)", ns)
        lines = []
        drive(ns['collect'](lines))
        self.assertEqual(lines, [2, 4])

    def test_trace_caller(self):
        # pdb.set_trace() sets a trace function while frames that aren't traced run, and shows their lines
        def tracer(frame, event, arg):
            if frame.f_code is target.__code__ and event == 'call':
                lines.append(frame.f_back.f_lineno)
            return tracer

        def target():
            pass

        def caller():
            sys.settrace(tracer)
            try:
                target()
            finally:
                sys.settrace(None)

        lines = []
        caller()
        self.assertEqual(lines, [first_line(caller) + 3])

run_test(__name__)
