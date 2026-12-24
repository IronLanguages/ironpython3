// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;

using IronPython.Runtime.Operations;

using Microsoft.Scripting;
using Microsoft.Scripting.Runtime;

namespace IronPython.Runtime.Exceptions {
    [PythonType("traceback")]
    [Serializable]
    public sealed class TraceBack {
        private readonly TraceBack _next;
        private readonly TraceBackFrame _frame;
        private int _line;

        public TraceBack(TraceBack nextTraceBack, TraceBackFrame fromFrame) {
            _next = nextTraceBack;
            _frame = fromFrame;
        }

        public TraceBack tb_next {
            get {
                return _next;
            }
        }

        public TraceBackFrame tb_frame {
            get {
                return _frame;
            }
        }

        public int tb_lineno {
            get {
                return _line;
            }
        }

        public int tb_lasti {
            get {
                return 0;   // not presently tracked
            }
        }

        internal void SetLine(int lineNumber) {
            _line = lineNumber;
        }

        /// <summary>
        /// returns string containing human readable representation of traceback
        /// </summary>
        internal string Extract() {
            var sb = new StringBuilder();
            var tb = this;
            while (tb != null) {
                var f = tb._frame;
                var lineno = tb._line;
                var co = f.f_code;
                var filename = co.co_filename;
                var name = co.co_name;
                sb.AppendFormat("  File \"{0}\", line {1}, in {2}{3}", filename, lineno, name, Environment.NewLine);
                tb = tb._next;
            }
            return sb.ToString();
        }
    }

    [PythonType("frame")]
    [DebuggerDisplay("Code = {f_code.co_name}, Line = {f_lineno}")]
    [Serializable]
    public sealed class TraceBackFrame {
        private readonly PythonTracebackListener _traceAdapter;
        private TracebackDelegate _trace;
        private object _traceObject;
        internal int _lineNo;
        private readonly PythonDebuggingPayload _debugProperties;
        private readonly Func<IDictionary<object, object>> _scopeCallback;

        private readonly PythonDictionary _globals;
        private readonly object _locals;
        private readonly FunctionCode _code;
        private readonly CodeContext/*!*/ _context;
        private readonly TraceBackFrame _back;

        // The holder through which the code of the frame publishes its current line, see FunctionStack.LineNumberHolder.
        private readonly LineNumberHolder _lineNumberHolder;

        internal TraceBackFrame(CodeContext/*!*/ context, PythonDictionary globals, object locals, FunctionCode code) {
            _globals = globals;
            _locals = locals;
            _code = code;
            _context = context;
            _lineNo = 1;
        }

        /// <param name="lineNumberHolder">The <see cref="FunctionStack.LineNumberHolder"/> of the entry of the frame, if any.</param>
        internal TraceBackFrame(CodeContext/*!*/ context, PythonDictionary globals, object locals, FunctionCode code, TraceBackFrame back, LineNumberHolder lineNumberHolder = default) {
            _globals = globals;
            _locals = locals;
            _code = code;
            _context = context;
            _back = back;
            _lineNo = 1;
            _lineNumberHolder = lineNumberHolder;
        }

        internal TraceBackFrame(PythonTracebackListener traceAdapter, FunctionCode code, TraceBackFrame back, PythonDebuggingPayload debugProperties, Func<IDictionary<object, object>> scopeCallback) {
            _traceAdapter = traceAdapter;
            _code = code;
            _back = back;
            _debugProperties = debugProperties;
            _scopeCallback = scopeCallback;
        }

        [SpecialName, PropertyMethod]
        public object Getf_trace() {
            if (_traceAdapter != null) {
                return _traceObject;
            } else {
                return null;
            }
        }

        [SpecialName, PropertyMethod]
        public void Setf_trace(object value) {
            _traceObject = value;
            _trace = (TracebackDelegate)Converter.ConvertToDelegate(value, typeof(TracebackDelegate));
        }

        [SpecialName, PropertyMethod]
        public void Deletef_trace() {
            Setf_trace(null);
        }

        public void clear() {
            // TODO: add actual implementation of clear
        }

        internal CodeContext Context {
            get {
                return _context;
            }
        }

        internal LineNumberHolder LineNumberHolder => _lineNumberHolder;

        internal TracebackDelegate TraceDelegate {
            get {
                if (_traceAdapter != null) {
                    return _trace;
                } else {
                    return null;
                }
            }
        }

        public PythonDictionary f_globals {
            get {
                object context;
                if (_scopeCallback != null &&
                    _scopeCallback().TryGetValue(Compiler.Ast.PythonAst.GlobalContextName, out context) && context != null) {
                    return ((CodeContext)context).GlobalDict;
                } else {
                    return _globals;
                }
            }
        }

        public object f_locals {
            get {
                if (_traceAdapter != null && _scopeCallback != null) {
                    if (_code.IsModule) {
                        // don't use the scope callback for locals in a module, use our globals dictionary instead
                        return f_globals;
                    }

                    return new PythonDictionary(new DebuggerDictionaryStorage(_scopeCallback()));
                } else {
                    return _locals;
                }
            }
        }

        public FunctionCode f_code {
            get {
                return _code;
            }
        }

        public object f_builtins {
            get {
                // a frame created by the trace listener has no context of its own, but the listener knows the language context
                PythonContext context = _context?.LanguageContext ?? _traceAdapter.PythonContext;
                return context.BuiltinModuleDict;
            }
        }

        public TraceBackFrame f_back {
            get {
                return _back;
            }
        }

        public object f_lineno {
            get {
                if (_traceAdapter != null) {
                    return _lineNo;
                } else {
                    return GetLineNumber();
                }
            }
            set {
                if (!(value is int)) {
                    throw PythonOps.ValueError("lineno must be an integer");
                }

                SetLineNumber((int)value);
            }
        }

