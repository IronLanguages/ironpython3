// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

using IronPython.Runtime;
using IronPython.Runtime.Operations;

using Microsoft.Scripting;
using Microsoft.Scripting.Interpreter;
using Microsoft.Scripting.Utils;

using AstUtils = Microsoft.Scripting.Ast.Utils;
using LightLambdaExpression = Microsoft.Scripting.Ast.LightLambdaExpression;
using MSAst = System.Linq.Expressions;

namespace IronPython.Compiler.Ast {
    using Ast = MSAst.Expression;

    public class FunctionDefinition : ScopeStatement, IInstructionProvider {
        private readonly string _name;
        private readonly Parameter[] _parameters;
        internal PythonVariable _nameVariable;        // the variable that refers to the global __name__
        private LightLambdaExpression _dlrBody;       // the transformed body including all of our initialization, etc...
        internal bool _hasReturn;
        private static int _lambdaId;
        internal static readonly MSAst.ParameterExpression _functionParam = Ast.Parameter(typeof(PythonFunction), "$function");
        private static readonly MSAst.Expression _GetClosureTupleFromFunctionCall = MSAst.Expression.Call(null, typeof(PythonOps).GetMethod(nameof(PythonOps.GetClosureTupleFromFunction)), _functionParam);
        private static readonly MSAst.Expression _parentContext = new GetParentContextFromFunctionExpression();
        internal static readonly MSAst.LabelTarget _returnLabel = MSAst.Expression.Label(typeof(object), "return");

        public FunctionDefinition(string name, Parameter[] parameters, bool isAsync = false)
            : this(name, parameters, (Statement)null, isAsync) {
        }

        public FunctionDefinition(string name, Parameter[] parameters, Statement body, bool isAsync = false) {
            ContractUtils.RequiresNotNullItems(parameters, nameof(parameters));

            if (name == null) {
                _name = "<lambda$" + Interlocked.Increment(ref _lambdaId) + ">";
                IsLambda = true;
            } else {
                _name = name;
            }

            _parameters = parameters;
            Body = body;
            IsAsync = isAsync;
        }

        [Obsolete("sourceUnit is now ignored.  FunctionDefinitions should belong to a PythonAst which has a SourceUnit")]
        public FunctionDefinition(string name, Parameter[] parameters, SourceUnit sourceUnit)
            : this(name, parameters, (Statement)null) {
        }

        [Obsolete("sourceUnit is now ignored.  FunctionDefinitions should belong to a PythonAst which has a SourceUnit")]
        public FunctionDefinition(string name, Parameter[] parameters, Statement body, SourceUnit sourceUnit)
            : this(name, parameters, body) {
        }

        internal override MSAst.Expression LocalContext {
            get {
                if (NeedsLocalContext) {
                    return base.LocalContext;
                }

                return GlobalParent.LocalContext;
            }
        }
        public bool IsLambda { get; }

        public bool IsAsync { get; }

        public IList<Parameter> Parameters => _parameters;

        private string[] _parameterNames = null;

        internal override string[] ParameterNames => _parameterNames ??= ArrayUtils.ConvertAll(_parameters, val => val.Name);

        internal override int ArgCount {
            get {
                int argCount = 0;
                for (argCount = 0; argCount < _parameters.Length; argCount++) {
                    Parameter p = _parameters[argCount];
                    if (p.IsDictionary || p.IsList || p.IsKeywordOnly) break;
                }
                return argCount;
            }
        }

        internal override int KwOnlyArgCount {
            get {
                int kwOnlyArgCount = 0;
                for (int i = ArgCount; i < _parameters.Length; i++, kwOnlyArgCount++) {
                    Parameter p = _parameters[i];
                    if (p.IsDictionary || p.IsList) break;
                }
                return kwOnlyArgCount;
            }
        }

        public Statement Body { get; set; }

        internal override bool HasLineNumber => Body.CanThrow;

        public SourceLocation Header => GlobalParent.IndexToLocation(HeaderIndex);

        public int HeaderIndex { get; set; }

        public override string Name => _name;

        /// <summary>
        /// The name of the variable the function is bound to. It differs from <see cref="Name"/>
        /// if the name is private and gets mangled because it is defined in a class.
        /// </summary>
        internal string BindingName {
            get => _bindingName ?? Name;
            set => _bindingName = value;
        }
        private string _bindingName;

        public IList<Expression> Decorators { get; internal set; }

        public Expression ReturnAnnotation { get; internal set; }

#if FEATURE_NET_ASYNC
        // Under .NET-async, async functions are compiled directly to a Task<object?> via the DLR's AsyncExpression
        // rather than reused through the generator state machine, so IsAsync does not imply generator-shaped emission.
        internal override bool IsGeneratorMethod => IsGenerator;

