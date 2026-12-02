# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

##
## Run selected tests from test_unicodedata from StdLib
##

import sys

from iptest import is_ironpython, is_mono, generate_suite, run_test

import test.test_unicodedata

def load_tests(loader, standard_tests, pattern):
    tests = loader.loadTestsFromModule(test.test_unicodedata, pattern=pattern)

    if is_ironpython:
        failing_tests = [
            test.test_unicodedata.UnicodeMethodsTest('test_method_checksum'), # str methods use .NET character data
            test.test_unicodedata.UnicodeMiscTest('test_bug_4971'), # str.title uses uppercase instead of titlecase
            test.test_unicodedata.UnicodeMiscTest('test_failed_import_during_compiling'), # \N{...} doesn't need the unicodedata module
            test.test_unicodedata.UnicodeMiscTest('test_linebreak_7643'), # str.splitlines only splits on CR, LF and U+2028
        ]
        if is_mono:
            failing_tests += [
                test.test_unicodedata.UnicodeFunctionsTest('test_pr29'), # Mono's String.Normalize composes across a blocked combining mark
            ]
        if sys.version_info < (3, 6):
            failing_tests += [
                test.test_unicodedata.UnicodeFunctionsTest('test_function_checksum'), # database is Unicode 9.0.0
            ]

        skip_tests = []

        return generate_suite(tests, failing_tests, skip_tests)

    else:
        return tests

run_test(__name__)
