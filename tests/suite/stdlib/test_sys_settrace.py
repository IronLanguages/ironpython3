# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

##
## Run selected tests from test_sys_settrace from StdLib
##

import sys

from iptest import is_ironpython, is_netcoreapp, generate_suite, run_test

import test.test_sys_settrace

if is_ironpython:
    # asyncio's _UnixSelectorEventLoop.close calls sys.is_finalizing, so without it every async jump test fails on POSIX in loop.close
    if hasattr(sys, 'is_finalizing'):
        raise AssertionError("sys.is_finalizing is now defined by IronPython: remove this stand-in")
    sys.is_finalizing = lambda: False

def load_tests(loader, standard_tests, pattern):
    tests = loader.loadTestsFromModule(test.test_sys_settrace, pattern=pattern)

    if is_ironpython:
        failing_tests = [
            test.test_sys_settrace.TraceTestCase('test_10_ireturn'), # CPython 3.4 reports the return on the line of `else: pass`, which its bytecode ends the if statement with
            test.test_sys_settrace.TraceTestCase('test_13_genexp'), # the generator abandoned by any() is closed by the garbage collector, not at once by reference counting
        ]
        if sys.version_info >= (3, 6):
            failing_tests += [
                # f_lineno doesn't reject jumps into or between with and try blocks: ValueError not raised
                test.test_sys_settrace.JumpTestCase('test_no_jump_backwards_into_try_except_block'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_backwards_into_try_finally_block'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_backwards_into_with_block'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_between_except_blocks_2'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_between_with_blocks'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_forwards_into_try_except_block'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_forwards_into_try_finally_block'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_forwards_into_with_block'),
                # f_lineno doesn't check the event type: jumps from 'call' and 'exception' events are allowed, 'return' and yield give a different message
                test.test_sys_settrace.JumpTestCase('test_no_jump_from_call'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_from_exception_event'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_from_return_event'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_from_yield'),
                # jumping past a line in a finally block loses the pending exception: ZeroDivisionError not raised
                test.test_sys_settrace.JumpTestCase('test_jump_in_nested_finally_2'),
                test.test_sys_settrace.JumpTestCase('test_jump_in_nested_finally_3'),
                test.test_sys_settrace.JumpTestCase('test_jump_out_of_with_assignment'), # no line event for the `as x:` continuation line, so the jump never happens
                # a forward jump out of an async with block lands back on the async with line, which enters it again
                test.test_sys_settrace.JumpTestCase('test_jump_forwards_out_of_async_with_block'),
                test.test_sys_settrace.JumpTestCase('test_jump_out_of_async_with_block_within_finally_block'),
                test.test_sys_settrace.JumpTestCase('test_jump_out_of_async_with_block_within_for_block'),
                test.test_sys_settrace.JumpTestCase('test_jump_out_of_async_with_block_within_with_block'),
                test.test_sys_settrace.JumpTestCase('test_jump_out_of_async_with_assignment'), # no line event for the `as x:` continuation line, so the jump never happens
                # f_lineno doesn't reject jumps into or between async with and async for blocks: ValueError not raised
                test.test_sys_settrace.JumpTestCase('test_no_jump_backwards_into_async_for_block'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_backwards_into_async_with_block'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_between_async_with_blocks'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_forwards_into_async_for_block'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_forwards_into_async_with_block'),
                test.test_sys_settrace.JumpTestCase('test_no_jump_into_async_for_block_before_else'),
                # f_lineno refuses jumps that CPython allows
                test.test_sys_settrace.JumpTestCase('test_jump_across_async_with'), # async with is a try/finally: "can't jump into 'finally block'"
                test.test_sys_settrace.JumpTestCase('test_jump_out_of_async_for_block_backwards'), # "can't jump into 'for loop'"
                test.test_sys_settrace.JumpTestCase('test_jump_out_of_async_for_block_forwards'), # "can't jump into 'for loop'"
            ]
            if not is_netcoreapp:
                failing_tests += [
                    # any jump in a coroutine crashes with IndexError (without FEATURE_NET_ASYNC)
                    test.test_sys_settrace.JumpTestCase('test_jump_backwards_out_of_async_with_block'),
                    test.test_sys_settrace.JumpTestCase('test_jump_over_async_for_block_before_else'),
                ]

        skip_tests = []

        return generate_suite(tests, failing_tests, skip_tests)

    else:
        return tests

run_test(__name__)
