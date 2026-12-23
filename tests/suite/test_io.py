# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

import io
import sys
import unittest

from iptest import is_cli, run_test

class BufferedWriterTest(unittest.TestCase):
    def test_flush(self):
        # calling flush on the BufferedWriter shouldn't flush the underlying raw
        # https://github.com/IronLanguages/ironpython3/issues/392
        b = io.BytesIO()
        f = io.BufferedWriter(io.BufferedWriter(b))
        f.write(b"a")
        f.flush()
        self.assertEqual(b.getvalue(), b"")
        f.raw.flush()
        self.assertEqual(b.getvalue(), b"a")

class CountingRaw(io.RawIOBase):
    def __init__(self, data):
        self._b = io.BytesIO(data)
        self.reads = 0

    def readable(self): return True
    def writable(self): return True
    def seekable(self): return True
    def seek(self, pos, whence=0): return self._b.seek(pos, whence)
    def tell(self): return self._b.tell()
    def write(self, b): return self._b.write(b)
    def truncate(self, size=None): return self._b.truncate(size)

    def readinto(self, b):
        self.reads += 1
        return self._b.readinto(b)

class BufferedPeekTest(unittest.TestCase):
    data = bytes(range(256)) * 2

    def test_peek(self):
        for cls in (io.BufferedReader, io.BufferedRandom):
            with self.subTest(cls=cls):
                f = cls(CountingRaw(self.data), 256)
                # the API allows returning less, but like CPython we ignore size and return everything that's buffered
                self.assertEqual(f.peek(1), self.data[:256])
                self.assertEqual(f.tell(), 0)
                self.assertEqual(f.read(10), self.data[:10])
                for args in ((), (1,), (1000,)):
                    # BufferedRandom may refill the buffer
                    self.assertEqual(f.peek(*args)[:246], self.data[10:256])
                    self.assertEqual(f.tell(), 10)
                self.assertEqual(f.read(), self.data[10:])
                self.assertEqual(f.peek(1), b"")

    def test_peek_reads(self):
        # not guaranteed by the API, follows CPython's C implementation (_pyio reads more if size isn't available)
        raw = CountingRaw(self.data)
        f = io.BufferedReader(raw, 256)
        self.assertEqual(f.peek(1), self.data[:256])
        self.assertEqual(f.read(10), self.data[:10])
        self.assertEqual(f.peek(1000), self.data[10:256])
        self.assertEqual(raw.reads, 1)