        /// <summary>
        ///   Gets the current line of a frame that isn't traced.
        /// </summary>
        /// <remarks>
        ///   Code that publishes its line through a holder on the heap has its line read from there, on any thread, also after the code
        ///   finished. While the code of the frame runs, other compiled code publishes its line through the frame stack entry, which is
        ///   read only on the thread of the entry. Otherwise, the frame reports the line saved by <see cref="SaveLineNumber"/>, or 1 if no
        ///   line is known.
        /// </remarks>
        private unsafe int GetLineNumber() {
            if (!_lineNumberHolder.IsEmpty) {
                return _lineNumberHolder.GetLineNumber();
            }

            List<FunctionStack> stack = PythonOps.GetFunctionStackNoCreate();
            if (stack != null) {
                for (int i = stack.Count - 1; i >= 0; i--) {
                    FunctionStack entry = stack[i];
                    if (entry.Frame == this) {
                        if (entry.LineNumberPtr != 0) {
                            return *(int*)entry.LineNumberPtr;
                        }
                        break;
                    }
                }
            }
            return _lineNo;
        }

        /// <summary>
        ///   Saves the current line that the code of this frame publishes at <paramref name="lineNumberPtr"/>, the
        ///   <see cref="FunctionStack.LineNumberPtr"/> of its entry, if any, so that the frame still reports it after the entry is removed
        ///   from the frame stack.
        /// </summary>
        internal unsafe void SaveLineNumber(nint lineNumberPtr) {
            if (lineNumberPtr != 0) {
                _lineNo = *(int*)lineNumberPtr;
            }
        }

        private void SetLineNumber(int newLineNum) {
            if (_traceAdapter == null || PythonTracebackListener.CurrentTraceFrame != this) {
                throw PythonOps.ValueError("f_lineno can only be set by a trace function on the frame of the current event, other than a 'return' event");
            }

            FunctionCode funcCode = _debugProperties.Code;
#if FEATURE_NET_ASYNC
            // The body of an async function or async generator can only jump in a 'line' event, where it is suspended at a line, as in
            // CPython 3.11. Later versions jump in more events, which IronPython refuses: 3.12 in the 'call' event of a resumption, and
            // 3.13 in the 'return' event of a suspension.
            if ((funcCode.Flags & FunctionAttributes.Coroutine) != 0 &&
                PythonTracebackListener.CurrentTraceEvent != Microsoft.Scripting.Debugging.TraceEventKind.TracePoint) {
                throw PythonOps.ValueError("can only jump from a 'line' trace event");
            }
#endif
            Dictionary<int, Dictionary<int, bool>> loopAndFinallyLocations = _debugProperties.LoopAndFinallyLocations;
            Dictionary<int, bool> handlerLocations = _debugProperties.HandlerLocations;

            Dictionary<int, bool> currentLoopIds = null;
            bool inForLoopOrFinally = loopAndFinallyLocations != null && loopAndFinallyLocations.TryGetValue(_lineNo, out currentLoopIds);

            int originalNewLine = newLineNum;

            if (newLineNum < funcCode.Span.Start.Line) {
                throw PythonOps.ValueError("line {0} comes before the current code block", newLineNum);
            } else if (newLineNum > funcCode.Span.End.Line) {
                throw PythonOps.ValueError("line {0} comes after the current code block", newLineNum);
            }


            while (newLineNum <= funcCode.Span.End.Line) {
                var span = new SourceSpan(new SourceLocation(0, newLineNum, 1), new SourceLocation(0, newLineNum, Int32.MaxValue));

                // Check if we're jumping onto a handler
                bool handlerIsFinally;
                if (handlerLocations != null && handlerLocations.TryGetValue(newLineNum, out handlerIsFinally)) {
                    throw PythonOps.ValueError("can't jump to 'except' line");
                }

                // Check if we're jumping into a for-loop
                Dictionary<int, bool> jumpIntoLoopIds;
                if (loopAndFinallyLocations != null && loopAndFinallyLocations.TryGetValue(newLineNum, out jumpIntoLoopIds)) {
                    // If we're not in any loop already - then we can't jump into a loop
                    if (!inForLoopOrFinally) {
                        throw BadForOrFinallyJump(newLineNum, jumpIntoLoopIds);
                    }

                    // If we're in loops - we can only jump if we're not entering a new loop
                    foreach (int jumpIntoLoopId in jumpIntoLoopIds.Keys) {
                        if (!currentLoopIds.ContainsKey(jumpIntoLoopId)) {
                            throw BadForOrFinallyJump(newLineNum, currentLoopIds);
                        }
                    }
                } else if (currentLoopIds != null) {
                    foreach (bool isFinally in currentLoopIds.Values) {
                        if (isFinally) {
                            throw PythonOps.ValueError("can't jump out of 'finally block'");
                        }
                    }
                }

                if (_traceAdapter.PythonContext.TracePipeline.TrySetNextStatement(_code.co_filename, span)) {
                    _lineNo = newLineNum;
                    return;
                }

                ++newLineNum;
            }

            throw PythonOps.ValueError("line {0} is invalid jump location ({1} - {2} are valid)", originalNewLine, funcCode.Span.Start.Line, funcCode.Span.End.Line);
        }

        private static Exception BadForOrFinallyJump(int newLineNum, Dictionary<int, bool> jumpIntoLoopIds) {
            foreach (bool isFinally in jumpIntoLoopIds.Values) {
                if (isFinally) {
                    return PythonOps.ValueError("can't jump into 'finally block'");
                }
            }
            return PythonOps.ValueError("can't jump into 'for loop'");
        }
    }

    public delegate TracebackDelegate TracebackDelegate(TraceBackFrame frame, string result, object payload);
}
