# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

##
## Run selected tests from sqlite3.test from StdLib
##

import sys

from iptest import is_ironpython, generate_suite, run_test, is_windows

import sqlite3.test.dbapi
import sqlite3.test.dump
import sqlite3.test.factory
import sqlite3.test.hooks
import sqlite3.test.regression
import sqlite3.test.transactions
import sqlite3.test.types
import sqlite3.test.userfunctions

import test.test_sqlite

def load_tests(loader, standard_tests, pattern):
    tests = loader.loadTestsFromModule(test.test_sqlite, pattern=pattern)

    if is_ironpython:
        failing_tests = [
            sqlite3.test.dbapi.CursorTests('CheckExecuteDictMapping_Mapping'),
            sqlite3.test.dbapi.CursorTests('CheckExecuteManyIterator'),
            sqlite3.test.dbapi.CursorTests('CheckExecuteParamSequence'),
            sqlite3.test.dbapi.CursorTests('CheckExecuteTooMuchSql'),
            sqlite3.test.dbapi.ExtensionTests('CheckScriptSyntaxError'),
            sqlite3.test.dbapi.ClosedConTests('CheckClosedCall'),
            sqlite3.test.dbapi.ClosedCurTests('CheckClosed'),
            sqlite3.test.factory.CursorFactoryTests('CheckIsInstance'),
            sqlite3.test.factory.RowFactoryTestsBackwardsCompat('CheckIsProducedByFactory'),
            sqlite3.test.factory.RowFactoryTests('CheckSqliteRowAsSequence'),
            sqlite3.test.factory.RowFactoryTests('CheckSqliteRowIndex'),
            sqlite3.test.factory.TextFactoryTests('CheckString'),
            sqlite3.test.factory.TextFactoryTestsWithEmbeddedZeroBytes('CheckBytearray'),
            sqlite3.test.factory.TextFactoryTestsWithEmbeddedZeroBytes('CheckBytes'),
            sqlite3.test.factory.TextFactoryTestsWithEmbeddedZeroBytes('CheckCustom'),
            sqlite3.test.regression.RegressionTests('CheckConnectionCall'),
            sqlite3.test.regression.RegressionTests('CheckConnectionConstructorCallCheck'),
            sqlite3.test.regression.RegressionTests('CheckCursorConstructorCallCheck'),
            sqlite3.test.regression.RegressionTests('CheckCursorRegistration'),
            sqlite3.test.regression.RegressionTests('CheckErrorMsgDecodeError'),
            sqlite3.test.regression.RegressionTests('CheckNullCharacter'),
            sqlite3.test.regression.RegressionTests('CheckRecursiveCursorUse'),
            sqlite3.test.regression.RegressionTests('CheckStrSubclass'),
            sqlite3.test.regression.RegressionTests('CheckTypeMapUsage'),
            sqlite3.test.transactions.TransactionTests('CheckRollbackCursorConsistency'),
            sqlite3.test.types.ObjectAdaptationTests('CheckCasterIsUsed'),
        ]
        if sys.version_info < (3, 6):
            failing_tests += [
                sqlite3.test.regression.RegressionTests('CheckSetDict'),
            ]
        if sys.version_info >= (3, 6):
            failing_tests += [
                sqlite3.test.dbapi.CursorTests('CheckExecuteNonIterable'),
                sqlite3.test.dbapi.CursorTests('CheckLastRowIDOnReplace'),
                sqlite3.test.dbapi.ExtensionTests('CheckCursorExecutescriptAsBytes'),
                sqlite3.test.factory.CursorFactoryTests('CheckInvalidFactory'),
                sqlite3.test.factory.RowFactoryTests('CheckFakeCursorClass'),
                sqlite3.test.factory.RowFactoryTests('CheckSqliteRowSlice'),
                sqlite3.test.hooks.CollationTests('CheckCreateCollationBadUpper'),
                sqlite3.test.regression.RegressionTests('CheckBpo31770'),
                sqlite3.test.regression.RegressionTests('CheckSetIsolationLevel'),
                sqlite3.test.regression.UnhashableCallbacksTestCase('test_progress_handler'),
                sqlite3.test.regression.UnhashableCallbacksTestCase('test_func'),
                sqlite3.test.regression.UnhashableCallbacksTestCase('test_authorizer'),
                sqlite3.test.regression.UnhashableCallbacksTestCase('test_aggr'),
                sqlite3.test.transactions.TransactionTests('CheckDMLDoesNotAutoCommitBefore'),
                sqlite3.test.transactions.TransactionalDDL('CheckImmediateTransactionalDDL'),
                sqlite3.test.transactions.TransactionalDDL('CheckTransactionalDDL'),
            ]

        skip_tests = [
            sqlite3.test.factory.ConnectionFactoryTests('CheckIsInstance'),
        ]
        if is_windows:
            skip_tests += [
                sqlite3.test.dbapi.ConnectionTests('CheckOpenUri'), # the connection is still open when the file is deleted, until it is collected
            ]

        return generate_suite(tests, failing_tests, skip_tests)

    else:
        return tests

run_test(__name__)
