# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

"""
Tests for sys.settrace tracing of async functions and async generators.

They also run on CPython (checked with 3.7 to 3.15), which serves as the reference: put src/core/IronPython/Lib on PYTHONPATH for iptest.
"""

import sys
import unittest

from iptest import run_test, is_cli, is_netcoreapp

if is_cli:
    import clr
    clr.AddReference("IronPython")
    from IronPython.Runtime.Operations import PythonOps


def drive(coro):
    """Drive a coroutine to completion without an event loop; return its result."""
    try:
        while True:
            coro.send(None)
    except StopIteration as e:
        return e.value


def stack_depth():
    """The depth of the thread's Python frame stack (the one sys._getframe walks)."""
    if is_cli:
        return PythonOps.GetFunctionStack().Count

    depth, frame = 0, sys._getframe(1)
    while frame is not None:
        depth += 1
        frame = frame.f_back
    return depth


class Recorder:
    """
    Trace function recording the events of the given functions as (event, name, line), with lines relative to the
    function's first line, and the argument of each 'return' event as (name, arg).

    It ignores the 'exception' event CPython reports for the StopIteration that ends an awaited coroutine (with no traceback).
    IronPython does not report it, as no exception is involved.
    Debuggers based on bdb, like pdb, skip that event anyway, and coverage tools do not use exception events.
    """
    def __init__(self, *functions):
        self.codes = {f.__code__ for f in functions}
        self.events = []
        self.returns = []

    def __call__(self, frame, event, arg):
        code = frame.f_code
        if code in self.codes and not (event == "exception" and arg[0] is StopIteration and arg[2] is None):
            self.record(frame, event, arg)
        return self

    def record(self, frame, event, arg):
        code = frame.f_code
        self.events.append((event, code.co_name, frame.f_lineno - code.co_firstlineno))
        if event == "return":
            self.returns.append((code.co_name, arg))

    def run(self, fn, *args):
        sys.settrace(self)
        try:
            return fn(*args)
        finally:
            sys.settrace(None)

    def drive(self, async_fn, *args):
        """
        Create the coroutine async_fn(*args) and drive it, both under tracing. (Unless run with -X:Tracing, IronPython decides
        whether a coroutine or generator body is traced when it is created.)
        """
        return self.run(lambda: drive(async_fn(*args)))


class LocalsRecorder(Recorder):
    """
    Recorder that records each event as (event, name, line, locals), where locals has the values of the given local variables.

    A variable is left out of locals while its value is None: IronPython reports a local variable that is not set yet as None, as it
    does in the frame of a synchronous function, whereas CPython does not report it.
    """
    def __init__(self, names, *functions):
        super().__init__(*functions)
        self.names = names

    def record(self, frame, event, arg):
        code = frame.f_code
        values = {k: v for k, v in frame.f_locals.items() if k in self.names and v is not None}
        self.events.append((event, code.co_name, frame.f_lineno - code.co_firstlineno, values))


class Jumper(Recorder):
    """
    Recorder that sets f_lineno once, in the first event of the given kind at line jump_from, to line jump_to (both relative to the
    function's first line). refused tells whether setting f_lineno raised ValueError (None if no such event came).
    """
    def __init__(self, event, jump_from, jump_to, *functions):
        super().__init__(*functions)
        self.jump = (event, jump_from, jump_to)
        self.refused = None

    def record(self, frame, event, arg):
        super().record(frame, event, arg)
        first = frame.f_code.co_firstlineno
        event_kind, jump_from, jump_to = self.jump
        if self.refused is None and event == event_kind and frame.f_lineno - first == jump_from:
            try:
                frame.f_lineno = first + jump_to
                self.refused = False
            except ValueError:
                self.refused = True


