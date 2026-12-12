# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

# adding some negative test case coverage for the sys module; we currently don't implement
# some methods---there is a CodePlex work item 1042 to track the real implementation of
# these methods

import os
import sys
import unittest

from iptest import IronPythonTestCase, is_cli, is_mono, path_modifier, run_test, skipUnlessIronPython

class SysTest(IronPythonTestCase):
    def test_dont_write_bytecode(self):
        self.assertEqual(sys.dont_write_bytecode, is_cli)

    @skipUnlessIronPython()
    def test_api_version(self):
        # api_version
        self.assertEqual(sys.api_version, 0)

    def test_settrace(self):
        """TODO: now that sys.settrace has been implemented this test case needs to be fully revisited"""
        # settrace
        self.assertTrue(hasattr(sys, 'settrace'))

        traces = []
        def f(frame, kind, info):
            traces.append(('f', kind, frame.f_code.co_name))
            return g

        def g(frame, kind, info):
            traces.append(('g', kind, frame.f_code.co_name))
            return g_ret

        g_ret = g
        def x():
            abc = 'hello'
            abc = 'next'

        sys.settrace(f)
        x()
        sys.settrace(None)
        self.assertEqual(traces, [('f', 'call', 'x'), ('g', 'line', 'x'), ('g', 'line', 'x'), ('g', 'return', 'x')])

        traces = []
        g_ret = f
        sys.settrace(f)
        x()
        sys.settrace(None)
        self.assertEqual(traces, [('f', 'call', 'x'), ('g', 'line', 'x'), ('f', 'line', 'x'), ('g', 'return', 'x')])

        # verify globals/locals are correct on the frame
        global frameobj
        def f(frame, event, payload):
            global frameobj
            frameobj = frame

        def g(a):
            b = 42

        sys.settrace(f)
        g(32)
        sys.settrace(None)
        self.assertEqual(frameobj.f_locals, {'a': 32, 'b':42})
        self.assertTrue('run_test' in frameobj.f_globals)

        # -X:Tracing should enable tracing of top-level code
        import subprocess
        content = """a = "aaa"
import pdb; pdb.set_trace()
b = "bbb"
c = "ccc"
final = a + b + c
print(final)"""
        fname = 'temp_%d.py' % os.getpid()
        f = open(fname, 'w+')
        try:
            f.write(content)
            f.close()

            p = subprocess.Popen([sys.executable, '-X:Tracing', fname], stdin=subprocess.PIPE, stdout=subprocess.PIPE)
            p.stdin.write(b'n\nn\nn\nn\nn\nn\nn\nn\n')
            #p.stdin.flush()
            out, _ = p.communicate()
            out = [x for x in out.splitlines() if b"<module>" not in x]
            self.assertEqual(out, [b'-> b = "bbb"', b'-> c = "ccc"', b'-> final = a + b + c', b'-> print(final)', b'(Pdb) aaabbbccc', b'--Return--', b'-> print(final)', b'(Pdb) '])
        finally:
            os.unlink(fname)

    def test_call_tracing(self):
        def f(i):
            return i * 2
        def g():
            pass

        # outside of a traceback
        self.assertEqual(10, sys.call_tracing(f, (5, )))

        # inside of a traceback
        log = []
        def thandler(frm, evt, pl):
            if evt == 'call':
                log.append(frm.f_code.co_name)
                if log[-1] == 'g':
                    sys.call_tracing(f, (5, ))
            return thandler

        sys.settrace(thandler)
        g()
        sys.settrace(None)

        self.assertEqual(log, ['g', 'f'])

    @skipUnlessIronPython()
    def test_version(self):
        import re
        # version DEBUG (FileVersion) [TargetFramework on FrameworkDescription (bitness-bit)]
        # for example:
        #     2.7.10a1 DEBUG (2.7.10.0001)
        #     [.NETFramework,Version=v4.5 on .NET Framework 4.8.3752.0 (64-bit)]
        regex = r'[\w.+]+\s*(?: DEBUG)?\s+\([^)]+\)\s+\[[^\]]+ \((?:32|64)-bit\)\]'
        self.assertTrue(re.match(regex, sys.version, re.IGNORECASE) is not None)

    @unittest.skipUnless(sys.platform == "win32", "Windows specific")
    def test_winver(self):
        import re
        #E.g., "2.5"
        self.assertTrue(re.match("^\d\.\d$", sys.winver) != None)

    def test_ps1(self):
        self.assertTrue(not hasattr(sys, "ps1"))

    def test_ps2(self):
        self.assertTrue(not hasattr(sys, "ps2"))

    def test_getsizeof(self):
        '''TODO: revisit'''
        if is_cli:
            self.assertEqual(sys.getsizeof(1), sys.getsizeof(1.0))
        else:
            self.assertTrue(sys.getsizeof(1)>sys.getsizeof(1.0))

    def test_gettrace(self):
        '''TODO: revisit'''
        self.assertEqual(sys.gettrace(), None)

        def temp_func(*args, **kwargs):
            pass

        sys.settrace(temp_func)
        self.assertEqual(sys.gettrace(), temp_func)
        sys.settrace(None)
        self.assertEqual(sys.gettrace(), None)

    def test_cp24381(self):
        # https://github.com/IronLanguages/main/issues/740
        CP24381_MESSAGES = []

        import sys
        orig_sys_trace_func = sys.gettrace()
        cp24381_module = "cp24381_%d" % os.getpid()
        cp24381_file_name = cp24381_module + ".py"

        def f(frame, event, arg):
            # the import machinery (importlib) is Python code too, and is traced as well; keep the events of the module only
            if os.path.basename(frame.f_code.co_filename) == cp24381_file_name:
                CP24381_MESSAGES.extend((event, arg))
            return f

        cp24381_contents  = """
print('a')
print('b')
print('c')

def f():
    print('hi')

f()
"""

        try:
            self.write_to_file(cp24381_file_name, cp24381_contents)
            sys.settrace(f)
            with path_modifier('.'):
                __import__(cp24381_module)
        finally:
            sys.settrace(orig_sys_trace_func)
            sys.modules.pop(cp24381_module, None)
            os.unlink(cp24381_file_name)

        self.assertEqual(CP24381_MESSAGES,
                ['call', None, 'line', None, 'line', None, 'line', None, 'line',
                None, 'line', None, 'call', None, 'line', None, 'return', None,
                'return', None])

    def test_settrace_first_line(self):
        # The first statement of module code gets a 'line' event of its own, as in a function.
        # The 'call' event of module code is on the line of its first statement, as in Python 3.4.
        # CPython changed that later: 3.10 puts it always on line 1, and 3.11 on line 0
        # That line is also the co_firstlineno of module code, which 3.10 and later set to 1.
        check_module_call_line = is_cli or sys.version_info < (3, 10)

        cases = [
            ("x = 1\ny = 2\n",          "exec",   [('call', 1), ('line', 1), ('line', 2), ('return', 2)]),
            ("\n\nx = 1\ny = 2\n",      "exec",   [('call', 3), ('line', 3), ('line', 4), ('return', 4)]),
            ("'doc'\nx = 1\n",          "exec",   [('call', 1), ('line', 1), ('line', 2), ('return', 2)]),
            ("def g(): pass\ng()\n",    "exec",   [('call', 1), ('line', 1), ('line', 2), ('call', 1), ('line', 1), ('return', 1), ('return', 2)]),
            ("1 + 2",                   "eval",   [('call', 1), ('line', 1), ('return', 1)]),
            ("x = 1",                   "single", [('call', 1), ('line', 1), ('return', 1)]),
        ]
        # Before 3.7, CPython folds constants in the peephole optimizer, which places the folded constant
        # on the line of the last operand (here 4); 3.7 moved folding to the AST, keeping the line of the expression.
        if is_cli or sys.version_info >= (3, 7):
            cases.append(("\n\n(1 +\n 2)",  "eval",   [('call', 3), ('line', 3), ('return', 3)]))

        orig_sys_trace_func = sys.gettrace()
        for source, mode, expected in cases:
            events = []
            def f(frame, event, arg):
                if frame.f_code.co_filename == '<traced>':
                    module_call = event == 'call' and frame.f_code.co_name == '<module>'
                    events.append((event, None if module_call and not check_module_call_line else frame.f_lineno))
                return f

            if not check_module_call_line:
                expected = [('call', None)] + expected[1:]

            code = compile(source, '<traced>', mode)
            if check_module_call_line:
                self.assertEqual(code.co_firstlineno, expected[0][1], (source, mode))

            try:
                sys.settrace(f)
                if mode == 'eval':
                    eval(code, {})
                else:
                    exec(code, {})
            finally:
                sys.settrace(orig_sys_trace_func)

            self.assertEqual(events, expected, (source, mode))

    def test_settrace_jump(self):
        # A trace function can set f_lineno to any line of the code, in module code as well as in a function.
        # All the code is compiled under the same file name, since a jump must work in code compiled again under a file name too.
        # The line jumped to gets no 'line' event. The code that jumped still reports its return, with the value returned or
        # None when an exception leaves it, and leaves the frame stack as it found it.
        module = "\n\nout.append(3)\nout.append(4)\n\nout.append(6)\n"
        function = "def g(out):\n\n    out.append(3)\n    out.append(4)\n\n    out.append(6)\n    return 7\nout.append(g(out))\n"
        raising = "def g(out):\n\n    out.append(3)\n    out.append(4)\n\n    raise KeyError(6)\ng(out)\n"
        M = '<module>'
        cases = [
            # backward
            (module, 6, 4, [3, 4, 4, 6], [
                (M, 'call'), (M, 'line', 3), (M, 'line', 4), (M, 'line', 6), (M, 'line', 6), (M, 'return', 6, None),
            ]),
            (function, 6, 4, [3, 4, 4, 6, 7], [
                (M, 'call'), (M, 'line', 1), (M, 'line', 8),
                ('g', 'call'), ('g', 'line', 3), ('g', 'line', 4), ('g', 'line', 6), ('g', 'line', 6), ('g', 'line', 7), ('g', 'return', 7, 7),
                (M, 'return', 8, None),
            ]),
            (raising, 6, 4, [3, 4, 4, KeyError], [
                (M, 'call'), (M, 'line', 1), (M, 'line', 7),
                ('g', 'call'), ('g', 'line', 3), ('g', 'line', 4), ('g', 'line', 6), ('g', 'line', 6), ('g', 'exception', 6, KeyError), ('g', 'return', 6, None),
                (M, 'exception', 7, KeyError), (M, 'return', 7, None),
            ]),
            # forward
            (module, 3, 6, [6], [
                (M, 'call'), (M, 'line', 3), (M, 'return', 6, None),
            ]),
            (function, 3, 6, [6, 7], [
                (M, 'call'), (M, 'line', 1), (M, 'line', 8),
                ('g', 'call'), ('g', 'line', 3), ('g', 'line', 7), ('g', 'return', 7, 7),
                (M, 'return', 8, None),
            ]),
            (raising, 3, 6, [KeyError], [
                (M, 'call'), (M, 'line', 1), (M, 'line', 7),
                ('g', 'call'), ('g', 'line', 3), ('g', 'exception', 6, KeyError), ('g', 'return', 6, None),
                (M, 'exception', 7, KeyError), (M, 'return', 7, None),
            ]),
        ]

        orig_sys_trace_func = sys.gettrace()
        for source, jump_from, jump_to, expected_out, expected_events in cases:
            jumped = False
            events = []
            def f(frame, event, arg):
                nonlocal jumped
                if frame.f_code.co_filename == '<traced>':
                    # test_settrace_first_line checks the line of 'call' events, which differs between versions for module code
                    event_info = (frame.f_code.co_name, event)
                    if event != 'call':
                        event_info += (frame.f_lineno,)
                    if event in ('return', 'exception'):
                        event_info += (arg[0] if event == 'exception' else arg,)
                    events.append(event_info)

                    if event == 'line' and frame.f_lineno == jump_from and not jumped:
                        jumped = True
                        frame.f_lineno = jump_to
                return f

            out = []
            code = compile(source, '<traced>', 'exec')
            try:
                sys.settrace(f)
                exec(code, {'out': out})
            except KeyError:
                out.append(KeyError)
            finally:
                sys.settrace(orig_sys_trace_func)

            self.assertEqual(out, expected_out, (source, jump_from, jump_to))
            self.assertEqual(events, expected_events, (source, jump_from, jump_to))
            self.assertEqual(sys._getframe(0).f_code.co_name, 'test_settrace_jump', (source, jump_from, jump_to))

    def test_settrace_jump_after_settrace(self):
        # A frame can still jump when sys.settrace was called while it runs (as pdb's set_trace does),
        # and when the trace function has just removed itself
        def tracer(frame, event, arg):
            if event == 'line' and frame.f_code in (retrace.__code__, untrace.__code__):
                first = frame.f_code.co_firstlineno
                if frame.f_lineno == first + 3:     # x = 2
                    if frame.f_code is untrace.__code__:
                        sys.settrace(None)
                    frame.f_lineno = first + 4      # skip it
            return tracer

        def retrace():
            sys.settrace(tracer)
            x = 1
            x = 2
            return x

        def untrace():
            x = 0
            x = 1
            x = 2
            return x

        orig_sys_trace_func = sys.gettrace()
        for f in (retrace, untrace):
            sys.settrace(tracer)
            try:
                result = f()
            finally:
                sys.settrace(orig_sys_trace_func)
            self.assertEqual(result, 1, f.__name__)

    def test_settrace_jump_nested(self):
        # With events handled in a nested way, through sys.call_tracing, a jump never moves another frame than the one requested
        def f(depth, out):
            out.append(1)   # +1
            out.append(2)   # +2
            out.append(3)   # +3
            return out

        first = f.__code__.co_firstlineno

        def run(jump_event):
            state = {}
            def tracer(frame, event, arg):
                if frame.f_code is f.__code__:
                    depth = frame.f_locals['depth']
                    if event == 'line' and depth == 0 and frame.f_lineno == first + 1 and 'outer' not in state:
                        state['outer'] = frame
                        state['inner'] = sys.call_tracing(f, (1, []))
                    elif event == jump_event and depth == 1 and 'jump' not in state:
                        # the outer frame in a 'line' event of the inner one, the inner frame in its own 'return' event
                        target = state['outer'] if event == 'line' else frame
                        try:
                            target.f_lineno = first + 3
                            state['jump'] = 'accepted'
                        except ValueError:
                            state['jump'] = 'rejected'
                return tracer

            orig_sys_trace_func = sys.gettrace()
            sys.settrace(tracer)
            try:
                outer = f(0, [])
            finally:
                sys.settrace(orig_sys_trace_func)
            return state['jump'], state['inner'], outer

        jump, inner, outer = run('line')
        self.assertEqual(inner, [1, 2, 3])
        if is_cli:
            # only the frame of the innermost event can jump, since the DLR moves that frame
            self.assertEqual((jump, outer), ('rejected', [1, 2, 3]))
        else:
            self.assertEqual((jump, outer), ('accepted', [3]))

        self.assertEqual(run('return'), ('rejected', [1, 2, 3], [1, 2, 3]))

    def test_settrace_stopped_in_traced_code(self):
        # Code first called while tracing can still raise and handle an exception after tracing stops in it
        def f():
            sys.settrace(None)
            try:
                raise ValueError
            except ValueError:
                return 'handled'

        orig_sys_trace_func = sys.gettrace()
        sys.settrace(lambda *args: None)
        try:
            self.assertEqual(f(), 'handled')
        finally:
            sys.settrace(orig_sys_trace_func)

    def test_cp30130(self):
        def f(frame, event, arg):
            if event == 'exception':
                    global ex
                    ex = arg
            return f

        sys.settrace(f)

        def g():
            raise Exception()

        try:
            g()
        except:
            pass

        exc_type = ex[0]
        exc_value = ex[1]
        tb_value = ex[2]

        import traceback
        self.assertTrue(''.join(traceback.format_exception(exc_type, exc_value, tb_value)).find('line') != -1)

        sys.settrace(None)

    def test_class_body_after_settrace_none(self):
        """A class body that has only run traced still runs after sys.settrace(None)."""
        def f():
            class Boom(Exception): pass
            return Boom

        sys.settrace(lambda *args: None)
        try:
            f()
        finally:
            sys.settrace(None)
        # Before the fix, this failed (intermittently) with a TypeError about a Func`2[PythonFunction,Object] cast:
        # sys.settrace(None) gave the class body a function's call target.
        self.assertTrue(issubclass(f(), Exception))

    @skipUnlessIronPython()
    def test_settrace_function_Xdebug(self):
        """With -X:Debug, a function defined while tracing is on is traced."""
        import subprocess
        code = """import sys
events = []
def tracer(frame, event, arg):
    events.append((event, frame.f_code.co_name))
    return tracer
sys.settrace(tracer)
def f():
    return 1
f()
sys.settrace(None)
print(('call', 'f') in events)
"""
        # Before PR #2118, defining f under -X:Debug gave it its normal (untraced) delegate, even with tracing on.
        out = subprocess.check_output([sys.executable, '-X:Debug', '-c', code])
        self.assertEqual(out.strip(), b'True')

    def test_settrace_no_frames(self):
        # A traced function that calls sys.settrace(None) leaves no frames behind on the frame stack
        def stop():
            sys.settrace(None)
        def f():
            stop()

        sys.settrace(lambda *args: None)
        try:
            f()
        finally:
            sys.settrace(None)
        self.assertEqual(sys._getframe(0).f_code.co_name, 'test_settrace_no_frames')

    def test_no_trace_events_after_settrace_none(self):
        # After sys.settrace(None), no trace events are delivered, not even to frames that have a local trace function,
        # also while another thread is still being traced
        import threading
        events = []
        def tracer(frame, event, arg):
            events.append((event, frame.f_code.co_name))
            return tracer
        def stop():
            sys.settrace(None)
        def f():
            stop()
            return 1

        traced, finished = threading.Event(), threading.Event()
        def other():
            sys.settrace(lambda *args: None)
            traced.set()
            finished.wait()
            sys.settrace(None)
        thread = threading.Thread(target=other)
        thread.start()
        traced.wait()
        sys.settrace(tracer)
        try:
            f()
        finally:
            sys.settrace(None)
            finished.set()
            thread.join()
        self.assertEqual(events, [('call', 'f'), ('line', 'f'), ('call', 'stop'), ('line', 'stop')])

    def test_settrace_f_back(self):
        # The frame of a traced function called from code that is not traced has the frame of that code as f_back
        def g():
            return sys._getframe(0).f_back

        sys.settrace(lambda *args: None)
        try:
            back = g()
        finally:
            sys.settrace(None)
        self.assertIs(back, sys._getframe(0))

    def test_settrace_exec_f_back(self):
        # Code run by exec while tracing is on has a single frame, whose f_back is the frame that called exec
        ns = {'sys': sys}
        sys.settrace(lambda *args: None)
        try:
            exec("back = sys._getframe(0).f_back", ns)
        finally:
            sys.settrace(None)
        self.assertIs(ns['back'], sys._getframe(0))

    def test_eval_frame(self):
        # Code run by eval has a frame of its own, whose f_back is the frame that called eval
        def depth():
            n, f = 0, sys._getframe(1)
            while f:
                n, f = n + 1, f.f_back
            return n

        before = depth()
        frame = eval("sys._getframe(0)", {'sys': sys})
        self.assertEqual(frame.f_code.co_filename, "<string>")
        self.assertEqual(frame.f_back.f_code.co_name, "test_eval_frame")
        self.assertEqual(eval("depth()", {'depth': depth}), before + 1)
        self.assertEqual(eval("eval('depth()', {'depth': depth})", {'depth': depth}), before + 2)
        self.assertEqual(depth(), before)

        with self.assertRaises(ZeroDivisionError):
            eval("1/0")
        self.assertEqual(depth(), before)

        sys.settrace(lambda *args: None)
        try:
            self.assertEqual(eval("depth()", {'depth': depth}), before + 1)
        finally:
            sys.settrace(None)
        self.assertEqual(depth(), before)

    def test_exec_frame(self):
        # Code run by exec has a frame of its own, whose f_back is the frame that called exec
        ns = {'sys': sys}
        exec("frame = sys._getframe(0)", ns)
        self.assertEqual(ns['frame'].f_code.co_filename, "<string>")
        self.assertEqual(ns['frame'].f_back.f_code.co_name, "test_exec_frame")

        # The code object of a function has a single frame too
        exec("def f():\n    global frame\n    frame = sys._getframe(0)\n", ns)
        exec(ns['f'].__code__, ns)
        self.assertIs(ns['frame'].f_code, ns['f'].__code__)
        self.assertEqual(ns['frame'].f_back.f_code.co_name, "test_exec_frame")

        sys.settrace(lambda *args: None)
        try:
            exec(ns['f'].__code__, ns)
        finally:
            sys.settrace(None)
        self.assertIs(ns['frame'].f_code, ns['f'].__code__)
        self.assertEqual(ns['frame'].f_back.f_code.co_name, "test_exec_frame")

    def test_def_frame(self):
        # A def statement can run Python code (decorators, default values, annotations), so the code running it has a frame,
        # whether called directly, through exec or through eval
        names = []
        def probe(*args):
            names.append(sys._getframe(1).f_code.co_name)
            return args[0] if args else None

        ns = {'probe': probe}
        exec("def with_default():\n    def inner(x=probe()): pass\n"
             "def decorated():\n    @probe\n    def inner(): pass\n"
             "def annotated():\n    def inner(x: probe()): pass\n", ns)
        for name in ('with_default', 'decorated', 'annotated'):
            f = ns[name]
            f()
            exec(f.__code__, ns)
            eval(f.__code__, ns)
        exec("class C:\n    def m(self, x=probe()): pass\n", ns)
        self.assertEqual(names, ['with_default'] * 3 + ['decorated'] * 3 + ['annotated'] * 3 + ['C'])

    def test_settrace_callback_frames(self):
        # Code run by the trace function is not traced, but it has frames, as does the trace function itself
        def depth():
            n, f = 0, sys._getframe(1)
            while f:
                n, f = n + 1, f.f_back
            return n

        def g():
            return sys._getframe(0).f_code.co_name

        def traced():
            pass

        events = []
        results = {}
        def tracer(frame, event, arg):
            events.append((event, frame.f_code.co_name))
            if event == 'call' and frame.f_code.co_name == 'traced' and not results:
                results['tracer'] = sys._getframe(0).f_code.co_name
                results['tracer f_back'] = sys._getframe(1).f_code.co_name
                results['function'] = g()
                results['eval'] = eval("sys._getframe(0)", {'sys': sys}).f_code.co_filename
                ns = {'sys': sys}
                exec("frame = sys._getframe(0)", ns)
                results['exec'] = ns['frame'].f_code.co_filename
            return None

        before = depth()
        sys.settrace(tracer)
        try:
            traced()
        finally:
            sys.settrace(None)
        self.assertEqual(depth(), before)

        self.assertEqual(results, {'tracer': 'tracer', 'tracer f_back': 'traced', 'function': 'g', 'eval': '<string>', 'exec': '<string>'})
        self.assertNotIn(('call', 'g'), events)

    @skipUnlessIronPython()
    def test_settrace_Xtracing_module_frame(self):
        # With -X:Tracing, the main module has a single frame
        import subprocess
        code = "import traceback\ndef g():\n    return [entry[2] for entry in traceback.extract_stack()]\nprint(g())\n"
        out = subprocess.check_output([sys.executable, '-X:Tracing', '-c', code])
        self.assertEqual(out.strip(), b"['<module>', 'g']")

    def test_settrace_f_builtins(self):
        # The frame of a traced function has the same builtins as the frame of code that is not traced
        import builtins
        def g():
            return sys._getframe(0).f_builtins

        sys.settrace(lambda *args: None)
        try:
            traced = g()
        finally:
            sys.settrace(None)
        self.assertIs(traced, builtins.__dict__)
        self.assertIs(sys._getframe(0).f_builtins, builtins.__dict__)

    @skipUnlessIronPython()
    @unittest.expectedFailure # dummy getrefcount removed in https://github.com/IronLanguages/ironpython3/pull/577
    def test_getrefcount(self):
        import warnings
        self.assertTrue(hasattr(sys, 'getrefcount'))

        with warnings.catch_warnings(record=True) as w:
            count = sys.getrefcount(None)

        self.assertNotEqual(0, count)
        self.assertTrue(w)
        self.assertTrue('dummy result' in str(w[0].message))

    def test_builtin_module_names(self):
        ''' Validate properly sorted module names for issue #875
            See issue https://github.com/IronLanguages/ironpython3/issues/875 for full details '''
        self.assertTrue(sys.builtin_module_names == tuple(sorted(sys.builtin_module_names)))

    def test_setrecursionlimit_existing_function(self):
        # Setting a recursion limit is enforced also for functions that were already called before
        # (in a new process, where IronPython enforces no limit by default)
        import subprocess
        code = """import sys
def f(n):
    return f(n - 1) if n else 0
f(10)
sys.setrecursionlimit(50)
try:
    f(100)
    print(False)
except RecursionError:
    print(True)
"""
        out = subprocess.check_output([sys.executable, '-c', code])
        self.assertEqual(out.strip(), b'True')

    @skipUnlessIronPython()
    def test_setrecursionlimit_light_throw_target(self):
        import subprocess
        code = """import sys
import time
from System.Threading import Thread, ThreadStart

def f(n, boom):
    try:
        if n == 0:
            if boom:
                raise ZeroDivisionError
            return 0
        return f(n - 1, boom)
    except KeyError:
        return -1

sys.setrecursionlimit(200)
for _ in range(40):
    try:
        f(2, True)
    except ZeroDivisionError:
        pass
time.sleep(3)

out = []
def run():
    try:
        eval("f(1000000, False)")
        out.append(False)
    except RecursionError:
        out.append(True)

t = Thread(ThreadStart(run), 256 * 1024)
t.Start()
t.Join()
print(out[0])
"""
        out = subprocess.check_output([sys.executable, '-c', code])
        self.assertEqual(out.strip(), b'True')

    @skipUnlessIronPython()
    @unittest.skipIf(is_mono, 'EnsureSufficientExecutionStack does not detect the small stack on Mono')
    def test_setrecursionlimit_small_stack(self):
        import subprocess
        code = """import sys
from System.Threading import Thread, ThreadStart
sys.setrecursionlimit(10000000)
def f(n):
    return f(n + 1) + 1
def run():
    try:
        f(0)
        print(False)
    except RecursionError:
        print(True)
t = Thread(ThreadStart(run), 512 * 1024)
t.Start()
t.Join()
"""
        out = subprocess.check_output([sys.executable, '-c', code])
        self.assertEqual(out.strip(), b'True')

run_test(__name__)