        // Async-generator (PEP 525) channels. The StrongBox *values* are per-async-generator instance,
        // allocated per stack frame at runtime in the function body.
        // Declared/assigned in the body, captured by the generator (its yields read them through Parent),
        // and handed to the PythonAsyncGenerator wrapper, which writes them before each resume:
        //   AsyncSendSlot  — the value of `x = yield z` (asend(v); None for __anext__/async for).
        //   AsyncThrowSlot — an exception to rethrow at the yield resume point (athrow/aclose).
        private readonly MSAst.ParameterExpression _asyncSendSlot = MSAst.Expression.Variable(typeof(StrongBox<object>), "$asyncSend");
        private readonly MSAst.ParameterExpression _asyncThrowSlot = MSAst.Expression.Variable(typeof(StrongBox<Exception>), "$asyncThrow");

        internal MSAst.ParameterExpression AsyncSendSlot => _asyncSendSlot;
        internal MSAst.ParameterExpression AsyncThrowSlot => _asyncThrowSlot;

        // The AsyncBodyFrame of an async body that pushes its own frame, one per call. Declared in the function that creates the coroutine
        // or async generator, captured by the async body, which hands its frame over to it, and set as the observer of the body's driver,
        // so that the frame moves along with the body.
        private readonly MSAst.ParameterExpression _asyncFrame = MSAst.Expression.Variable(typeof(AsyncBodyFrame), "$asyncFrame");
#else
        internal override bool IsGeneratorMethod => IsGenerator || IsAsync;
#endif

        /// <summary>
        /// The function is a generator
        /// </summary>
        public bool IsGenerator { get; set; }

        internal bool IsGeneratorExpression { get; set; }

        internal bool GeneratorStop { get; set; }

        /// <summary>
        /// Called by parser to mark that this function can set sys.exc_info().
        /// An alternative technique would be to just walk the body after the parse and look for a except block.
        ///
        /// true if this function can set sys.exc_info(). Only functions with an except block can set that.
        /// </summary>
        internal bool CanSetSysExcInfo { private get; set; }

        /// <summary>
        /// true if the function contains try/finally, used for generator optimization
        /// </summary>
        internal bool ContainsTryFinally { get; set; }

        /// <summary>
        /// The variable corresponding to the function name or null for lambdas
        /// </summary>
        internal PythonVariable PythonVariable { get; set; }

        internal override bool ExposesLocalVariable(PythonVariable variable) {
            return NeedsLocalsDictionary
                || (ContainsSuperCall && variable.Kind is VariableKind.Parameter
                        && _parameters is not null && _parameters.Length > 0
                        && _parameters[0].PythonVariable == variable);
        }

        internal override FunctionAttributes Flags {
            get {
                FunctionAttributes fa = FunctionAttributes.None;
                if (_parameters != null) {
                    int i;
                    for (i = 0; i < _parameters.Length; i++) {
                        Parameter p = _parameters[i];
                        if (p.IsDictionary || p.IsList) break;
                    }
                    // Check for the list and dictionary parameters, which must be the last(two)
                    if (i < _parameters.Length && _parameters[i].IsList) {
                        i++;
                        fa |= FunctionAttributes.ArgumentList;
                    }
                    if (i < _parameters.Length && _parameters[i].IsDictionary) {
                        i++;
                        fa |= FunctionAttributes.KeywordDictionary;
                    }

                    // All parameters must now be exhausted
                    Debug.Assert(i == _parameters.Length);
                }

                if (CanSetSysExcInfo) {
                    fa |= FunctionAttributes.CanSetSysExcInfo;
                }

                if (ContainsTryFinally) {
                    fa |= FunctionAttributes.ContainsTryFinally;
                }

#if FEATURE_NET_ASYNC
                if (IsGenerator) {
                    fa |= FunctionAttributes.Generator;
                }
#else
                if (IsGenerator || IsAsync) {
                    fa |= FunctionAttributes.Generator;
                }
#endif

                if (IsAsync) {
                    fa |= FunctionAttributes.Coroutine;
                }

                if (GeneratorStop) {
                    fa |= FunctionAttributes.GeneratorStop;
                }

                return fa;
            }
        }

        internal override void AddFreeVariable(PythonVariable variable, bool accessedInScope) {
            if (!accessedInScope) {
                ContainsNestedFreeVariables = true;
            }
            base.AddFreeVariable(variable, accessedInScope);
        }

        internal override bool TryBindOuter(ScopeStatement from, PythonReference reference, out PythonVariable variable) {
            // Functions expose their locals to direct access
            if (TryGetVariable(reference.Name, out variable) && variable.Kind != VariableKind.Nonlocal) {
                variable.AccessedInNestedScope = true;

                if (variable.Kind == VariableKind.Local || variable.Kind == VariableKind.Parameter) {
                    from.AddFreeVariable(variable, true);

                    for (ScopeStatement scope = from.Parent; scope != this; scope = scope.Parent) {
                        scope.AddFreeVariable(variable, false);
                    }

                    AddCellVariable(variable);
                    ContainsNestedFreeVariables = true;
                } else {
                    from.AddReferencedGlobal(reference.Name);
                }
                return true;
            }
            return false;
        }