class BufferedRandomTest(unittest.TestCase):
    data = bytes(range(256)) * 2

    def test_read1(self):
        f = io.BufferedRandom(CountingRaw(self.data), 256)
        self.assertEqual(f.read1(100), self.data[:100])
        self.assertEqual(f.tell(), 100)

        # only returns what's left in the buffer, the number of raw reads follows CPython's implementation
        raw = CountingRaw(self.data)
        f = io.BufferedRandom(raw, 256)
        self.assertEqual(f.read(10), self.data[:10])
        self.assertEqual(f.read1(1000), self.data[10:256])
        self.assertEqual(raw.reads, 1)

        self.assertEqual(f.read(), self.data[256:])
        self.assertEqual(f.read1(100), b"")

    def test_seek_within_buffer(self):
        # not reading again is not guaranteed by the API, follows CPython's C implementation (_pyio drops the buffer)
        raw = CountingRaw(self.data)
        f = io.BufferedRandom(raw, 256)
        self.assertEqual(f.read(10), self.data[:10])
        self.assertEqual(f.seek(200), 200)
        self.assertEqual(f.tell(), 200)
        self.assertEqual(f.read(2), self.data[200:202])
        self.assertEqual(f.seek(-102, 1), 100)
        self.assertEqual(f.read(2), self.data[100:102])
        self.assertEqual(f.seek(0), 0)
        self.assertEqual(f.read(2), self.data[:2])
        self.assertEqual(raw.reads, 1)

        # outside of the buffer
        self.assertEqual(f.seek(300), 300)
        self.assertEqual(f.read(2), self.data[300:302])
        self.assertEqual(f.seek(-2, 2), 510)
        self.assertEqual(f.read(), self.data[510:])

    def test_write_after_seek_within_buffer(self):
        f = io.BufferedRandom(CountingRaw(self.data), 256)
        f.read(10)
        f.seek(50)
        f.write(b"abc")
        self.assertEqual(f.tell(), 53)
        self.assertEqual(f.read(2), self.data[53:55])
        f.seek(0)
        self.assertEqual(f.read(), self.data[:50] + b"abc" + self.data[53:])

    def test_truncate_with_buffered_data(self):
        f = io.BufferedRandom(CountingRaw(self.data), 256)
        f.read(10)
        self.assertEqual(f.truncate(), 10)
        self.assertEqual(f.seek(0), 0)
        self.assertEqual(f.read(), self.data[:10])

        f = io.BufferedRandom(CountingRaw(self.data), 256)
        f.read(10)
        self.assertEqual(f.truncate(20), 20)
        self.assertEqual(f.tell(), 10)
        self.assertEqual(f.read(), self.data[10:20])

    def test_seek_after_failed_seek(self):
        f = io.BufferedRandom(CountingRaw(self.data), 64)
        f.seek(300)
        f.read(10)
        self.assertRaises(ValueError, f.seek, -1)
        self.assertEqual(f.tell(), 310)
        self.assertEqual(f.seek(260), 260)
        self.assertEqual(f.read(2), self.data[260:262])

    def test_seek_after_raw_seek(self):
        raw = CountingRaw(self.data)
        f = io.BufferedRandom(raw, 64)
        f.read(10)
        raw.seek(120)
        self.assertEqual(f.seek(80), 80)
        self.assertEqual(f.read(2), self.data[80:82])

    @unittest.skipUnless(is_cli, "CPython writes to the wrong position")
    def test_seek_within_buffer_after_raw_seek(self):
        raw = CountingRaw(self.data)
        f = io.BufferedRandom(raw, 64)
        f.read(10)
        raw.seek(120)
        self.assertEqual(f.seek(5), 5)
        self.assertEqual(f.tell(), 5)
        f.write(b"abc")
        self.assertEqual(f.tell(), 8)
        f.flush()
        self.assertEqual(raw._b.getvalue(), self.data[:5] + b"abc" + self.data[8:])

    def test_seek_after_raw_seek_before_fill(self):
        def before_first_read(raw, f):
            raw.seek(100)
            self.assertEqual(f.read(10), self.data[100:110])

        def between_reads(raw, f):
            f.read(10)
            raw.seek(200)
            self.assertEqual(f.read(64), self.data[10:64] + self.data[200:210])

        for move in (before_first_read, between_reads):
            for pos in (5, 105, 205):
                with self.subTest(move=move.__name__, pos=pos):
                    raw = CountingRaw(self.data)
                    f = io.BufferedRandom(raw, 64)
                    move(raw, f)
                    self.assertEqual(f.seek(pos), pos)
                    self.assertEqual(f.read(3), self.data[pos:pos + 3])

                    raw = CountingRaw(self.data)
                    f = io.BufferedRandom(raw, 64)
                    move(raw, f)
                    f.seek(pos)
                    f.write(b"abc")
                    f.flush()
                    self.assertEqual(raw._b.getvalue(), self.data[:pos] + b"abc" + self.data[pos + 3:])

    def test_seek_after_truncate_moves_raw(self):
        class RewindingRaw(CountingRaw):
            def truncate(self, size=None):
                res = super().truncate(size)
                self.seek(0)
                return res

        f = io.BufferedRandom(RewindingRaw(self.data), 64)
        f.read(100)
        f.truncate(300)
        f.read(10)
        self.assertEqual(f.seek(105), 105)
        self.assertEqual(f.read(3), self.data[105:108])

class TextIOWrapperTest(unittest.TestCase):
    def test_repeated_tell(self):
        for encoding in ("utf-8-sig", "utf-16"):
            for cls in (io.BufferedReader, io.BufferedRandom):
                with self.subTest(encoding=encoding, cls=cls):
                    f = io.TextIOWrapper(cls(CountingRaw(("abcdefgh\n" * 30).encode(encoding))), encoding=encoding, newline="\n")
                    f.read(3)
                    pos = f.tell()
                    self.assertEqual(f.tell(), pos)
                    f.read(3)
                    f.seek(pos)
                    self.assertEqual(f.read(3), "def")

    @unittest.skipUnless(is_cli or sys.version_info >= (3,11), "older versions return stale text or write to the wrong position")
    def test_write_discards_decoded_chars(self):
        f = io.TextIOWrapper(io.BufferedRandom(CountingRaw(b"0123456789\n" * 40)), encoding="ascii", newline="\n")
        f.readline()
        f.write("XY")
        # the position of the write depends on the read-ahead (128 here, 8192 in CPython), so only check
        # that reading doesn't return the text that was decoded before the write
        self.assertNotEqual(f.read(5), "01234")

        f.seek(0)
        f.readline()
        f.seek(f.tell())
        f.write("XY")
        self.assertEqual(f.read(3), "234")

    @unittest.skipUnless(is_cli or sys.version_info >= (3,11), "some older versions lose the text")
    def test_write_keeps_decoded_chars_not_seekable(self):
        f = io.TextIOWrapper(io.BufferedRWPair(io.BytesIO(b"one\ntwo\nthree\n"), io.BytesIO()), encoding="ascii", newline="\n")
        self.assertEqual(f.readline(), "one\n")
        f.write("ack\n")
        self.assertEqual(f.readline(), "two\n")
        self.assertEqual(f.readline(), "three\n")

run_test(__name__)
