# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

import sqlite3
import unittest

from iptest import run_test

class Sqlite3Test(unittest.TestCase):
    def test_isolation_level_none(self):
        con = sqlite3.connect(":memory:", isolation_level=None)
        self.assertIsNone(con.isolation_level)
        con.execute("CREATE TABLE t (x)")
        con.execute("INSERT INTO t VALUES (1)")
        self.assertFalse(con.in_transaction)
        con.close()

        con = sqlite3.connect(":memory:")
        self.assertEqual(con.isolation_level, "")
        con.close()

    def test_explicit_transaction(self):
        con = sqlite3.connect(":memory:", isolation_level=None)
        con.execute("CREATE TABLE t (x)")
        con.execute("BEGIN")
        self.assertTrue(con.in_transaction)
        con.execute("INSERT INTO t VALUES (1)")
        con.execute("COMMIT")
        self.assertFalse(con.in_transaction)

        con.execute("BEGIN")
        con.execute("INSERT INTO t VALUES (2)")
        con.rollback()
        self.assertFalse(con.in_transaction)
        self.assertEqual(con.execute("SELECT x FROM t").fetchall(), [(1,)])
        con.close()

    def test_commit_after_explicit_begin(self):
        con = sqlite3.connect(":memory:")
        con.execute("CREATE TABLE t (x)")
        con.execute("BEGIN")
        con.execute("INSERT INTO t VALUES (1)")
        con.commit()
        self.assertFalse(con.in_transaction)

        # a commit that did nothing would make this BEGIN fail
        con.execute("BEGIN")
        con.execute("INSERT INTO t VALUES (2)")
        con.commit()
        self.assertEqual(con.execute("SELECT x FROM t").fetchall(), [(1,), (2,)])
        con.close()

    def test_implicit_transaction(self):
        con = sqlite3.connect(":memory:")
        con.execute("CREATE TABLE t (x)")
        self.assertFalse(con.in_transaction)
        con.execute("INSERT INTO t VALUES (1)")
        self.assertTrue(con.in_transaction)
        con.commit()
        self.assertFalse(con.in_transaction)
        con.close()

run_test(__name__)