        internal override PythonVariable BindReference(PythonNameBinder binder, PythonReference reference) {
            PythonVariable variable;

            // First try variables local to this scope
            if (TryGetVariable(reference.Name, out variable)) {
                if (variable.Kind == VariableKind.Global) {
                    AddReferencedGlobal(reference.Name);
                }

                if (variable.Kind != VariableKind.Nonlocal) {
                    return variable;
                }
            }

            // Try to bind in outer scopes
            bool stopAtGlobal = variable?.Kind == VariableKind.Nonlocal;
            if (TryBindOuterScopes(this, reference, out variable, stopAtGlobal)) {
                return variable;
            }

            return null;
        }


        internal override void Bind(PythonNameBinder binder) {
            base.Bind(binder);
            Verify(binder);

            if (((PythonContext)binder.Context.SourceUnit.LanguageContext).PythonOptions.FullFrames) {
                // force a dictionary if we have enabled full frames for sys._getframe support
                NeedsLocalsDictionary = true;
            }
        }

        internal override void FinishBind(PythonNameBinder binder) {
            foreach (var param in _parameters) {
                _variableMapping[param.PythonVariable] = param.FinishBind(forceClosureCell: ExposesLocalVariable(param.PythonVariable));
            }
            base.FinishBind(binder);
        }

        private void Verify(PythonNameBinder binder) {
            if (ContainsImportStar) {
                binder.ReportSyntaxError("import * only allowed at module level", this);
            }
        }

        /// <summary>
        /// Pulls the closure tuple from our function/generator which is flowed into each function call.
        /// </summary>
        internal override MSAst.Expression/*!*/ GetParentClosureTuple() {
            return _GetClosureTupleFromFunctionCall;
        }

        public override MSAst.Expression Reduce() {
            Debug.Assert(PythonVariable != null, "Shouldn't be called by lambda expression");

            MSAst.Expression function = MakeFunctionExpression();
            return GlobalParent.AddDebugInfoAndVoid(
                AssignValue(Parent.GetVariableExpression(PythonVariable), function),
                StatementSpan
            );
        }

        // The span of the sequence point of the statement: from its start to the end of its header.
        private SourceSpan StatementSpan => new SourceSpan(GlobalParent.IndexToLocation(StartIndex), Header);

        /// <summary>
        /// Returns an expression which creates the function object.
        /// </summary>
        internal MSAst.Expression MakeFunctionExpression() {
            var defaults = new List<MSAst.Expression>();
            var kwdefaults = new List<MSAst.Expression>();
            var annotations = new List<MSAst.Expression>();

            if (ReturnAnnotation != null) {
                annotations.Add(Ast.Constant("return", typeof(string)));
                annotations.Add(AstUtils.Convert(ReturnAnnotation, typeof(object)));
            }

            foreach (var param in _parameters) {
                if (param.Kind == ParameterKind.Normal && param.DefaultValue != null) {
                    defaults.Add(AstUtils.Convert(param.DefaultValue, typeof(object)));
                }

                if (param.Kind == ParameterKind.KeywordOnly && param.DefaultValue != null) {
                    kwdefaults.Add(Ast.Constant(param.Name, typeof(string)));
                    kwdefaults.Add(AstUtils.Convert(param.DefaultValue, typeof(object)));
                }

                if (param.Annotation != null) {
                    annotations.Add(Ast.Constant(param.Name, typeof(string)));
                    annotations.Add(AstUtils.Convert(param.Annotation, typeof(object)));
                }
            }

            MSAst.Expression funcCode = GlobalParent.Constant(GetOrMakeFunctionCode());
            FuncCodeExpr = funcCode;

            MSAst.Expression ret;
            if (EmitDebugFunction()) {
                LightLambdaExpression code = CreateFunctionLambda();

                // we need to compile all of the debuggable code together at once otherwise mdbg gets confused.  If we're
                // in tracing mode we'll still compile things one off though just to keep things simple.  The code will still
                // be debuggable but naive debuggers like mdbg will have more issues.
                ret = Ast.Call(
                    AstMethods.MakeFunctionDebug,                                                   // method
                    Parent.LocalContext,                                                            // 1. Emit CodeContext
                    FuncCodeExpr,                                                                   // 2. FunctionCode
                    ((IPythonGlobalExpression)GetVariableExpression(_nameVariable)).RawValue(),     // 3. module name
                    defaults.Count == 0 ?                                                           // 4. default values
                        AstUtils.Constant(null, typeof(object[])) :
                        (MSAst.Expression)Ast.NewArrayInit(typeof(object), defaults),
                    kwdefaults.Count == 0 ? AstUtils.Constant(null, typeof(PythonDictionary)) :
                        (MSAst.Expression)Ast.Call(                                                 // 5. kwdefaults
                            AstMethods.MakeDictFromKeyValueItems,
                            Ast.NewArrayInit(
                                typeof(object),
                                kwdefaults
                            )
                        ),
                    annotations.Count == 0 ? AstUtils.Constant(null, typeof(PythonDictionary)) :
                        (MSAst.Expression)Ast.Call(                                                 // 6. annotations
                            AstMethods.MakeDictFromKeyValueItems,
                            Ast.NewArrayInit(
                                typeof(object),
                                annotations
                            )
                        ),
#if FEATURE_NET_ASYNC
                    // Async generators are lowered via AsyncEnumerableExpression in the body,
                    // so they must not be wrapped as a PythonGenerator here — only plain (non-async) generators are.
                    (IsGenerator && !IsAsync) ?
#else
                    (IsGenerator || IsAsync) ?
#endif
                        (MSAst.Expression)new PythonGeneratorExpression(code, GlobalParent.PyContext.Options.CompilationThreshold, IsAsync) :
                        (MSAst.Expression)code
                );
            } else {
                ret = Ast.Call(
                    AstMethods.MakeFunction,                                                        // method
                    Parent.LocalContext,                                                            // 1. Emit CodeContext
                    FuncCodeExpr,                                                                   // 2. FunctionCode
                    ((IPythonGlobalExpression)GetVariableExpression(_nameVariable)).RawValue(),     // 3. module name
                    defaults.Count == 0 ?                                                           // 4. default values
                        AstUtils.Constant(null, typeof(object[])) :
                        (MSAst.Expression)Ast.NewArrayInit(typeof(object), defaults),
                    kwdefaults.Count == 0 ? AstUtils.Constant(null, typeof(PythonDictionary)) :
                        (MSAst.Expression)Ast.Call(                                                 // 5. kwdefaults
                            AstMethods.MakeDictFromKeyValueItems,
                            Ast.NewArrayInit(
                                typeof(object),
                                kwdefaults
                            )
                        ),
                    annotations.Count == 0 ? AstUtils.Constant(null, typeof(PythonDictionary)) :
                        (MSAst.Expression)Ast.Call(                                                 // 6. annotations
                            AstMethods.MakeDictFromKeyValueItems,
                            Ast.NewArrayInit(
                                typeof(object),
                                annotations
                            )
                        )
                );
            }

            return AddDecorators(ret, Decorators);
        }

