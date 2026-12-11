# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

import os
import sqlite3
import threading
import unittest

from iptest import is_cli, run_test

if is_cli:
    from System import GC, WeakReference

def collect():
    for _ in range(3):
        GC.Collect()
        GC.WaitForPendingFinalizers()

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

@unittest.skipUnless(is_cli, "uses the .NET garbage collector")
class Sqlite3LifetimeTest(unittest.TestCase):
    """The native handles and the callbacks of connections that are not closed."""

    def setUp(self):
        self.path = "test_sqlite3_lifetime_%d.db" % os.getpid()
        con = sqlite3.connect(self.path)
        con.executescript("CREATE TABLE t (x); INSERT INTO t VALUES (1); INSERT INTO t VALUES (2); INSERT INTO t VALUES (3);")
        con.close()

    def tearDown(self):
        collect()
        os.remove(self.path)

    def assertCollected(self, register):
        refs = []
        def make():
            con = sqlite3.connect(self.path)
            register(con)
            refs.append(WeakReference(con))
        # in a thread that has ended, so that no stale reference remains on a stack
        # that Mono's garbage collector would scan conservatively
        t = threading.Thread(target=make)
        t.start()
        t.join()
        ref = refs.pop()
        collect()
        self.assertFalse(ref.IsAlive)
        # the native connection is closed too: another one can lock the database
        con = sqlite3.connect(self.path, isolation_level=None, timeout=0)
        con.execute("BEGIN EXCLUSIVE")
        con.execute("ROLLBACK")
        con.close()

    def test_callbacks_referencing_their_connection(self):
        class Sum:
            def __init__(self):
                self.total = 0
            def step(self, x):
                self.total += x
            def finalize(self):
                return self.total
        self.assertCollected(lambda con: con.create_function("f", 0, lambda: con.total_changes))
        self.assertCollected(lambda con: con.create_aggregate("agg", 1, type("Agg", (Sum,), {"con": con})))
        self.assertCollected(lambda con: con.create_collation("coll", lambda a, b: con.total_changes))
        self.assertCollected(lambda con: con.set_progress_handler(lambda: con.total_changes and 0, 100))
        self.assertCollected(lambda con: con.set_authorizer(lambda *args: con.total_changes and 0))
        self.assertCollected(lambda con: con.set_trace_callback(lambda sql: con.total_changes))

    def test_abandoned_cursor(self):
        self.assertCollected(lambda con: con.execute("SELECT x FROM t").fetchone())

    def test_abandoned_aggregate(self):
        finalize_threads = []
        class Agg:
            def __init__(self):
                self.con = con_ref[0] # the instance references its connection
            def step(self, x):
                pass
            def finalize(self):
                finalize_threads.append(threading.current_thread())
                return 0
        con_ref = []
        query_threads = []
        def register(con):
            query_threads.append(threading.current_thread())
            con_ref.append(con)
            con.create_aggregate("agg", 1, Agg)
            # a partially consumed query, with groups still being aggregated
            con.execute("SELECT agg(x) FROM t GROUP BY x").fetchone()
            con_ref.pop()
        self.assertCollected(register)
        # finalize ran for the groups that were computed (the cursor reads one row ahead),
        # on the thread that ran the query, never on the finalizer thread
        self.assertTrue(finalize_threads)
        self.assertEqual(set(finalize_threads), set(query_threads))

class Sqlite3CallbackTest(unittest.TestCase):
    def test_nested_query_error(self):
        # an error raised in a nested query does not leak into the outer one
        con = sqlite3.connect(":memory:")
        class NoStep:
            def finalize(self):
                return 0
        con.create_aggregate("nostep", 1, NoStep)
        def inner():
            with self.assertRaises(AttributeError):
                con.execute("SELECT nostep(1)")
            return 42
        con.create_function("inner", 0, inner)
        self.assertEqual(con.execute("SELECT inner()").fetchone(), (42,))
        self.assertEqual(con.execute("SELECT 1").fetchone(), (1,))
        con.close()

    def test_interrupt_after_close(self):
        con = sqlite3.connect(":memory:")
        con.close()
        with self.assertRaises(sqlite3.ProgrammingError):
            con.interrupt()

    def test_close_during_query(self):
        # with check_same_thread=False, closing while another thread runs a query must not crash
        con = sqlite3.connect(":memory:", check_same_thread=False)
        started = threading.Event()
        def slow():
            started.set()
            return 1
        con.create_function("slow", 0, slow)
        errors = []
        def query():
            try:
                for row in con.execute("WITH RECURSIVE c(i) AS (SELECT 1 UNION ALL SELECT i + slow() FROM c WHERE i < 1000000) SELECT i FROM c"):
                    pass
            except Exception as e:
                errors.append(e)
        t = threading.Thread(target=query)
        t.start()
        started.wait()
        con.close()
        t.join()
        self.assertEqual(len(errors), 1) # the query cannot go on, but how it fails does not matter

run_test(__name__)
