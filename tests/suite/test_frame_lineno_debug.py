# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

"""
Run the tests of test_frame_lineno in debug mode, which compiles the code with debug symbols.

The manifest runs this file with -X Debug, and test_frame_lineno itself with -X NoAdaptiveCompilation.
"""

from iptest import run_test

from test_frame_lineno import *

run_test(__name__)