        #region IInstructionProvider Members

        void IInstructionProvider.AddInstructions(LightCompiler compiler) {
            if (Decorators != null) {
                // decorators aren't supported, skip using the optimized instruction.
                compiler.Compile(Reduce());
                return;
            }

            // currently needed so we can later compile
            MSAst.Expression funcCode = GlobalParent.Constant(GetOrMakeFunctionCode());
            FuncCodeExpr = funcCode;

            var variable = Parent.GetVariableExpression(PythonVariable);

            // The same sequence point as in Reduce. A loop that the interpreter compiles reduces the statement again, and finds the line of
            // its sequence point only among those that the interpreter recorded (see LoopCompiler in the DLR).
            SourceSpan span = StatementSpan;
            if (span.IsValid) {
                compiler.Compile(Ast.DebugInfo(GlobalParent.Document, span.Start.Line, span.Start.Column, span.End.Line, span.End.Column));
            }

            CompileAssignment(compiler, variable, CreateFunctionInstructions);

            if (span.IsValid) {
                compiler.Compile(Ast.ClearDebugInfo(GlobalParent.Document));
            }
        }

        private void CreateFunctionInstructions(LightCompiler compiler) {
            // emit context if we have a special local context
            CodeContext globalContext = null;

            compiler.Compile(Parent.LocalContext);

            // emit name if necessary
            PythonGlobal globalName = null;
            if (GetVariableExpression(_nameVariable) is PythonGlobalVariableExpression name) {
                globalName = name.Global;
            } else {
                compiler.Compile(((IPythonGlobalExpression)GetVariableExpression(_nameVariable)).RawValue());
            }

            // emit defaults
            int defaultCount = 0;
            for (int i = _parameters.Length - 1; i >= 0; i--) {
                var param = _parameters[i];
                if (param.Kind == ParameterKind.Normal && param.DefaultValue != null) {
                    compiler.Compile(AstUtils.Convert(param.DefaultValue, typeof(object)));
                    defaultCount++;
                }
            }

            // emit kwdefaults
            int kwdefaultCount = 0;
            for (int i = _parameters.Length - 1; i >= 0; i--) {
                var param = _parameters[i];
                if (param.Kind == ParameterKind.KeywordOnly && param.DefaultValue != null) {
                    compiler.Compile(AstUtils.Convert(param.DefaultValue, typeof(object)));
                    compiler.Compile(AstUtils.Constant(param.Name, typeof(string)));
                    kwdefaultCount++;
                }
            }

            // emit annotations
            int annotationCount = 0;
            if (ReturnAnnotation != null) {
                compiler.Compile(AstUtils.Convert(ReturnAnnotation, typeof(object)));
                compiler.Compile(AstUtils.Constant("return", typeof(string)));
                annotationCount++;
            }

            for (int i = _parameters.Length - 1; i >= 0; i--) {
                var param = _parameters[i];
                if (param.Annotation != null) {
                    compiler.Compile(AstUtils.Convert(param.Annotation, typeof(object)));
                    compiler.Compile(AstUtils.Constant(param.Name, typeof(string)));
                    annotationCount++;
                }
            }

            compiler.Instructions.Emit(new FunctionDefinitionInstruction(globalContext, this, defaultCount, kwdefaultCount, annotationCount, globalName));
        }

