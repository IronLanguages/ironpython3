# Licensed to the .NET Foundation under one or more agreements.
# The .NET Foundation licenses this file to you under the Apache 2.0 License.
# See the LICENSE file in the project root for more information.

#Regression: CodePlex 15715
#Do not move or remove these two lines
x = dir(dict)
x = dir(dict.fromkeys)

import collections.abc
import os
import sys

from iptest import IronPythonTestCase, is_cli, big, path_modifier, run_test, skipUnlessIronPython, source_root

class DictTest(IronPythonTestCase):
    def test_sanity(self):
        items = 0

        d = {'key1': 'value1', 'key2': 'value2'}
        for key, value in d.items():
            items += 1
            self.assertTrue((key, value) == ('key1', 'value1') or (key,value) == ('key2', 'value2'))

        self.assertTrue(items == 2)

        self.assertTrue(d["key1"] == "value1")
        self.assertTrue(d["key2"] == "value2")

        def getitem(d,k):
            d[k]

        self.assertRaises(KeyError, getitem, d, "key3")

        x = d.get("key3")
        self.assertTrue(x == None)
        self.assertTrue(d["key1"] == d.get("key1"))
        self.assertTrue(d["key2"] == d.get("key2"))
        self.assertTrue(d.get("key3", "value3") == "value3")

        self.assertRaises(KeyError, getitem, d, "key3")
        self.assertTrue(d.setdefault("key3") == None)
        self.assertTrue(d.setdefault("key4", "value4") == "value4")
        self.assertTrue(d["key3"] == None)
        self.assertTrue(d["key4"] == "value4")


        d2= dict(key1 = 'value1', key2 = 'value2')
        self.assertTrue(d2['key1'] == 'value1')

    def test_dict_inherit(self):
        class MyDict(dict):
            def __setitem__(self, *args):
                super(MyDict, self).__setitem__(*args)

        a = MyDict()
        a[0] = 'abc'
        self.assertEqual(a[0], 'abc')
        a[None] = 3
        self.assertEqual(a[None], 3)

        class MyDict(dict):
            def __setitem__(self, *args):
                dict.__setitem__(self, *args)

        a = MyDict()
        a[0] = 'abc'
        self.assertEqual(a[0], 'abc')
        a[None] = 3
        self.assertEqual(a[None], 3)

    def test_function_environments(self):
        """verify function environments, FieldIdDict, custom old class dict, and module environments all local identical to normal dictionaries"""
        x = type(type.__dict__)({})

        class C: pass

        self.assertEqual(dir(x), dir(C.__dict__))

        class C:
            xx = 'abc'
            yy = 'def'
            pass

        self.assertEqual(dir(x), dir(C.__dict__))

        class C:
            x0 = 'abc'
            x1 = 'def'
            x2 = 'aaa'
            x3 = 'aaa'
            pass

        self.assertEqual(dir(x), dir(C.__dict__))

        class C:
            x0 = 'abc'
            x1 = 'def'
            x2 = 'aaa'
            x3 = 'aaa'
            x4 = 'abc'
            x5 = 'def'
            x6 = 'aaa'
            x7 = 'aaa'
            x0 = 'abc'
            pass

        self.assertEqual(dir(x), dir(C.__dict__))

        class C:
            x0 = 'abc'
            x1 = 'def'
            x2 = 'aaa'
            x3 = 'aaa'
            x4 = 'abc'
            x5 = 'def'
            x6 = 'aaa'
            x7 = 'aaa'
            x0 = 'abc'
            x10 = 'abc'
            x11 = 'def'
            x12 = 'aaa'
            x13 = 'aaa'
            x14 = 'abc'
            x15 = 'def'
            x16 = 'aaa'
            x17 = 'aaa'
            x10 = 'abc'
            pass

        self.assertEqual(dir(x), dir(C.__dict__))

        class C:
            x0 = 'abc'
            x1 = 'def'
            x2 = 'aaa'
            x3 = 'aaa'
            x4 = 'abc'
            x5 = 'def'
            x6 = 'aaa'
            x7 = 'aaa'
            x0 = 'abc'
            x10 = 'abc'
            x11 = 'def'
            x12 = 'aaa'
            x13 = 'aaa'
            x14 = 'abc'
            x15 = 'def'
            x16 = 'aaa'
            x17 = 'aaa'
            x10 = 'abc'
            x20 = 'abc'
            x21 = 'def'
            x22 = 'aaa'
            x23 = 'aaa'
            x24 = 'abc'
            x25 = 'def'
            x26 = 'aaa'
            x27 = 'aaa'
            x20 = 'abc'
            x110 = 'abc'
            x111 = 'def'
            x112 = 'aaa'
            x113 = 'aaa'
            x114 = 'abc'
            x115 = 'def'
            x116 = 'aaa'
            x117 = 'aaa'
            x110 = 'abc'
            pass

        self.assertEqual(dir(x), dir(C.__dict__))

        x = {}

        a = C()
        self.assertEqual(dir(x), dir(a.__dict__))

        a = C()
        a.abc = 'def'
        a.ghi = 'def'
        self.assertEqual(dir(x), dir(a.__dict__))

