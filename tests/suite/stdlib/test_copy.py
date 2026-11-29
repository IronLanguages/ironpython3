# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

##
## Run selected tests from test_copy from StdLib
##

import sys

from iptest import is_ironpython, generate_suite, run_test

import test.test_copy

def load_tests(loader, standard_tests, pattern):
    tests = loader.loadTestsFromModule(test.test_copy, pattern=pattern)

    if is_ironpython:
        failing_tests = []

        if sys.version_info >= (3, 6):
            failing_tests += [
                test.test_copy.TestCopy('test_copy_inst_getnewargs_ex'), # TypeError: __new__() takes exactly 1 argument (1 given)
                test.test_copy.TestCopy('test_deepcopy_inst_getnewargs_ex'), # TypeError: __new__() takes exactly 1 argument (1 given)
                test.test_copy.TestCopy('test_deepcopy_range'), # range converts int subclasses to int, like CPython 3.10+
            ]

        skip_tests = [
            # relies on refcounting to drop the weak dict entries
            test.test_copy.TestCopy('test_copy_weakkeydict'),
            test.test_copy.TestCopy('test_copy_weakvaluedict'),
            test.test_copy.TestCopy('test_deepcopy_weakkeydict'),
            test.test_copy.TestCopy('test_deepcopy_weakvaluedict'),
        ]

        return generate_suite(tests, failing_tests, skip_tests)

    else:
        return tests

run_test(__name__)