        private static void CompileAssignment(LightCompiler compiler, MSAst.Expression variable, Action<LightCompiler> compileValue) {
            var instructions = compiler.Instructions;

            ClosureExpression closure = variable as ClosureExpression;
            if (closure != null) {
                compiler.Compile(closure.ClosureCell);
            }
            LookupGlobalVariable lookup = variable as LookupGlobalVariable;
            if (lookup != null) {
                compiler.Compile(lookup.CodeContext);
                instructions.EmitLoad(lookup.Name);
            }

            compileValue(compiler);

            if (closure != null) {
                instructions.EmitStoreField(ClosureExpression._cellField);
                return;
            }
            if (lookup != null) {
                var setter = typeof(PythonOps).GetMethod(lookup.IsLocal ? nameof(PythonOps.SetLocal) : nameof(PythonOps.SetGlobal));
                instructions.Emit(CallInstruction.Create(setter));
                return;
            }

            if (variable is MSAst.ParameterExpression functionValueParam) {
                instructions.EmitStoreLocal(compiler.Locals.GetLocalIndex(functionValueParam));
                return;
            }

            if (variable is PythonGlobalVariableExpression globalVar) {
                instructions.Emit(new PythonSetGlobalInstruction(globalVar.Global));
                instructions.EmitPop();
                return;
            }
            Debug.Assert(false, "Unsupported variable type for light compiling function");
        }

        private class FunctionDefinitionInstruction : Instruction {
            private readonly FunctionDefinition _def;
            private readonly int _defaultCount;
            private readonly CodeContext _context;
            private readonly PythonGlobal _name;
            private readonly int _kwdefaultCount;
            private readonly int _annotationCount;

            public FunctionDefinitionInstruction(CodeContext context, FunctionDefinition/*!*/ definition, int defaultCount, int kwdefaultCount, int annotationCount, PythonGlobal name) {
                Assert.NotNull(definition);

                _context = context;
                _defaultCount = defaultCount;
                _def = definition;
                _name = name;
                _kwdefaultCount = kwdefaultCount;
                _annotationCount = annotationCount;
            }

            public override int Run(InterpretedFrame frame) {
                PythonDictionary annotations = null;
                if (_annotationCount > 0) {
                    annotations = new PythonDictionary();
                    for (int i = 0; i < _annotationCount; i++) {
                        annotations.Add(frame.Pop(), frame.Pop());
                    }
                }

                PythonDictionary kwdefaults = null;
                if (_kwdefaultCount > 0) {
                    kwdefaults = new PythonDictionary();
                    for (int i = 0; i < _kwdefaultCount; i++) {
                        kwdefaults.Add(frame.Pop(), frame.Pop());
                    }
                }

                object[] defaults;
                if (_defaultCount > 0) {
                    defaults = new object[_defaultCount];
                    for (int i = 0; i < _defaultCount; i++) {
                        defaults[i] = frame.Pop();
                    }
                } else {
                    defaults = [];
                }

                object modName;
                if (_name != null) {
                    modName = _name.RawValue;
                } else {
                    modName = frame.Pop();
                }

                CodeContext context = (CodeContext)frame.Pop();

                frame.Push(PythonOps.MakeFunction(context, _def.FunctionCode, modName, defaults, kwdefaults, annotations));

                return +1;
            }

            public override int ConsumedStack {
                get {
                    return _defaultCount + (_kwdefaultCount * 2) + (_annotationCount * 2) +
                        (_context == null ? 1 : 0) +
                        (_name    == null ? 1 : 0);
                }
            }

            public override int ProducedStack => 1;
        }

        #endregion

        /// <summary>
        /// Creates the LambdaExpression which is the actual function body.
        /// </summary>
        private LightLambdaExpression EnsureFunctionLambda() {
            if (_dlrBody == null) {
                PerfTrack.NoteEvent(PerfTrack.Categories.Compiler, "Creating FunctionBody");
                _dlrBody = CreateFunctionLambda();
            }

            return _dlrBody;
        }

        internal override Delegate OriginalDelegate {
            get {
                Delegate originalDelegate;
                bool needsWrapperMethod = _parameters.Length > PythonCallTargets.MaxArgs;
                GetDelegateType(_parameters, needsWrapperMethod, out originalDelegate);
                return originalDelegate;
            }
        }

        internal override string ScopeDocumentation => GetDocumentation(Body);