#####################################################################
## coverage for CustomFieldIdDict
    def contains(self, d, *attrs):
        for attr in attrs:
            self.assertTrue(attr in d, "didn't find " + str(attr) + " in " + repr(d))
            self.assertTrue(d.__contains__(attr), "didn't find " + str(attr) + " in " + repr(d))

    def repeat_on_class(self, C):
        self.assertIn("__class__", dir(C))

        c = C()
        d = C.__dict__
        self.contains(d, '__doc__', 'x1', 'f1')

        ## recursive entries & repr
        C.abc = d
        x = str(d)

        self.assertTrue(x.find("'abc'") != -1)
        self.assertTrue(x.find("'abc': mappingproxy") != -1)
        del C.abc

        keys, values = d.keys(), d.values()
        self.assertEqual(len(keys), len(values))
        self.contains(keys, '__doc__', 'x1', 'f1')

        ## initial length
        l = len(d)
        self.assertTrue(l > 3)

        # add more attributes
        def f2(self): return 22
        def f3(self): return 33

        self.contains(d, '__doc__', 'x1', 'f1')
        self.contains(d.keys(), '__doc__', 'x1', 'f1')

        self.assertEqual(d['x1'], 10)
        self.assertEqual(d['f1'](c), 11)
        self.assertRaises(KeyError, lambda : d['x3'])
        self.assertRaises(KeyError, lambda : d['f3'])

        ## get
        self.assertEqual(d.get('x1'), 10)
        self.assertEqual(d.get('f1')(c), 11)

        self.assertEqual(d.get('x3'), None)
        self.assertEqual(d.get('x3', 30), 30)
        self.assertEqual(d.get('f3'), None)
        self.assertEqual(d.get('f3', f3)(c), 33)

        ## in
        self.assertTrue('f1' in d)
        self.assertTrue('fx' not in d)

        # can't subclass mappingproxy
        dictType = type(d)

        with self.assertRaisesMessage(TypeError, 'cannot derive from IronPython.Runtime.Types.MappingProxy because it is sealed' if is_cli else "type 'mappingproxy' is not an acceptable base type"):
            class newDict(dictType):
                pass

        ############### IN THIS POINT, d LOOKS LIKE ###############
        ##  {'f1': f1, 'f2': f2, 'f3': f3, 'x3': 30, '__doc__': 'This is comment', '__module__': '??'}

        ## iteritems
        lk = []
        for (k, v) in d.items():
            lk.append(k)
            exp = None
            if k == 'f1': exp = 11
            elif k == 'f2': exp == 22
            elif k == 'f3': exp == 33

            if exp is not None:
                self.assertEqual(v(c), exp)

        self.contains(lk, 'f1', '__module__', '__dict__', 'x1', '__weakref__', '__doc__')

        # iterkeys
        lk = []
        for k in d.keys():
            lk.append(k)

        self.contains(lk, 'f1', '__module__', '__dict__', 'x1', '__weakref__', '__doc__')

        # itervalues
        for v in d.values():
            if callable(v):
                exp = v(c)
                self.assertTrue(exp in [11, 22, 33])
            elif v is str:
                self.assertTrue(v == 'This is comment')
            elif v is int:
                self.assertTrue(v == 30)

    def test_customfieldiddict(self):
        class C(object):
            '''This is comment'''
            x1 = 10
            def f1(self): return 11
        self.repeat_on_class(C)

    def test_customfieldiddict_fromkeys(self):
        class C(object):
            x = 10
            def f(self): pass

        d1 = C.__dict__
        l1 = len(d1)
        d2 = dict.fromkeys(d1)
        l2 = len(d2)
        self.assertEqual(l1, l2)
        self.assertEqual(d2['x'], None)
        self.assertEqual(d2['f'], None)

        d2 = dict.fromkeys(d1, 10)
        l2 = len(d2)
        self.assertEqual(l1, l2)
        self.assertEqual(d2['x'], 10)
        self.assertEqual(d2['f'], 10)

    def test_customfieldiddict_compare(self):
        def new_repeat_on_class(C1, C2):
            d1 = C1.__dict__
            d2 = C2.__dict__

            # object as key
            self.assertTrue(d1 != d2)

            self.assertTrue([x for x in d1] == [x for x in d2])

        class C1:
            x = 10
            def f(self): pass
        class C2:
            x = 10
            def f(self): pass

        new_repeat_on_class(C1, C2)

        def t_func():
            class C1(object):
                x = 10
                def f(self): pass
            C1.__dict__[1] = 2

        self.assertRaises(TypeError, t_func)

    @skipUnlessIronPython()
    def test_dict_to_idict(self):
        """verify dicts can be converted to IDictionaries"""
        self.load_iron_python_test()
        from IronPythonTest import DictConversion
        class MyDict(dict): pass
        class K(object): pass
        class KDerived(K): pass

        test_dicts = [
                        {},
                        {1:100},
                        {None:None},
                        {object:object},
                        {1:100, 2:200},
                        {1:100, 2:200, 3:300, 4:400},
                        MyDict.__dict__,
                        K.__dict__,
                        KDerived.__dict__,
                        ]

        for temp_dict in test_dicts:
            expected = list((key, temp_dict[key]) for key in temp_dict.keys())
            expected.sort()

            to_idict = list(DictConversion.ToIDictionary(temp_dict))
            to_idict.sort()
            self.assertEqual(to_idict, expected)

            to_idict = list(DictConversion.ToIDictionary(MyDict(temp_dict)))
            to_idict.sort()
            self.assertEqual(to_idict, expected)


    def test_fieldiddict(self):
        """coverage for FieldIdDict"""

        def func(): pass

        d = func.__dict__

        d['x1'] = 10
        d['f1'] = lambda : 11
        d[int]  = "int"
        d[dict] = {2:20}

        keys, values = d.keys(), d.values()
        self.assertEqual(len(keys), len(values))
        self.contains(keys, 'x1', 'f1', int, dict)

        ## initial length
        l = len(d)
        self.assertTrue(l == 4)

        # add more attributes
        d['x2'] = 20
        d['f2'] = lambda x: 22

        self.assertEqual(len(d), l + 2)
        self.assertEqual(d.__len__(), l + 2)

        self.contains(d, 'x1', 'x2', 'f1', 'f2', int, dict)
        self.contains(d.keys(), 'x1', 'x2', 'f1', 'f2', int, dict)

        self.assertEqual(d['x1'], 10)
        self.assertEqual(d['x2'], 20)
        self.assertEqual(d['f1'](), 11)
        self.assertEqual(d['f2'](9), 22)
        self.assertRaises(KeyError, lambda : d['x3'])
        self.assertRaises(KeyError, lambda : d['f3'])

        ## get
        self.assertEqual(d.get('x1'), 10)
        self.assertEqual(d.get('x2'), 20)
        self.assertEqual(d.get('f1')(), 11)
        self.assertEqual(d.get('f2')(1), 22)

        def f3(): return 33

        self.assertEqual(d.get('x3'), None)
        self.assertEqual(d.get('x3', 30), 30)
        self.assertEqual(d.get('f3'), None)
        self.assertEqual(d.get('f3', f3)(), 33)

        ## setdefault
        self.assertEqual(d.setdefault('x1'), 10)
        self.assertEqual(d.setdefault('x1', 30), 10)
        self.assertEqual(d.setdefault('f1')(), 11)
        self.assertEqual(d.setdefault('f1', f3)(), 11)
        self.assertEqual(d.setdefault('x2'), 20)
        self.assertEqual(d.setdefault('x2', 30), 20)
        self.assertEqual(d.setdefault('f2')(1), 22)
        self.assertEqual(d.setdefault('f2', f3)(1), 22)
        self.assertEqual(d.setdefault('x3', 30), 30)
        self.assertEqual(d.setdefault('f3', f3)(), 33)

        ## pop
        l1 = len(d); self.assertEqual(d.pop('x1', 30), 10)
        self.assertEqual(len(d), l1-1)
        l1 = len(d); self.assertEqual(d.pop('x2', 30), 20)
        self.assertEqual(len(d), l1-1)
        l1 = len(d); self.assertEqual(d.pop(int, 70), "int")
        self.assertEqual(len(d), l1-1)
        l1 = len(d); self.assertEqual(d.pop("xx", 70), 70)
        self.assertEqual(len(d), l1)

        ## in
        self.assertTrue('f1' in d)
        self.assertTrue('f2' in d)
        self.assertTrue('f3' in d)
        self.assertTrue(dict in d)
        self.assertTrue('fx' not in d)

        ############### IN THIS POINT, d LOOKS LIKE ###############
        # f1, f2, f3, x3, dict as keys

        ## iteritems
        lk = []
        for (k, v) in d.items():
            lk.append(k)
            if k == 'f1': self.assertEqual(v(), 11)
            elif k == 'f2': self.assertEqual(v(1), 22)
            elif k == 'f3': self.assertEqual(v(), 33)
            elif k == 'x3': self.assertEqual(v, 30)
            elif k == dict: self.assertEqual(v, {2:20})

        self.contains(lk, 'f1', 'f2', 'f3', 'x3', dict)

        # iterkeys
        lk = []
        for k in d.keys():
            lk.append(k)

        self.contains(lk, 'f1', 'f2', 'f3', 'x3', dict)

        # itervalues
        for v in d.values():
            if callable(v):
                try: exp = v(1)
                except: pass
                try: exp = v()
                except: pass
                self.assertTrue(exp in [11, 22, 33])
            elif v is dict:
                self.assertTrue(v == {2:20})
            elif v is int:
                self.assertTrue(v == 30)

        ## something fun before destorying it
        l1 = len(d); d[int] = 4     # object as key
        self.assertEqual(len(d), l1+1)

        l1 = len(d); del d[int]
        self.assertEqual(len(d), l1-1)

        l1 = len(d); del d[dict]
        self.assertEqual(len(d), l1-1)

        l1 = len(d); del d['x3']
        self.assertEqual(len(d), l1-1)

        l1 = len(d); popped_item = d.popitem()
        self.assertEqual(len(d), l1-1)

        ## object as key
        d[int] = int
        d[str] = "str"

        self.assertEqual(d[int], int)
        self.assertEqual(d[str], "str")

        d.clear()
        self.assertEqual(len(d), 0)
        self.assertEqual(d.__len__(), 0)

        d[int] = int
        self.assertEqual(len(d), 1)


        ## comparison
        def func1(): pass
        def func2(): pass

        d1 = func1.__dict__
        d2 = func2.__dict__

        d1['x'] = 10
        d2['x'] = 30
        d1[int] = int
        d2[int] = int

        # object as key
        self.assertTrue(d1 != d2)

        d2['x'] = 10
        self.assertTrue(d1 == d2)

    def test_subclass_dict_override__init__(self):
        """subclassing dict, overriding __init__"""

        class foo(dict):
            def __init__(self, abc):
                self.abc = abc

        a = foo('abc')
        self.assertEqual(a.abc, 'abc')

        # make sure dict.__init__ works

        a = {}
        a.__init__({'abc':'def'})
        self.assertEqual(a, {'abc':'def'})
        a.__init__({'abcd':'defg'})
        self.assertEqual(a, {'abc':'def', 'abcd':'defg'})

        # keyword arg contruction

        # single kw-arg, should go into dict
        a = dict(b=2)
        self.assertEqual(a, {'b':2})

        # dict value to init, Plus kw-arg
        a = dict({'a':3}, b=2)
        self.assertEqual(a, {'a':3, 'b':2})

        # more than one
        a = dict({'a':3}, b=2, c=5)
        self.assertEqual(a, {'a':3, 'b':2, 'c':5})

        try:
            dict({'a':3}, {'b':2}, c=5)
            self.fail('Should not reach this code')
        except TypeError: pass

    @skipUnlessIronPython()
    def test_DictionaryUnionEnumerator(self):
        class C(object): pass
        c = C()
        d = c.__dict__
        import System

        # Check empty enumerator
        e = System.Collections.IDictionary.GetEnumerator(d)
        self.assertRaises(SystemError, getattr, e, "Key")
        self.assertEqual(e.MoveNext(), False)
        self.assertRaises(SystemError, getattr, e, "Key")

        # Add non-string attribute
        d[1] = 100
        e = System.Collections.IDictionary.GetEnumerator(d)

        self.assertRaises(SystemError, getattr, e, "Key")
        self.assertEqual(e.MoveNext(), True)
        self.assertEqual(e.Key, 1)
        self.assertEqual(e.MoveNext(), False)
        self.assertRaises(SystemError, getattr, e, "Key")

        # Add string attribute
        c.attr = 100
        e = System.Collections.IDictionary.GetEnumerator(d)
        self.assertRaises(SystemError, getattr, e, "Key")
        self.assertEqual(e.MoveNext(), True)
        key1 = e.Key
        self.assertEqual(e.MoveNext(), True)
        key2 = e.Key
        self.assertEqual((key1, key2) == (1, "attr") or (key1, key2) == ("attr", 1), True)
        self.assertEqual(e.MoveNext(), False)
        self.assertRaises(SystemError, getattr, e, "Key")

        # Remove non-string attribute
        del d[1]
        e = System.Collections.IDictionary.GetEnumerator(d)
        self.assertRaises(SystemError, getattr, e, "Key")
        self.assertEqual(e.MoveNext(), True)
        self.assertEqual(e.Key, "attr")
        self.assertEqual(e.MoveNext(), False)
        self.assertRaises(SystemError, getattr, e, "Key")

        # Remove string attribute and check empty enumerator
        del c.attr
        e = System.Collections.IDictionary.GetEnumerator(d)
        self.assertRaises(SystemError, getattr, e, "Key")
        self.assertEqual(e.MoveNext(), False)
        self.assertRaises(SystemError, getattr, e, "Key")

    def test_same_but_different(self):
        """Test case checks that when two values who are logically different but share hash code & equality result in only a single entry"""

        self.assertEqual({-10:0, big(-10):1}, {-10:1})


    def test_module_dict(self):
        me = sys.modules[__name__]
        moduleDict = me.__dict__
        self.assertTrue(isinstance(moduleDict, collections.abc.Mapping))
        self.assertTrue(moduleDict.__contains__("DictTest"))
        self.assertEqual(moduleDict["DictTest"], DictTest)
        self.assertTrue(moduleDict.keys().__contains__("DictTest"))

    def test_eval_locals_simple(self):
        class Locals(dict):
            def __getitem__(self, key):
                try:
                    return dict.__getitem__(self, key)
                except KeyError as e:
                    return 'abc'

        locs = Locals()
        self.assertEqual(eval("unknownvariable", globals(), locs), 'abc')


    def test_key_error(self):
        class c: pass
        class d(object): pass


        for key in ['abc', 1, c(), d(), 1.0, big(1)]:
            try:
                {}[key]
            except KeyError as e:
                self.assertEqual(e.args[0], key)

            try:
                del {}[key]
            except KeyError as e:
                self.assertEqual(e.args[0], key)

            try:
                set([]).remove(key)
            except KeyError as e:
                self.assertEqual(e.args[0], key)

    def test_contains(self):
        class ContainsDict(dict):
            was_called = False
            def __contains__(self, key):
                ContainsDict.was_called = True
                return dict.__contains__(self, key)

        md = ContainsDict()
        md["stuff"] = 1

        self.assertEqual(ContainsDict.was_called, False)
        self.assertEqual("nothing" in md, False)
        self.assertEqual("stuff" in md, True)
        self.assertEqual(ContainsDict.was_called, True)


    def test_stdtypes_dict(self):
        temp_types = [  int,
                        float,
                        complex,
                        bool,
                        bytes,
                        str,
                        list,
                        tuple,
                        range,
                        dict,
                        set,
                        frozenset,
                        type,
                        object,
                    ] #+ [eval("types." + x) for x in dir(types) if x.endswith("Type")]

        temp_keys = [ None, -1, 0, 1, 2.34, "", "None", int, object, self.test_stdtypes_dict, [], (None,)]

        for temp_type in temp_types:
            for temp_key in temp_keys:
                def tFunc(): temp_type.__dict__[temp_key] = 0
                self.assertRaises(TypeError, tFunc)

    def test_main_dict(self):
        import __main__
        #just make sure this doesn't throw...
        t_list = []
        for w in __main__.__dict__: t_list.append(w)

        t_list.sort()
        g_list = list(globals().keys())
        g_list.sort()
        self.assertEqual(t_list, g_list)


    def test_update(self):
        test_cases = (
            #N changes with an empty dict
            ({}, (), {}, {}),
            ({}, ({'k':'v'},), {}, {'k':'v'}),
            ({}, (), {'k':'v'}, {'k':'v'}),
            ({}, ({'k':'v', 'x':'y'},), {}, {'k':'v', 'x':'y'}),
            ({}, (), {'k':'v', 'x':'y'}, {'k':'v', 'x':'y'}),
            ({}, ({'k':'v'},), {'x':'y'}, {'k':'v', 'x':'y'}),

            #N changes with one pre-existing dict element
            ({'a':'b'}, (), {}, {'a':'b'}),
            ({'a':'b'}, ({'k':'v'},), {}, {'a':'b', 'k':'v'}),
            ({'a':'b'}, (), {'k':'v'}, {'a':'b', 'k':'v'}),
            ({'a':'b'}, ({'k':'v', 'x':'y'},), {}, {'a':'b', 'k':'v', 'x':'y'}),
            ({'a':'b'}, (), {'k':'v', 'x':'y'}, {'a':'b', 'k':'v', 'x':'y'}),
            ({'a':'b'}, ({'k':'v'},), {'x':'y'}, {'a':'b', 'k':'v', 'x':'y'}),

            #N changes with one pre-existing dict element
            ({'a':'b', 'c':'d'}, (), {}, {'a':'b', 'c':'d'}),
            ({'a':'b', 'c':'d'}, ({'k':'v'},), {}, {'a':'b', 'c':'d', 'k':'v'}),
            ({'a':'b', 'c':'d'}, (), {'k':'v'}, {'a':'b', 'c':'d', 'k':'v'}),
            ({'a':'b', 'c':'d'}, ({'k':'v', 'x':'y'},), {}, {'a':'b', 'c':'d', 'k':'v', 'x':'y'}),
            ({'a':'b', 'c':'d'}, (), {'k':'v', 'x':'y'}, {'a':'b', 'c':'d', 'k':'v', 'x':'y'}),
            ({'a':'b', 'c':'d'}, ({'k':'v'},), {'x':'y'}, {'a':'b', 'c':'d', 'k':'v', 'x':'y'}),
        )

        for start_dict, dict_param, kw_params, expected in test_cases:
            try:
                start_dict.update(*dict_param, **kw_params)
            except Exception as e:
                print("ERROR:", start_dict, ".update(*", dict_param, ", **", kw_params, ") failed!")
                raise e

            self.assertEqual(start_dict, expected)

    def test_update_argnames(self):
        expected = {"b": 1}
        result = {}
        result.update(b=1)

        self.assertEqual(result, expected)

        expected = {"other": 1}
        result = {}
        result.update(other=1)

        self.assertEqual(result, expected)

        expected = {"other": 1, "otherArgs": 2}
        result = {}
        result.update({"other": 1}, otherArgs=2)

        self.assertEqual(result, expected)

    def test_update_no_setitem(self):
        # update doesn't call __setitem__
        class mydict(dict):
            def __init__(self, *args, **kwargs):
                dict.__init__(self, *args, **kwargs)
                self.setcalled = False
            def __setitem__(self, index, value):
                self.setcalled = True
                raise Exception()

        d = mydict()
        d.update(mydict(abc=2))
        self.assertEqual(d.setcalled, False)

        d.update({'foo': 2})
        self.assertEqual(d.setcalled, False)

    def test_keys_not_as_property(self):
        def f():
            mapping = { 10: 10}
            for k in mapping.keys: pass

        if is_cli:
            self.assertRaisesMessage(TypeError,
                "iteration over non-sequence of type builtin_function_or_method",
                f)
        else:
            self.assertRaisesMessage(TypeError,
                "'builtin_function_or_method' object is not iterable",
                f)

    def test_dict_class_dictionary(self):
        class K(object):
            KLASS_MEMBER = 3.14
            def aFunc(): pass
            def aMethod(self): pass

        temp_dict = dict(K.__dict__)

        #class member has the correct value?
        self.assertEqual(K.__dict__["KLASS_MEMBER"], 3.14)
        self.assertEqual(temp_dict["KLASS_MEMBER"], 3.14)

        #methods show up?
        for func_name in ["aFunc", "aMethod"]:
            self.assertTrue(func_name in K.__dict__.keys())
            self.assertTrue(func_name in temp_dict.keys())

        expected_keys = [   '__module__', 'KLASS_MEMBER', 'aFunc', 'aMethod',
                            '__dict__',
                            '__weakref__', '__doc__']
        for expected_key in expected_keys:
            self.assertTrue(expected_key in K.__dict__, expected_key)
            self.assertTrue(expected_key in temp_dict, expected_key)


    def test_cp15882(self):
        x = {}

        #negative cases
        for bad_stuff in [
                            [1],
                            {}, {1:1}, {(1,2): 1},
                            set()]:
            try:
                x[bad_stuff] = 1
                self.fail(str(bad_stuff) + " is unhashable")
            except TypeError:
                self.assertEqual(x, {})


        #positive cases
        for stuff in [
                        (), (None),
                        (-1), (0), (1), (2),
                        (1, 2), (1, 2, 3),
                        range(3), 1j, object, self.test_cp15882,
                        (range(3)), (1j), (object), (self.test_cp15882),
                        (()), ((())),
                        ]:
            for i in range(2):
                x[stuff] = 1
                self.assertEqual(x[stuff], 1)
                del x[stuff]
                self.assertEqual(x, {})
                self.assertRaises(KeyError, x.__delitem__, stuff)

            for i in range(2):
                x[stuff] = 1
                self.assertEqual(x[stuff], 1)
                x.__delitem__(stuff)
                self.assertEqual(x, {})
                self.assertRaises(KeyError, x.__delitem__, stuff)

    def test_cp35348(self):
        empty = {}        # underlying type: EmptyDictionaryStorage
        emptied = {1:1}   # underlying type: CommonDictionaryStorage
        del emptied[1]
        not_empty = {42:1}

        #negative cases
        for bad_stuff in [
                            [1],
                            {}, {1:1}, {(1,2): 1},
                            set()]:
            try:
                dummy = bad_stuff in empty
                self.fail(str(bad_stuff) + " is unhashable")
            except TypeError:
                pass
            try:
                dummy = bad_stuff in emptied
                self.fail(str(bad_stuff) + " is unhashable")
            except TypeError:
                pass
            try:
                dummy = bad_stuff in not_empty
                self.fail(str(bad_stuff) + " is unhashable")
            except TypeError:
                pass

        class C1(object):
            pass
        c1=C1()
        class C2:
            pass
        c2=C2()

        #positive cases
        for stuff in [
                        (), (None),
                        (-1), (0), (1), (2),
                        (1, 2), (1, 2, 3),
                        range(3), 1j, object, self.test_cp35348,
                        (range(3)), (1j), (object), (self.test_cp35348),
                        (()), ((())), c1, c2,
                        ]:
            self.assertFalse(stuff in empty)
            self.assertFalse(stuff in emptied)
            self.assertFalse(stuff in not_empty)

        for stuff in [
                        (), (None),
                        (-1), (0), (1), (2),
                        (1, 2), (1, 2, 3),
                        range(3), 1j, object, self.test_cp35348,
                        (range(3)), (1j), (object), (self.test_cp35348),
                        (()), ((())), c1, c2,
                        ]:
            emptied[stuff] = 'test_cp35348'
            self.assertTrue(stuff in emptied)
            del emptied[stuff]
            self.assertEqual(len(empty), 0)
            not_empty[stuff] = 'test_cp35348'
            self.assertTrue(stuff in not_empty)
            del not_empty[stuff]
            self.assertEqual(len(not_empty), 1)

    def test_cp35667(self):
        try:
            self.assertFalse(type([]) in {})
            self.assertFalse(type({}) in {})
            d = {list:1, dict:2}
            self.assertTrue(list in d)
            self.assertTrue(dict in d)
        except Exception as ex:
            self.assertTrue(False, "unexpected exception: %s" % ex)


    def test_comparison_operators(self):
        x = {2:3}
        y = {2:4}
        for oper in ('__lt__', '__gt__', '__le__', '__ge__'):
            for data in (y, None, 1, 1.0, big(1), (), [], 1j, "abc"):
                self.assertEqual(getattr(x, oper)(data), NotImplemented)

    def test_cp16519(self):
        __main__ = __import__(__name__)
        __main__.Dict = {"1": "a"}
        self.assertEqual(__main__.Dict["1"], "a")
        del __main__.Dict

        import sys
        sys.Dict = {"1": "b"}
        self.assertEqual(sys.Dict["1"], "b")
        del sys.Dict

        with path_modifier(os.path.join(source_root(), 'tests', 'suite')):
            import testpkg1
            testpkg1.Dict = {"1": "c"}
            self.assertEqual(testpkg1.Dict["1"], "c")
            del testpkg1.Dict

    def test_dict_equality_lookup(self):
        """dictionaries check object equality before running normal equality"""
        class x(object):
            def __eq__(self, other):
                    return False
            def __ne__(self, other):
                    return True
            def __hash__(self):
                    return 0

        a = x()
        d = {}
        d[a] = 42
        self.assertEqual(d[a], 42)

    def test_missing(self):
        class Foo(dict):
            def __missing__(self, key):
                raise TypeError('Foo.__missing__ should not be called')

        f = Foo()

        self.assertEqual(f.setdefault(1, 2), 2)
        self.assertEqual(f.get(2), None)
        self.assertEqual(f.get(2, 3), 3)
        self.assertRaises(KeyError, f.pop, 3)
        self.assertEqual(f.pop(3, 4), 4)

        x = {2:3}
        for f in (Foo({'abc':3}), Foo()):
            self.assertTrue(x != f)
            self.assertTrue(f != x)

            self.assertEqual(x.__eq__(f), False)
            self.assertEqual(f.__eq__(x), False)


    def test_cp29914(self):
        self.assertEqual(dict(o=42), {'o':42})

    def test_cp32527(self):
        '''test for duplicate key in dict under specific hash value conditions'''
        d = {'1': 1, '2': 1, '3': 1, 'a7': 1, 'a8': 1}
        #d now has 7 buckets internally, and computed hash for a7 and a8 keys will land on same starting bucket index

        #recycle the a7 bucket
        d.pop('a7')

        #attempt to update the a8 bucket, which now comes after the recycled a7
        d['a8'] = 5

        #if working properly, there will now be a recycled bucket (former home of a7) and a single a8 bucket
        #if not working properly, there will instead be two a8 buckets
        expected = 1
        actual = list(d.keys()).count('a8')
        self.assertEqual(actual, expected)

    @skipUnlessIronPython()
    def test_cp34770(self):
        # Entries added with Int64/UInt64 should be findable with Python int
        from System import Int64, UInt64
        i64 = Int64(1110766100758387874)
        u64 = UInt64(9223372036854775808)

        m = {}
        m[i64] = 'a'
        self.assertEqual(m[1110766100758387874], 'a')

        m[u64] = 'b'
        self.assertEqual(m[9223372036854775808], 'b')

    def test_mappingproxy_str_subclass_key(self):
        class S(str): pass
        class C:
            x = 1

        for d, key, value in ((str.__dict__, '__len__', str.__dict__['__len__']), (C.__dict__, 'x', 1)):
            self.assertIn(S(key), d)
            self.assertIs(d.get(S(key)), value)
            self.assertIs(d[S(key)], value)
            self.assertNotIn(S('nope'), d)
            with self.assertRaises(KeyError):
                d[S('nope')]

        for key in (1, None, b'x'):
            self.assertNotIn(key, C.__dict__)
            self.assertIsNone(C.__dict__.get(key))

    def test_display_evaluation_order(self):
        order = []
        def log(x):
            order.append(x)
            return x

        self.assertEqual({log(1): log(2), log(3): log(4)}, {1: 2, 3: 4})
        self.assertEqual(order, [1, 2, 3, 4])

        order.clear()
        self.assertEqual({log('a'): log(1), **log({}), log('b'): log(2)}, {'a': 1, 'b': 2})
        self.assertEqual(order, ['a', 1, {}, 'b', 2])

        order.clear()
        self.assertEqual({log(1): log('a'), log('b'): log(2)}, {1: 'a', 'b': 2})
        self.assertEqual(order, [1, 'a', 'b', 2])

    def test_subclass_overriding_iter(self):
        """bpo-34320: a dict subclass overriding __iter__ is treated as a mapping"""
        class Mapping(dict):
            def __iter__(self): return iter(['a', 'b'])
            def keys(self): return ['a', 'b']
            def __getitem__(self, key): return key.upper()

        class KeysOnly(dict):
            def keys(self): return ['a']

        def f(**kwargs): return kwargs

        class Meta(type):
            def __new__(mcs, name, bases, ns, **kwargs): return super().__new__(mcs, name, bases, ns)
            def __init__(cls, name, bases, ns, **kwargs): cls.kwargs = kwargs

        for x in (Mapping(a=1, b=2, c=3), KeysOnly(a=1, b=2, c=3)):
            expected = {'a': 'A', 'b': 'B'} if isinstance(x, Mapping) else {'a': 1, 'b': 2, 'c': 3}
            d = {}
            d.update(x)
            self.assertEqual(d, expected)
            self.assertEqual(dict(x), expected)
            self.assertEqual(f(**x), expected)
            self.assertEqual(dict(**x), expected)
            self.assertEqual(eval("f(**x, **{})"), expected)
            self.assertEqual(eval("{**x}"), expected)
            self.assertEqual(x.copy(), expected)

            class C(metaclass=Meta, **x): pass
            self.assertEqual(C.kwargs, expected)

    def test_insertion_order(self):
        """https://github.com/IronLanguages/ironpython3/issues/1556"""
        keys = ['z', None, 3, 'a', (1, 2), 2.5, 'm']
        d = {}
        for key in keys: d[key] = key
        self.assertEqual(list(d), keys)
        self.assertEqual(list(d.values()), keys)
        self.assertEqual(list(d.items()), [(key, key) for key in keys])
        self.assertEqual(list(d.copy()), keys)
        self.assertEqual(list(dict(d)), keys)
        self.assertEqual(list(dict.fromkeys(keys)), keys)
        self.assertEqual(list({key: 1 for key in keys}), keys)
        self.assertEqual(list({'z': 1, None: 2, 3: 3, 'a': 4}), ['z', None, 3, 'a'])
        self.assertEqual(repr({'b': 1, 'a': 2}), "{'b': 1, 'a': 2}")

        d['z'] = 0
        self.assertEqual(list(d), keys)
        for key in ('z', None, (1, 2), 'm'):
            del d[key]
            d[key] = 1
        self.assertEqual(list(d), [3, 'a', 2.5, 'z', None, (1, 2), 'm'])

        d.update({'new': 1, 'a': 5})
        self.assertEqual(list(d), [3, 'a', 2.5, 'z', None, (1, 2), 'm', 'new'])
        d.clear()
        d['b'] = d['a'] = 1
        self.assertEqual(list(d), ['b', 'a'])

        d = dict.fromkeys(range(1000))
        for i in range(0, 1000, 2): del d[i]
        d.update(dict.fromkeys(range(2000, 1000, -1)))
        self.assertEqual(list(d), list(range(1, 1000, 2)) + list(range(2000, 1000, -1)))

    def test_popitem_order(self):
        d = {'b': 1, None: 2, 'a': 3}
        d['b'] = 4
        self.assertEqual([d.popitem() for _ in range(3)], [('a', 3), (None, 2), ('b', 4)])
        self.assertRaises(KeyError, d.popitem)

    def test_overwrite_keeps_key(self):
        d = {1: 'x'}
        d[1.0] = d[True] = 'y'
        self.assertEqual(repr(d), "{1: 'y'}")

    def test_eq_mutates_dict(self):
        class Key(object):
            def __init__(self, name): self.name = name
            def __hash__(self): return 1
            def __eq__(self, other):
                pending, actions[:] = list(actions), []
                for action in pending: action()
                return self.name == other.name
        actions = []

        def check(d, *names):
            self.assertEqual([k.name for k in d], list(names))
            self.assertEqual(len(d), len(names))
            for name in names: self.assertIn(Key(name), d)

        for count in (1, 50):
            added = ['n%d' % i for i in range(count)]
            def add():
                for name in added: d[Key(name)] = 1

            d = {Key('a'): 1}
            actions.append(add)
            d[Key('b')] = 1
            check(d, 'a', *(added + ['b']))

            d = {Key('a'): 1}
            d[Key('b')] = 1
            actions.append(add)
            del d[Key('b')]
            check(d, 'a', *added)

        d = {Key('a'): 1}
        actions.append(lambda: d.__setitem__(Key('b'), 1))
        d[Key('b')] = 2
        check(d, 'a', 'b')

        class Counting(Key):
            __hash__ = Key.__hash__
            def __eq__(self, other):
                d['count'] = d.get('count', 0) + 1
                d['temp'] = 1
                del d['temp']
                return self is other
        d = {}
        for i in range(5): d[Counting(i)] = i
        self.assertEqual(len(d), 6)
        self.assertEqual([v for k, v in d.items() if k != 'count'], list(range(5)))

    def test_eq_adds_and_removes_item(self):
        class Key(object):
            comparisons = 0
            def __hash__(self): return 1
            def __eq__(self, other):
                Key.comparisons += 1
                if Key.comparisons > 100000: raise AssertionError("too many comparisons")
                for i in range(temporary):
                    d['temp%d' % i] = i
                    del d['temp%d' % i]
                return self is other
        for temporary in (1, 2, 20):
            d = {}
            keys = [Key() for _ in range(20)]
            for key in keys: d[key] = 1
            self.assertEqual(len(d), 20)
            self.assertTrue(all(x is y for x, y in zip(d, keys)))
            for key in reversed(keys): del d[key]
            self.assertEqual(d, {})

    def test_eq_always_moves_item(self):
        class Key(object):
            comparisons = 0
            def __hash__(self): return 1
            def __eq__(self, other):
                Key.comparisons += 1
                if Key.comparisons > 10000: raise AssertionError("too many comparisons")
                value = d.pop(other)
                d[other] = value
                return False
        first = Key()
        d = {first: 1}
        for _ in range(20):
            Key.comparisons = 0
            with self.assertRaises(RuntimeError):
                d[Key()] = 2
            with self.assertRaises(RuntimeError):
                del d[Key()]
        self.assertEqual(list(d.items()), [(first, 1)])

    def test_eq_mutates_copied_dict(self):
        class Key(object):
            action = None
            def __init__(self, name): self.name = name
            def __hash__(self): return 1
            def __eq__(self, other):
                action, Key.action = Key.action, None
                if action: action()
                return self.name == other.name

        def add_and_remove():
            temporary = [Key('temp%d' % i) for i in range(50)]
            for key in temporary: source[key] = 1
            for key in temporary: del source[key]

        def readd(index):
            del source[keys[index]]
            source[keys[index]] = 1

        for action in (lambda: readd(0), lambda: readd(1), lambda: readd(2), add_and_remove):
            keys = [Key('a'), Key('b'), Key('c')]
            source = {key: 1 for key in keys}
            target = {Key('z'): 1}
            Key.action = staticmethod(action)
            target.update(source)
            self.assertEqual([key.name for key in target], ['z', 'a', 'b', 'c'])

    @skipUnlessIronPython()
    def test_add_remove_does_not_leak(self):
        from System import GC
        d = {'a': 1}
        before = GC.GetTotalMemory(True)
        for i in range(1000000):
            d[i] = i
            del d[i]
        self.assertLess(min(GC.GetTotalMemory(True) for _ in range(5)) - before, 12000000)
        self.assertEqual(list(d), ['a'])

    def test_concurrent_reads_of_small_dict(self):
        import threading
        dicts = [{}]
        done = threading.Event()
        def read():
            while not done.is_set(): dicts[0].get('x')
        threads = [threading.Thread(target=read) for _ in range(3)]
        for t in threads:
            t.daemon = True
            t.start()
        for i in range(300000):
            d = dict.fromkeys(['a'])
            dicts[0] = d
            d['b'] = 1
            d['c'] = 1
        done.set()
        for t in threads: t.join(10)
        self.assertFalse(any(t.is_alive() for t in threads))

    def test_concurrent_reads(self):
        import threading
        d = {i: i for i in range(5)}
        errors = []
        done = threading.Event()
        def read():
            while not done.is_set():
                for i in range(5):
                    try:
                        if d[i] != i: errors.append(i)
                    except KeyError:
                        pass
                    except Exception as e:
                        errors.append(e)
        threads = [threading.Thread(target=read) for _ in range(3)]
        for t in threads: t.start()
        try:
            for i in range(100000):
                d.clear()
                for i in range(4, -1, -1): d[i] = i
                d[None] = None
                del d[None]
        finally:
            done.set()
            for t in threads: t.join()
        self.assertEqual(errors, [])

    @skipUnlessIronPython()
    def test_none_key_clr_serialization(self):
        import clr
        if clr.IsNetCoreApp: self.skipTest("requires BinaryFormatter")
        d = {'b': 1, None: 2, 'a': 3}
        res = clr.Deserialize(*clr.Serialize(d))
        self.assertEqual(list(res.items()), list(d.items()))

run_test(__name__)
