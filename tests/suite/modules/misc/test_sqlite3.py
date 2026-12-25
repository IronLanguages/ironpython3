# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

import sqlite3
import unittest

from iptest import run_test

class Point:
    def __init__(self, x, y):
        self.x, self.y = x, y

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

    def test_adapt(self):
        for value in (1, "x", object()):
            with self.assertRaisesRegex(sqlite3.ProgrammingError, "can't adapt"):
                sqlite3.adapt(value)

        obj = object()
        self.assertEqual(sqlite3.adapt(obj, sqlite3.PrepareProtocol, "alt"), "alt")
        self.assertIsNone(sqlite3.adapt(obj, sqlite3.PrepareProtocol, None))

        sqlite3.register_adapter(Point, lambda p: "%s;%s" % (p.x, p.y))
        try:
            self.assertEqual(sqlite3.adapt(Point(1, 2)), "1;2")
            con = sqlite3.connect(":memory:")
            self.assertEqual(con.execute("SELECT ?", (Point(3, 4),)).fetchone(), ("3;4",))
            con.close()
        finally:
            del sqlite3.adapters[(Point, sqlite3.PrepareProtocol)]

    def test_adapt_protocols(self):
        class Conform:
            def __conform__(self, proto):
                return "conformed" if proto is sqlite3.PrepareProtocol else None

        class Proto:
            @staticmethod
            def __adapt__(obj):
                return "adapted"

        self.assertEqual(sqlite3.adapt(Conform()), "conformed")
        self.assertEqual(sqlite3.adapt(object(), Proto), "adapted")

        # a TypeError means that the object cannot be adapted, other errors propagate
        class TypeErrorConform:
            def __conform__(self, proto):
                raise TypeError

        class ValueErrorConform:
            def __conform__(self, proto):
                raise ValueError

        with self.assertRaisesRegex(sqlite3.ProgrammingError, "can't adapt"):
            sqlite3.adapt(TypeErrorConform())
        self.assertRaises(ValueError, sqlite3.adapt, ValueErrorConform())

    def test_converter_input(self):
        con = sqlite3.connect(":memory:", detect_types=sqlite3.PARSE_DECLTYPES)
        sqlite3.register_converter("ipytest", lambda b: b)
        try:
            con.execute("CREATE TABLE t (x ipytest)")
            for value in ("é€", 12, 1.5, b"\x00\xff", "", b"", None):
                con.execute("INSERT INTO t VALUES (?)", (value,))
            self.assertEqual([x for x, in con.execute("SELECT x FROM t")],
                             ["é€".encode("utf-8"), b"12", b"1.5", b"\x00\xff", None, None, None])
        finally:
            del sqlite3.converters["IPYTEST"]
            con.close()

    def test_bind_buffers(self):
        con = sqlite3.connect(":memory:")
        con.execute("CREATE TABLE t (x)")
        for value in (b"a", bytearray(b"b"), memoryview(b"c")):
            con.execute("INSERT INTO t VALUES (?)", (value,))
        self.assertEqual(con.execute("SELECT x, typeof(x) FROM t").fetchall(),
                         [(b"a", "blob"), (b"b", "blob"), (b"c", "blob")])
        con.close()

    def test_compound_select_limit(self):
        con = sqlite3.connect(":memory:")
        sql = " UNION ALL ".join("SELECT %d" % i for i in range(500))
        self.assertEqual(len(con.execute(sql).fetchall()), 500)
        sql += " UNION ALL SELECT 500"
        with self.assertRaisesRegex(sqlite3.OperationalError, "too many terms in compound SELECT"):
            con.execute(sql)
        con.close()

run_test(__name__)