        /// <summary>
        /// Creates the LambdaExpression which implements the body of the function.
        ///
        /// The functions signature is either "object Function(PythonFunction, ...)"
        /// where there is one object parameter for each user defined parameter or
        /// object Function(PythonFunction, object[]) for functions which take more
        /// than PythonCallTargets.MaxArgs arguments.
        /// </summary>
        private LightLambdaExpression CreateFunctionLambda() {
            bool needsWrapperMethod = _parameters.Length > PythonCallTargets.MaxArgs;
            Type delegateType = GetDelegateType(_parameters, needsWrapperMethod, out _);

            MSAst.ParameterExpression localContext = null;
            ReadOnlyCollectionBuilder<MSAst.ParameterExpression> locals = new ReadOnlyCollectionBuilder<MSAst.ParameterExpression>();
            if (NeedsLocalContext) {
                localContext = LocalCodeContextVariable;
                locals.Add(localContext);
            }

            MSAst.ParameterExpression[] parameters = CreateParameters(needsWrapperMethod, locals);

            List<MSAst.Expression> init = new List<MSAst.Expression>();

            foreach (var param in _parameters) {
                if (GetVariableExpression(param.PythonVariable) is IPythonVariableExpression pyVar) {
                    var varInit = pyVar.Create();
                    if (varInit != null) {
                        init.Add(varInit);
                    }
                }
            }

            // Transform the parameters.
            init.Add(Ast.ClearDebugInfo(GlobalParent.Document));

            locals.Add(PythonAst._globalContext);
            init.Add(Ast.Assign(PythonAst._globalContext, new GetGlobalContextExpression(_parentContext)));

            GlobalParent.PrepareScope(locals, init);

            // Create variables and references. Since references refer to
            // parameters, do this after parameters have been created.

            CreateFunctionVariables(locals, init);

            // Initialize parameters - unpack tuples.
            // Since tuples unpack into locals, this must be done after locals have been created.
            InitializeParameters(init, needsWrapperMethod, parameters);

            List<MSAst.Expression> statements = new List<MSAst.Expression>();

            // Add beginning sequence point: the location of the 'call' trace event. Async functions included, since this is their body too;
            // their outer factory, which only creates the coroutine, is not traced (as in CPython).
            statements.Add(MakeFunctionEntrySequencePoint(StartIndex));


            // Whether the body runs in a PythonGenerator, which drives it through the generator rewriter's state machine.
#if FEATURE_NET_ASYNC
            // Async functions and async generators have no backing PythonGenerator: they lower to a Task via AsyncExpression,
            // or to an IAsyncEnumerable via AsyncEnumerableExpression.
            bool inPythonGenerator = IsGenerator && !IsAsync;
#else
            bool inPythonGenerator = IsGenerator || IsAsync;
#endif

            // For generators/coroutines, we need to do a check before the first statement for Generator.Throw() / Generator.Close().
            // The exception traceback needs to come from the generator's method body, and so we must do the check and throw
            // from inside the generator.
            if (inPythonGenerator) {
                MSAst.Expression s1 = YieldExpression.CreateCheckThrowExpression(SourceSpan.None);
                statements.Add(s1);
            }

            if (Body.CanThrow && !(Body is SuiteStatement) && Body.StartIndex != -1) {
                statements.Add(UpdateLineNumber(GlobalParent.IndexToLocation(Body.StartIndex).Line));
            }

            statements.Add(Body);
            MSAst.Expression body = Ast.Block(statements);

#if FEATURE_NET_ASYNC
            MSAst.ParameterExpression asyncFrame = null;
#endif
            if (Body.CanThrow && GlobalParent.PyContext.PythonOptions.Frames) {
                MSAst.Expression codeObject = Ast.Property(_functionParam, typeof(PythonFunction).GetProperty(nameof(PythonFunction.__code__)));
                if (inPythonGenerator) {
                    body = AddGeneratorFrame(LocalContext, codeObject, body, publishLineNumber: HasLineNumber);
#if FEATURE_NET_ASYNC
                } else if (IsAsync) {
                    asyncFrame = _asyncFrame;
                    body = AddAsyncFrame(LocalContext, asyncFrame, codeObject, body, publishLineNumber: HasLineNumber);
#endif
                } else {
                    body = AddFrame(LocalContext, codeObject, body, publishLineNumber: HasLineNumber);
                    locals.Add(FunctionStackVariable);
                }
            }

            body = AddProfiling(body);
            body = WrapScopeStatements(body, Body.CanThrow);
            body = Ast.Block(body, AstUtils.Empty());
            body = AddReturnTarget(body);

#if FEATURE_NET_ASYNC
            // Under .NET-async, an `async def` body returns a PythonCoroutine wrapping a Task<object?>.
            if (IsAsync) {
                if (IsGenerator) {
                    // Async generator: the body has both `await` and `yield`. Lower it to an
                    // IAsyncEnumerable<object?> via AsyncEnumerableExpression, sharing the generator label so
                    // the body's yields and the rewritten awaits land in one generator, then wrap it in a
                    // PythonAsyncGenerator. The send/throw slots are per-generator StrongBoxes captured by the
                    // generator (the body's yields read them) AND handed to the wrapper, which writes them
                    // before each resume — see AsyncSendSlot / AsyncThrowSlot.
                    var cts = MSAst.Expression.Variable(typeof(CancellationTokenSource), "$cts");
                    var ctToken = MSAst.Expression.Property(cts, nameof(CancellationTokenSource.Token));
                    var sendSlot = AsyncSendSlot;
                    var throwSlot = AsyncThrowSlot;
                    var asyncBody = AstUtils.AsyncEnumerable(Name, body, GeneratorLabel, interrupts: null, ctToken);
                    if (asyncFrame is not null) {
                        asyncBody = asyncBody.WithObserver(asyncFrame);
                    }
                    body = MSAst.Expression.Block(
                        [cts, sendSlot, throwSlot],
                        MSAst.Expression.Assign(cts, MSAst.Expression.New(typeof(CancellationTokenSource))),
                        MSAst.Expression.Assign(sendSlot, MSAst.Expression.New(typeof(StrongBox<object>))),
                        MSAst.Expression.Assign(throwSlot, MSAst.Expression.New(typeof(StrongBox<Exception>))),
                        Ast.Call(
                            AstMethods.MakeAsyncGenerator,
                            _functionParam,
                            asyncBody,
                            sendSlot,
                            throwSlot,
                            cts));
                } else {
                    // Plain async def: the body returns a PythonCoroutine wrapping a Task<object?>.
                    // Lazy start: hand MakeAsyncCoroutine a thunk (Func<Task<object?>>) instead of an already-running Task,
                    // so the body doesn't execute until the coroutine is first driven (send/AsTask).
                    // This makes calling an async def side-effect-free (PEP 492) and lets the body's first await capture the driver's SynchronizationContext
                    // rather than whatever context happened to be current at construction.
                    // The AsyncInterruptSource is shared by AsyncExpression, which threads it into AsyncHelpers.DriveAsync,
                    // and PythonCoroutine, which uses it to implement coro.throw(exc).
                    var interrupts = MSAst.Expression.Variable(typeof(Microsoft.Scripting.Runtime.AsyncInterruptSource), "$interrupts");
                    var asyncBody = AstUtils.Async(Name, body, interrupts);
                    if (asyncFrame is not null) {
                        asyncBody = asyncBody.WithObserver(asyncFrame);
                    }
                    body = MSAst.Expression.Block(
                        [interrupts],
                        MSAst.Expression.Assign(interrupts, MSAst.Expression.New(typeof(Microsoft.Scripting.Runtime.AsyncInterruptSource))),
                        Ast.Call(
                            AstMethods.MakeAsyncCoroutine,
                            _functionParam,
                            MSAst.Expression.Lambda<Func<Task<object>>>(asyncBody),
                            interrupts));
                }
                if (asyncFrame is not null) {
                    // A new AsyncBodyFrame for each call, so that each coroutine or async generator moves its own frame.
                    body = MSAst.Expression.Block(
                        [asyncFrame],
                        MSAst.Expression.Assign(asyncFrame, MSAst.Expression.New(typeof(AsyncBodyFrame))),
                        body);
                }
            }
#endif

            MSAst.Expression bodyStmt = body;
            if (localContext != null) {
                var createLocal = CreateLocalContext(_parentContext);

                init.Add(
                    Ast.Assign(
                        localContext,
                        createLocal
                    )
                );
            }

            init.Add(bodyStmt);

            bodyStmt = Ast.Block(init);

            // wrap a scope if needed
            bodyStmt = Ast.Block(locals.ToReadOnlyCollection(), bodyStmt);

#pragma warning disable CA2263 // Prefer generic overload when type is known
            return AstUtils.LightLambda(
                typeof(object),
                delegateType,
                AddDefaultReturn(bodyStmt, typeof(object)),
                Name + "$" + Interlocked.Increment(ref _lambdaId),
                parameters
            );
#pragma warning restore CA2263 // Prefer generic overload when type is known
        }

