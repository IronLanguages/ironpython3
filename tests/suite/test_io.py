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

    def readinto(self, b):
        self.reads += 1
        return self._b.readinto(b)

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

    def test_write_keeps_decoded_chars_not_seekable(self):
        f = io.TextIOWrapper(io.BufferedRWPair(io.BytesIO(b"one\ntwo\nthree\n"), io.BytesIO()), encoding="ascii", newline="\n")
        self.assertEqual(f.readline(), "one\n")
        f.write("ack\n")
        self.assertEqual(f.readline(), "two\n")
        self.assertEqual(f.readline(), "three\n")

run_test(__name__)
