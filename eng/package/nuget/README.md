IronPython Engine
=================

IronPython is an open-source implementation of the Python programming language that is tightly integrated with .NET. IronPython can use .NET and Python libraries, and other .NET languages can use Python code just as easily.

This package contains the IronPython engine that allows embedding an IronPython interpreter in a .NET application. The interpreted Python code can call the .NET code and can be called from the .NET code. This package does not contain the IronPython Standard Library, which is distributed separately as package `IronPython.StdLib`.

## Example

Execute Python code and call it from .NET code:

```cs
var eng = IronPython.Hosting.Python.CreateEngine();
var scope = eng.CreateScope();
eng.Execute(@"
def greetings(name):
    return 'Hello ' + name.title() + '!'
", scope);
dynamic greetings = scope.GetVariable("greetings");
System.Console.WriteLine(greetings("world"));
```

### Using the Python Standard Library

To import modules from the Python Standard Library (such as `json`, `os`, or `re`), install the `IronPython.StdLib` NuGet package alongside `IronPython`. It copies the standard library into a `lib` folder in your build output directory, which `Python.CreateEngine()` adds to `sys.path` relative to the entry assembly.

If the `lib` folder is in another location (or in hosts where the entry assembly location is unavailable, such as plugins, test runners, or single-file apps), add the path explicitly with `ScriptEngine.SetSearchPaths`:

```cs
using System;
using System.IO;
using IronPython.Hosting;

var engine = Python.CreateEngine();
var searchPaths = engine.GetSearchPaths();
searchPaths.Add(Path.Combine(AppContext.BaseDirectory, "lib"));
engine.SetSearchPaths(searchPaths);

engine.Execute(@"
import json
print(json.dumps({'greeting': 'Hello, world!'}))
");
```

You can also point `searchPaths.Add(...)` at a standalone IronPython `lib` directory or a `.zip` archive of the standard library.

## Differences with CPython

While compatibility with CPython is one of our main goals with IronPython 3, there are still some differences that may cause issues. See [Differences from CPython](https://github.com/IronLanguages/ironpython3/wiki/Differences-from-CPython) for details.

## Package compatibility

See the [Package compatibility](https://github.com/IronLanguages/ironpython3/wiki/Package-compatibility) document for information on compatibility with popular Python packages. Note that to run most packages, IronPython Standard Library must be present.