        internal override LightLambdaExpression GetLambda() => EnsureFunctionLambda();

        internal FunctionCode FunctionCode => GetOrMakeFunctionCode();

        private MSAst.Expression MakeFunctionEntrySequencePoint(int index) {
            var loc = GlobalParent.IndexToLocation(index);
            return GlobalParent.AddDebugInfo(
                AstUtils.Empty(),
                new SourceSpan(new SourceLocation(0, loc.Line, loc.Column), new SourceLocation(0, loc.Line, int.MaxValue)));
        }

        private static MSAst.Expression/*!*/ AddDefaultReturn(MSAst.Expression/*!*/ body, Type returnType) {
            if (body.Type == typeof(void) && returnType != typeof(void)) {
                body = Ast.Block(body, Ast.Default(returnType));
            }
            return body;
        }

        private MSAst.ParameterExpression[] CreateParameters(bool needsWrapperMethod, ReadOnlyCollectionBuilder<MSAst.ParameterExpression> locals) {
            MSAst.ParameterExpression[] parameters;
            if (needsWrapperMethod) {
                parameters = new[] { _functionParam, Ast.Parameter(typeof(object[]), "allArgs") };
                foreach (var param in _parameters) {
                    locals.Add(param.ParameterExpression);
                }
            } else {
                parameters = new MSAst.ParameterExpression[_parameters.Length + 1];
                for (int i = 1; i < parameters.Length; i++) {
                    parameters[i] = _parameters[i - 1].ParameterExpression;
                }
                parameters[0] = _functionParam;
            }
            return parameters;
        }

        internal void CreateFunctionVariables(ReadOnlyCollectionBuilder<MSAst.ParameterExpression> locals, List<MSAst.Expression> init) {
            CreateVariables(locals, init);
        }