@unittest.skipIf(is_cli and not is_netcoreapp, "tests tracing of the .NET async implementation (FEATURE_NET_ASYNC)")
class AsyncTraceTest(unittest.TestCase):

    def test_creating_coroutine_is_not_traced(self):
        async def coro():
            return 1

        rec = Recorder(coro)
        c = rec.run(coro)
        self.assertEqual(rec.events, [])

        self.assertEqual(rec.run(drive, c), 1)
        self.assertEqual(rec.events, [("call", "coro", 0), ("line", "coro", 1), ("return", "coro", 1)])

    def test_call_location_matches_sync_function(self):
        # Like for a synchronous function (and in CPython), 'call' is at the first line of the header, also when it spans several lines.
        def f(a,
              b):
            return a

        async def cf(a,
                     b):
            return a

        rec = Recorder(f, cf)
        rec.run(f, 1, 2)
        rec.drive(cf, 1, 2)
        self.assertEqual(rec.events, [
            ("call", "f", 0), ("line", "f", 2), ("return", "f", 2),
            ("call", "cf", 0), ("line", "cf", 2), ("return", "cf", 2),
        ])

    def test_coroutine_events(self):
        # Awaits of coroutines that complete synchronously do not suspend the awaiting coroutine: no 'return'/'call' pairs at them.
        async def inner(x):
            return x * 2

        async def coro(n):
            total = 0
            for i in range(n):
                total += await inner(i)
            return total

        rec = Recorder(inner, coro)
        self.assertEqual(rec.drive(coro, 2), 2)
        inner_events = [("call", "inner", 0), ("line", "inner", 1), ("return", "inner", 1)]
        self.assertEqual(rec.events, [
            ("call", "coro", 0), ("line", "coro", 1), ("line", "coro", 2), ("line", "coro", 3),
            *inner_events,
            ("line", "coro", 2), ("line", "coro", 3),
            *inner_events,
            ("line", "coro", 2), ("line", "coro", 4), ("return", "coro", 4),
        ])
        self.assertEqual(rec.returns, [("inner", 0), ("inner", 2), ("coro", 2)])

    def test_async_generator_traced_per_resumption(self):
        # As for a generator in CPython: 'call' when resumed (at the line it resumes at), 'return' when it yields (with the value).
        async def agen():
            yield 1
            yield 2

        async def consume(out):
            async for v in agen():
                out.append(v)

        rec = Recorder(agen)
        out = []
        rec.run(drive, consume(out))
        self.assertEqual(out, [1, 2])
        self.assertEqual(rec.events, [
            ("call", "agen", 0), ("line", "agen", 1), ("return", "agen", 1),
            ("call", "agen", 1), ("line", "agen", 2), ("return", "agen", 2),
            ("call", "agen", 2), ("return", "agen", 2),
        ])
        if is_cli:
            # CPython reports an internal wrapper (async_generator_wrapped_value) of the yielded value instead
            self.assertEqual(rec.returns, [("agen", 1), ("agen", 2), ("agen", None)])

    def test_abandoned_async_generator_leaves_no_frame(self):
        async def agen():
            yield 1
            yield 2

        async def consume(ag):
            async for v in ag:
                break

        def runner():
            before = stack_depth()
            ag = agen()
            drive(consume(ag))
            # The generator is kept alive until tracing ends, so that CPython does not finalize it (PEP 525) while traced.
            return before, stack_depth(), sys._getframe().f_code.co_name, ag

        rec = Recorder(agen)
        before, after, name, ag = rec.run(runner)
        self.assertEqual(after, before)
        self.assertEqual(name, "runner")
        self.assertEqual(rec.events, [("call", "agen", 0), ("line", "agen", 1), ("return", "agen", 1)])

    def test_interleaved_async_generators(self):
        async def g1():
            yield 1
            yield 2

        async def g2():
            yield 10
            yield 20
            yield 30

        async def zip2(a, b, out):
            while True:
                try:
                    x = await a.__anext__()
                    y = await b.__anext__()
                except StopAsyncIteration:
                    break
                out.append((x, y))

        def runner(out):
            before = stack_depth()
            a, b = g1(), g2()
            drive(zip2(a, b, out))
            # The generators are kept alive until tracing ends, so that CPython does not finalize g2 (PEP 525) while traced.
            return before, stack_depth(), (a, b)

        rec = Recorder(g1, g2)
        out = []
        before, after, generators = rec.run(runner, out)
        self.assertEqual(out, [(1, 10), (2, 20)])
        self.assertEqual(after, before)
        self.assertEqual([e for e in rec.events if e[1] == "g1"], [
            ("call", "g1", 0), ("line", "g1", 1), ("return", "g1", 1),
            ("call", "g1", 1), ("line", "g1", 2), ("return", "g1", 2),
            ("call", "g1", 2), ("return", "g1", 2),
        ])
        self.assertEqual([e for e in rec.events if e[1] == "g2"], [
            ("call", "g2", 0), ("line", "g2", 1), ("return", "g2", 1),
            ("call", "g2", 1), ("line", "g2", 2), ("return", "g2", 2),
        ])

    @unittest.skipUnless(is_cli, "awaits a .NET Task")
    def test_resumption_on_another_thread(self):
        # The coroutine suspends on the driving thread and resumes on a thread-pool thread (which has no trace function,
        # as sys.settrace is per thread): its frame must not stay behind on the driving thread.
        from System.Threading.Tasks import Task

        async def coro():
            a = 1
            await Task.Delay(20)
            return a

        def runner():
            before = stack_depth()
            result = drive(coro())
            return result, before, stack_depth(), sys._getframe().f_code.co_name

        rec = Recorder(coro)
        result, before, after, name = rec.run(runner)
        self.assertEqual(result, 1)
        self.assertEqual(after, before)
        self.assertEqual(name, "runner")
        self.assertEqual(rec.events, [("call", "coro", 0), ("line", "coro", 1), ("line", "coro", 2), ("return", "coro", 2)])

    def test_caught_exception_is_reported(self):
        async def coro():
            try:
                raise ValueError()
            except ValueError:
                pass
            return 1

        rec = Recorder(coro)
        self.assertEqual(rec.drive(coro), 1)
        self.assertEqual(rec.events, [
            ("call", "coro", 0), ("line", "coro", 1), ("line", "coro", 2), ("exception", "coro", 2),
            ("line", "coro", 3), ("line", "coro", 4), ("line", "coro", 5), ("return", "coro", 5),
        ])

    def test_escaping_exception_is_reported_once(self):
        async def coro():
            raise KeyError()

        rec = Recorder(coro)
        with self.assertRaises(KeyError):
            rec.drive(coro)
        self.assertEqual(rec.events, [("call", "coro", 0), ("line", "coro", 1), ("exception", "coro", 1), ("return", "coro", 1)])

    def test_tracing_does_not_rerun_exception_handler(self):
        # A handler that leaves its loop iteration early must not run again in a later iteration that does not raise; the handler has no
        # await, so it is only tracing that puts a suspension point (its debug points) into it.
        async def left_by_continue():
            log = []
            for i in range(3):
                try:
                    if i == 0:
                        raise ValueError()
                    log.append(("try", i))
                except ValueError:
                    log.append(("except", i))
                    continue
            return log

        async def left_by_break():
            log = []
            for j in range(2):
                for i in range(2):
                    try:
                        if j == 0:
                            raise ValueError()
                        log.append(("try", j, i))
                    except ValueError:
                        log.append(("except", j, i))
                        break
            return log

        with self.subTest("continue"):
            self.assertEqual(Recorder(left_by_continue).drive(left_by_continue), [("except", 0), ("try", 1), ("try", 2)])
        with self.subTest("break"):
            self.assertEqual(Recorder(left_by_break).drive(left_by_break), [("except", 0, 0), ("try", 1, 0), ("try", 1, 1)])

    def test_trace_function_exception_surfaces_in_body(self):
        class Boom(Exception):
            pass

        log = []

        async def coro():
            try:
                x = 1
            finally:
                log.append("finally")

        def tracer(frame, event, arg):
            if frame.f_code is coro.__code__ and event == "line" and frame.f_lineno == coro.__code__.co_firstlineno + 2:
                raise Boom()
            return tracer

        sys.settrace(tracer)
        try:
            with self.assertRaises(Boom):
                drive(coro())
        finally:
            sys.settrace(None)
        self.assertEqual(log, ["finally"])

    @unittest.skipIf(not is_cli and sys.version_info < (3, 11), "CPython before 3.11 raises a trace function's exception outside the resumed frame")
    def test_trace_function_exception_on_resumption_surfaces_in_async_generator(self):
        # The trace function raises on the 'call' event of the generator's second resumption, right after its first yield: as in CPython,
        # the exception surfaces at that yield, inside the generator, and ends the iteration.
        class Boom(Exception):
            pass

        log = []

        async def agen():
            try:
                yield 1
                log.append("resumed")
                yield 2
            finally:
                log.append("finally")

        async def consume(out):
            async for v in agen():
                out.append(v)

        calls = []

        def tracer(frame, event, arg):
            if frame.f_code is agen.__code__ and event == "call":
                calls.append(event)
                if len(calls) == 2:
                    raise Boom()
            return tracer

        out = []
        sys.settrace(tracer)
        try:
            with self.assertRaises(Boom):
                drive(consume(out))
        finally:
            sys.settrace(None)
        self.assertEqual(out, [1])
        self.assertEqual(log, ["finally"])

    def test_jump_in_coroutine(self):
        # As in a synchronous function, a trace function can set f_lineno in a 'line' event, backward or forward, also over an await.
        # The line jumped to gets no 'line' event.
        async def inner(x):
            return x

        async def coro(out):
            out.append(1)
            out.append(await inner(2))
            out.append(3)
            return out

        cases = [
            # backward
            (3, 1, [1, 2, 1, 2, 3], [
                ("call", "coro", 0), ("line", "coro", 1), ("line", "coro", 2), ("line", "coro", 3),
                ("line", "coro", 2), ("line", "coro", 3), ("line", "coro", 4), ("return", "coro", 4),
            ]),
            # forward
            (1, 3, [3], [
                ("call", "coro", 0), ("line", "coro", 1), ("line", "coro", 4), ("return", "coro", 4),
            ]),
        ]
        for jump_from, jump_to, expected_out, expected_events in cases:
            with self.subTest(jump_from=jump_from, jump_to=jump_to):
                rec = Jumper("line", jump_from, jump_to, coro)
                self.assertEqual(rec.drive(coro, []), expected_out)
                self.assertIs(rec.refused, False)
                self.assertEqual(rec.events, expected_events)

    def test_jump_in_async_generator(self):
        # A jump backward over a yield makes the generator yield again; a jump forward over a yield skips it.
        async def agen(out):
            out.append(1)
            yield 2
            out.append(3)
            yield 4
            out.append(5)

        async def consume(out):
            values = []
            async for v in agen(out):
                values.append(v)
            return values

        cases = [
            # backward, in the second resumption
            (3, 1, [2, 2, 4], [1, 1, 3, 5], [
                ("call", "agen", 0), ("line", "agen", 1), ("line", "agen", 2), ("return", "agen", 2),
                ("call", "agen", 2), ("line", "agen", 3), ("line", "agen", 2), ("return", "agen", 2),
                ("call", "agen", 2), ("line", "agen", 3), ("line", "agen", 4), ("return", "agen", 4),
                ("call", "agen", 4), ("line", "agen", 5), ("return", "agen", 5),
            ]),
            # forward
            (1, 3, [4], [3, 5], [
                ("call", "agen", 0), ("line", "agen", 1), ("line", "agen", 4), ("return", "agen", 4),
                ("call", "agen", 4), ("line", "agen", 5), ("return", "agen", 5),
            ]),
        ]
        for jump_from, jump_to, expected_values, expected_out, expected_events in cases:
            with self.subTest(jump_from=jump_from, jump_to=jump_to):
                rec = Jumper("line", jump_from, jump_to, agen)
                out = []
                self.assertEqual(rec.run(drive, consume(out)), expected_values)
                self.assertEqual(out, expected_out)
                self.assertIs(rec.refused, False)
                self.assertEqual(rec.events, expected_events)

    def test_jump_within_and_out_of_blocks(self):
        # Jumps into the middle of a try body, an except handler, or a loop body that is running resume there; a jump out of a try body
        # does not run its finally block.
        async def try_finally(out):
            try:
                out.append(2)
                out.append(3)
                out.append(4)
            finally:
                out.append(6)
            out.append(7)
            return out

        async def try_except(out):
            try:
                raise KeyError()
            except KeyError:
                out.append(4)
                out.append(5)
            return out

        async def loop(out):
            for i in range(2):
                out.append(i)
                out.append(i * 10)
            return out

        cases = [
            (try_finally, 4, 2, [2, 3, 2, 3, 4, 6, 7]),
            (try_finally, 3, 7, [2, 7]),
            (try_except, 5, 4, [4, 4, 5]),
            (loop, 3, 2, [0, 0, 0, 1, 10]),
        ]
        for coro, jump_from, jump_to, expected_out in cases:
            with self.subTest(coro=coro.__name__, jump_from=jump_from, jump_to=jump_to):
                rec = Jumper("line", jump_from, jump_to, coro)
                self.assertEqual(rec.drive(coro, []), expected_out)
                self.assertIs(rec.refused, False)

    def test_jump_only_from_line_event(self):
        # As in CPython, the 'call' event of a new frame cannot jump, nor can an 'exception' event; the body goes on as it would anyway.
        async def coro(out):
            try:
                out.append(2)
                raise KeyError()
            except KeyError:
                out.append(5)
            return out

        for event, jump_from in (("call", 0), ("exception", 3)):
            with self.subTest(event=event):
                rec = Jumper(event, jump_from, 6, coro)
                self.assertEqual(rec.drive(coro, []), [2, 5])
                self.assertIs(rec.refused, True)

    @unittest.skipUnless(is_cli, "an IronPython limitation: CPython 3.12 and later can jump in the 'call' event of a resumption")
    def test_jump_from_resumption_is_refused(self):
        async def agen():
            yield 1
            yield 2
            yield 3

        async def consume(out):
            async for v in agen():
                out.append(v)

        rec = Jumper("call", 1, 3, agen)
        out = []
        rec.run(drive, consume(out))
        self.assertEqual(out, [1, 2, 3])
        self.assertIs(rec.refused, True)

    def test_coroutine_locals(self):
        # The frame shows the parameters, including those the body does not use, and the local variables, with their current values.
        async def inner(x):
            return x * 2

        async def coro(a, unused):
            total = a
            for i in range(2):
                total += await inner(i)
            return total

        rec = LocalsRecorder({"a", "unused", "total", "i"}, coro)
        self.assertEqual(rec.drive(coro, 1, 2), 3)
        self.assertEqual(rec.events, [
            ("call", "coro", 0, {"a": 1, "unused": 2}),
            ("line", "coro", 1, {"a": 1, "unused": 2}),
            ("line", "coro", 2, {"a": 1, "unused": 2, "total": 1}),
            ("line", "coro", 3, {"a": 1, "unused": 2, "total": 1, "i": 0}),
            ("line", "coro", 2, {"a": 1, "unused": 2, "total": 1, "i": 0}),
            ("line", "coro", 3, {"a": 1, "unused": 2, "total": 1, "i": 1}),
            ("line", "coro", 2, {"a": 1, "unused": 2, "total": 3, "i": 1}),
            ("line", "coro", 4, {"a": 1, "unused": 2, "total": 3, "i": 1}),
            ("return", "coro", 4, {"a": 1, "unused": 2, "total": 3, "i": 1}),
        ])

    def test_async_generator_locals_across_resumptions(self):
        # Each resumption has a frame of its own, which starts with the values the variables had when the generator suspended.
        async def agen(n):
            acc = n
            yield acc
            acc += 1
            yield acc

        async def consume(out):
            async for v in agen(10):
                out.append(v)

        rec = LocalsRecorder({"n", "acc"}, agen)
        out = []
        rec.run(drive, consume(out))
        self.assertEqual(out, [10, 11])
        self.assertEqual(rec.events, [
            ("call", "agen", 0, {"n": 10}),
            ("line", "agen", 1, {"n": 10}),
            ("line", "agen", 2, {"n": 10, "acc": 10}),
            ("return", "agen", 2, {"n": 10, "acc": 10}),
            ("call", "agen", 2, {"n": 10, "acc": 10}),
            ("line", "agen", 3, {"n": 10, "acc": 10}),
            ("line", "agen", 4, {"n": 10, "acc": 11}),
            ("return", "agen", 4, {"n": 10, "acc": 11}),
            ("call", "agen", 4, {"n": 10, "acc": 11}),
            ("return", "agen", 4, {"n": 10, "acc": 11}),
        ])

    def test_exception_variable_is_a_local(self):
        async def coro():
            try:
                raise ValueError(1)
            except ValueError as e:
                return 1

        rec = LocalsRecorder({"e"}, coro)
        self.assertEqual(rec.drive(coro), 1)
        error = [values["e"] for (event, name, line, values) in rec.events if event == "line" and line == 4]
        self.assertEqual(len(error), 1)
        self.assertIsInstance(error[0], ValueError)
        self.assertEqual(error[0].args, (1,))

    def test_setting_local_through_frame(self):
        # A trace function can change a local variable through f_locals of the frame.
        async def coro():
            x = 1
            return x

        def tracer(frame, event, arg):
            if frame.f_code is coro.__code__ and event == "line" and frame.f_lineno == coro.__code__.co_firstlineno + 2:
                frame.f_locals["x"] = 10
            return tracer

        sys.settrace(tracer)
        try:
            result = drive(coro())
        finally:
            sys.settrace(None)
        self.assertEqual(result, 10)

    def test_frame_globals_and_getframe(self):
        # The traced frame, which sys._getframe also gets in the body, has the globals of the module and the locals of the body.
        globals_seen = []

        async def coro(a):
            b = a + 1
            frame = sys._getframe()
            return frame.f_code.co_name, frame.f_locals["a"], frame.f_locals["b"], frame.f_globals is globals()

        def tracer(frame, event, arg):
            if frame.f_code is coro.__code__:
                globals_seen.append(frame.f_globals is globals())
            return tracer

        sys.settrace(tracer)
        try:
            result = drive(coro(1))
        finally:
            sys.settrace(None)
        self.assertEqual(result, ("coro", 1, 2, True))
        self.assertEqual(len(globals_seen), 5)
        self.assertTrue(all(globals_seen))


run_test(__name__)