        internal MSAst.Expression/*!*/ AddReturnTarget(MSAst.Expression/*!*/ expression) {
            if (_hasReturn) {
                return Ast.Label(_returnLabel, AstUtils.Convert(expression, typeof(object)));
            }

            return expression;
        }

        internal override string ProfilerName {
            get {
                var sb = new StringBuilder("def ");
                sb.Append(Name);
                sb.Append('(');
                bool comma = false;
                foreach (var p in _parameters) {
                    if (comma) {
                        sb.Append(", ");
                    } else {
                        comma = true;
                    }
                    sb.Append(p.Name);
                }
                sb.Append(')');
                return sb.ToString();
            }
        }

        private bool EmitDebugFunction() => EmitDebugSymbols && !GlobalParent.PyContext.EnableTracing;

        internal override IList<string> GetVarNames() {
            List<string> res = new List<string>();

            foreach (Parameter p in _parameters) {
                res.Add(p.Name);
            }

            AppendVariables(res);

            return res;
        }

        private void InitializeParameters(List<MSAst.Expression> init, bool needsWrapperMethod, MSAst.Expression[] parameters) {
            for (int i = 0; i < _parameters.Length; i++) {
                Parameter p = _parameters[i];
                if (needsWrapperMethod) {
                    // if our method signature is object[] we need to first unpack the argument
                    // from the incoming array.
                    init.Add(
                        AssignValue(
                            GetVariableExpression(p.PythonVariable),
                            Ast.ArrayIndex(
                                parameters[1],
                                Ast.Constant(i)
                            )
                        )
                    );
                }

                p.Init(init);
            }
        }

        public override void Walk(PythonWalker walker) {
            if (walker.Walk(this)) {
                if (_parameters != null) {
                    foreach (Parameter p in _parameters) {
                        p.Walk(walker);
                    }
                }
                if (Decorators != null) {
                    foreach (Expression decorator in Decorators) {
                        decorator.Walk(walker);
                    }
                }
                ReturnAnnotation?.Walk(walker);
                Body?.Walk(walker);
            }
            walker.PostWalk(this);
        }

        /// <summary>
        /// Determines delegate type for the Python function
        /// </summary>
        private static Type GetDelegateType(Parameter[] parameters, bool wrapper, out Delegate originalTarget)
            => PythonCallTargets.GetPythonTargetType(wrapper, parameters.Length, out originalTarget);

        internal override bool CanThrow {
            get {
                // the name is bound in a namespace that can be a user mapping: outside a function (exec locals, __prepare__),
                // and for a global name, since IronPython binds it through a dict subclass's __setitem__, unlike CPython
                if (Parent is not FunctionDefinition || PythonVariable?.Kind == VariableKind.Global
                        || Decorators is { Count: > 0 } || ReturnAnnotation is { CanThrow: true }) {
                    return true;
                }
                foreach (Parameter p in _parameters) {
                    if (p.DefaultValue is { CanThrow: true } || p.Annotation is { CanThrow: true }) {
                        return true;
                    }
                }
                return false;
            }
        }

        internal override void RewriteBody(MSAst.ExpressionVisitor visitor) {
            _dlrBody = null;    // clear the cached body if we've been reduced

            MSAst.Expression funcCode = GlobalParent.Constant(GetOrMakeFunctionCode());
            FuncCodeExpr = funcCode;

            Body = new RewrittenBodyStatement(Body, visitor.Visit(Body));
        }

        internal static readonly ArbitraryGlobalsVisitor ArbitraryGlobalsVisitorInstance = new ArbitraryGlobalsVisitor();

        /// <summary>
        /// Rewrites the tree for performing lookups against globals instead of being bound
        /// against the optimized scope. This is used if the user creates a function using public
        /// PythonFunction ctor.
        /// </summary>
        internal class ArbitraryGlobalsVisitor : MSAst.ExpressionVisitor {
            protected override MSAst.Expression VisitExtension(MSAst.Expression node) {

                // update the global get/set/raw gets variables
                if (node is PythonGlobalVariableExpression global) {
                    return new LookupGlobalVariable(
                        PythonAst._globalContext,
                        global.Variable.Name,
                        global.Variable.Kind == VariableKind.Local
                    );
                }

                // set covers sets and deletes
                if (node is PythonSetGlobalVariableExpression setGlobal) {
                    if (setGlobal.Value == PythonGlobalVariableExpression.Uninitialized) {
                        return new LookupGlobalVariable(
                            PythonAst._globalContext,
                            setGlobal.Global.Variable.Name,
                            setGlobal.Global.Variable.Kind == VariableKind.Local
                        ).Delete();
                    } else {
                        return new LookupGlobalVariable(
                            PythonAst._globalContext,
                            setGlobal.Global.Variable.Name,
                            setGlobal.Global.Variable.Kind == VariableKind.Local
                        ).Assign(Visit(setGlobal.Value));
                    }
                }

                if (node is PythonRawGlobalValueExpression rawValue) {
                    return new LookupGlobalVariable(
                        PythonAst._globalContext,
                        rawValue.Global.Variable.Name,
                        rawValue.Global.Variable.Kind == VariableKind.Local
                    );
                }

                return base.VisitExtension(node);
            }
        }
    }
}
