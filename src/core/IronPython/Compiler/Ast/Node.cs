// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

#nullable enable

using Microsoft.Scripting;

using MSAst = System.Linq.Expressions;
using System.Linq.Expressions;

using System;
using System.Collections.Generic;
using System.Diagnostics;

using Microsoft.Scripting.Actions;
using Microsoft.Scripting.Ast;
using Microsoft.Scripting.Interpreter;
using Microsoft.Scripting.Runtime;
using Microsoft.Scripting.Utils;

using IronPython.Runtime;
using IronPython.Runtime.Binding;
using IronPython.Runtime.Operations;

namespace IronPython.Compiler.Ast {
    using Ast = MSAst.Expression;
    using AstUtils = Microsoft.Scripting.Ast.Utils;


    public abstract class Node : MSAst.Expression {
        internal static readonly BlockExpression EmptyBlock = Ast.Block(AstUtils.Empty());
        internal static readonly MSAst.Expression[] EmptyExpression = Array.Empty<Ast>();

        internal static ParameterExpression FunctionStackVariable = Ast.Variable(typeof(List<FunctionStack>), "$funcStack");
        internal static readonly LabelTarget GeneratorLabel = Ast.Label(typeof(object), "$generatorLabel");
        private static readonly ParameterExpression _lineNumberUpdated = Ast.Variable(typeof(bool), "$lineUpdated");
        private static readonly ParameterExpression _lineNoVar = Ast.Parameter(typeof(int), "$lineNo");

        private ScopeStatement? _parent;

        protected Node() { }

        #region Public API

        /// <summary>
        /// The directly encompassing scope in which the node is defined.
        /// For the root node (<see cref="PythonAst"/>), the parent is itself.
        /// </summary>
        /// <remarks>
        /// This property is undefined and inaccessible until the start of namebinding.
        /// </remarks>
        public ScopeStatement Parent {
            get => _parent ?? throw new InvalidOperationException("Node.Parent is not defined before the start of namebinding.");
            set => _parent = value ?? throw new ArgumentNullException(nameof(Parent));
        }

        public void SetLoc(PythonAst globalParent, int start, int end) {
            SetLoc(globalParent, new IndexSpan(start, end > start ? end - start : start));
        }

        public void SetLoc(PythonAst globalParent, IndexSpan span) {
            IndexSpan = span;
            if (!ReferenceEquals(_parent, globalParent)) {
                Parent = globalParent;
            }
        }

        public IndexSpan IndexSpan { get; set; }

        public SourceLocation Start => GlobalParent.IndexToLocation(StartIndex);

        public SourceLocation End => GlobalParent.IndexToLocation(EndIndex);

        public int EndIndex {
            get {
                return IndexSpan.End;
            }
            set {
                IndexSpan = new IndexSpan(IndexSpan.Start, value - IndexSpan.Start);
            }
        }

        public int StartIndex {
            get {
                return IndexSpan.Start;
            }
            set {
                IndexSpan = new IndexSpan(value, 0);
            }
        }
        
        internal SourceLocation IndexToLocation(int index) {
            if (index == -1) {
                return SourceLocation.Invalid;
            }

            var locs = GlobalParent._lineLocations;
            int match = Array.BinarySearch(locs, index);
            if (match < 0) {
                // If our index = -1, it means we're on the first line.
                if (match == -1) {
                    return new SourceLocation(index, 1, index + 1);
                }

                // If we couldn't find an exact match for this line number, get the nearest
                // matching line number less than this one
                match = ~match - 1;
            }
            return new SourceLocation(index, match + 2, index - locs[match] + 1);
        }

        public SourceSpan Span => new SourceSpan(Start, End);

        public abstract void Walk(PythonWalker walker);

        public virtual string NodeName => GetType().Name;

        #endregion

        #region Base Class Overrides

        /// <summary>
        /// Returns true if the node can throw, false otherwise.  Used to determine
        /// whether or not we need to update the current dynamic stack info.
        /// </summary>
        internal virtual bool CanThrow {
            get {
                return true;
            }
        }

        public override bool CanReduce {
            get {
                return true;
            }
        }

        public override MSAst.ExpressionType NodeType {
            get {
                return MSAst.ExpressionType.Extension;
            }
        }

        public override string ToString() {
            return GetType().Name;
        }

        #endregion

        #region Internal APIs

        internal PythonAst GlobalParent {
            get {
                Node cur = this;
                while (cur is not PythonAst) {
                    cur = cur.Parent;
                }
                return (PythonAst)cur;
            }
        }

        internal bool EmitDebugSymbols => GlobalParent.EmitDebugSymbols;

        internal bool StripDocStrings => GlobalParent.PyContext.PythonOptions.StripDocStrings;

        internal bool Optimize => GlobalParent.PyContext.PythonOptions.Optimize;

        internal virtual string? GetDocumentation(Statement/*!*/ stmt) {
            if (StripDocStrings) {
                return null;
            }

            return stmt.Documentation;
        }

        #endregion

        #region Transformation Helpers

        internal static MSAst.Expression[] ToObjectArray(ReadOnlySpan<Expression> expressions) {
            MSAst.Expression[] to = new MSAst.Expression[expressions.Length];
            for (int i = 0; i < expressions.Length; i++) {
                to[i] = AstUtils.Convert(expressions[i], typeof(object));
            }
            return to;
        }

        internal static MSAst.Expression[] ToExpressionArray<T>(ReadOnlySpan<Expression> expressions) {
            MSAst.Expression[] to = new MSAst.Expression[expressions.Length];
            for (int i = 0; i < expressions.Length; i++) {
                to[i] = AstUtils.Convert(expressions[i], typeof(T));
            }
            return to;
        }


        internal static MSAst.Expression TransformOrConstantNull(Expression? expression, Type/*!*/ type) {
            if (expression is null) {
                return AstUtils.Constant(null, type);
            } else {
                return AstUtils.Convert(expression, type);
            }
        }

        internal MSAst.Expression TransformAndDynamicConvert(Expression expression, Type/*!*/ type) {
            Assert.NotNull(expression);
            
            MSAst.Expression res = expression;

            // Do we need conversion?
            if (!CanAssign(type, expression.Type)) {
                // ensure we're reduced before we check for dynamic expressions.

                var reduced = expression.Reduce();
                if (reduced is LightDynamicExpression) {
                    reduced = reduced.Reduce();
                }
                
                // Add conversion step to the AST
                MSAst.DynamicExpression? ae = reduced as MSAst.DynamicExpression;
                ReducableDynamicExpression? rde = reduced as ReducableDynamicExpression;

                if ((ae?.Binder is PythonBinaryOperationBinder) ||
                    (rde?.Binder is PythonBinaryOperationBinder)) {
                    // create a combo site which does the conversion
                    PythonBinaryOperationBinder binder;
                    IList<MSAst.Expression> args;
                    if (ae?.Binder is PythonBinaryOperationBinder aebinder) {
                        binder = aebinder;
                        args = ArrayUtils.ToArray(ae.Arguments);
                    } else if (rde?.Binder is PythonBinaryOperationBinder rdebinder) {
                        binder = rdebinder;
                        args = rde.Args;
                    } else {
                        throw Assert.Unreachable;
                    }

                    ParameterMappingInfo[] infos = new ParameterMappingInfo[args.Count];
                    for (int i = 0; i < infos.Length; i++) {
                        infos[i] = ParameterMappingInfo.Parameter(i);
                    }
                    
                    res = Expression.Dynamic(
                        GlobalParent.PyContext.BinaryOperationRetType(
                            binder,
                            GlobalParent.PyContext.Convert(
                                type,
                                ConversionResultKind.ExplicitCast
                            )
                        ),
                        type,
                        args
                    );
                } else {
                    res = GlobalParent.Convert(
                        type,
                        ConversionResultKind.ExplicitCast,
                        reduced
                    );
                }
            }
            return res;
        }

        internal static bool CanAssign(Type/*!*/ to, Type/*!*/ from)
            => to.IsAssignableFrom(from) && (to.IsValueType == from.IsValueType);

        internal static MSAst.Expression/*!*/ ConvertIfNeeded(MSAst.Expression/*!*/ expression, Type/*!*/ type) {
            Assert.NotNull(expression);
            // Do we need conversion?
            if (!CanAssign(type, expression.Type)) {
                // Add conversion step to the AST
                expression = AstUtils.Convert(expression, type);
            }
            return expression;
        }

        internal static MSAst.Expression TransformMaybeSingleLineSuite(Statement body, SourceLocation prevStart) {
            if (body.GlobalParent.IndexToLocation(body.StartIndex).Line != prevStart.Line) {
                return body;
            }

            MSAst.Expression res = body.Reduce();

            res = RemoveDebugInfo(prevStart.Line, res);

            if (res.Type != typeof(void)) {
                res = AstUtils.Void(res);
            }

            return res;
        }

        internal static MSAst.Expression RemoveDebugInfo(int prevStart, MSAst.Expression res) {
            if (res is MSAst.BlockExpression block && block.Expressions.Count > 0) {
                // body on the same line as an if, don't generate a 2nd sequence point
                if (block.Expressions[0] is MSAst.DebugInfoExpression dbgInfo && dbgInfo.StartLine == prevStart) {
                    // we remove the debug info based upon how it's generated in DebugStatement.AddDebugInfo which is
                    // the helper method which adds the debug info.
                    if (block.Type == typeof(void)) {
                        Debug.Assert(block.Expressions.Count == 3);
                        Debug.Assert(block.Expressions[2] is MSAst.DebugInfoExpression && ((MSAst.DebugInfoExpression)block.Expressions[2]).IsClear);
                        res = block.Expressions[1];
                    } else {
                        Debug.Assert(block.Expressions.Count == 4);
                        Debug.Assert(block.Expressions[3] is MSAst.DebugInfoExpression && ((MSAst.DebugInfoExpression)block.Expressions[2]).IsClear);
                        Debug.Assert(block.Expressions[1] is MSAst.BinaryExpression && ((MSAst.BinaryExpression)block.Expressions[2]).NodeType == MSAst.ExpressionType.Assign);
                        res = ((MSAst.BinaryExpression)block.Expressions[1]).Right;
                    }
                }
            }
            return res;
        }

        /// <summary>
        /// Creates a method frame for tracking purposes and enforces recursion
        /// </summary>
        /// <param name="publishLineNumber">
        ///   Whether the code publishes its current line through the frame. It requires <see cref="LineNumberExpression"/> to be
        ///   declared around the frame, so pass <see cref="ScopeStatement.HasLineNumber"/> of the code.
        /// </param>
        internal static MSAst.Expression AddFrame(MSAst.Expression localContext, MSAst.Expression codeObject, MSAst.Expression body, bool publishLineNumber)
            => new FramedCodeExpression(localContext, codeObject, body, inGenerator: false, publishLineNumber);

        /// <summary>
        ///   Creates a method frame for the body of a generator, which hands the frame over to its <see cref="PythonGenerator"/>.
        /// </summary>
        /// <remarks>
        ///   A generator body can suspend and resume on another thread, so it cannot pop its frame itself: it would pop it from the thread
        ///   it started on. The generator removes the frame from the current thread at each suspension, adds it back at each resumption,
        ///   and removes it when the body finishes.
        /// </remarks>
        /// <param name="publishLineNumber">See <see cref="AddFrame"/>.</param>
        internal static MSAst.Expression AddGeneratorFrame(MSAst.Expression localContext, MSAst.Expression codeObject, MSAst.Expression body, bool publishLineNumber)
            => new FramedCodeExpression(localContext, codeObject, body, inGenerator: true, publishLineNumber);

#if FEATURE_NET_ASYNC
        /// <summary>
        ///   Creates a method frame for the body of an async function or async generator, which hands the frame over to
        ///   <paramref name="asyncFrame"/>, an <see cref="AsyncBodyFrame"/>.
        /// </summary>
        /// <remarks>
        ///   Like a generator body, an async body can suspend and resume on another thread, so it cannot pop its frame itself.
        ///   The <see cref="AsyncBodyFrame"/>, the observer of the body's driver, moves the frame along with the body.
        /// </remarks>
        /// <param name="publishLineNumber">See <see cref="AddFrame"/>.</param>
        internal static MSAst.Expression AddAsyncFrame(MSAst.Expression localContext, MSAst.Expression asyncFrame, MSAst.Expression codeObject, MSAst.Expression body, bool publishLineNumber)
            => new FramedCodeExpression(localContext, codeObject, body, inGenerator: false, publishLineNumber, asyncFrame);
#endif

        /// <summary>
        /// Removes the frames from generated code for when we're compiling the tracing delegate
        /// which will track the frames it's self.
        /// </summary>
        internal static MSAst.Expression? RemoveFrame(MSAst.Expression expression)
            => new FramedCodeVisitor().Visit(expression);

        private class FramedCodeVisitor : ExpressionVisitor {
            public override MSAst.Expression? Visit(MSAst.Expression? node) {
                if (node is FramedCodeExpression framedCode) {
                    return framedCode.Body;
                }
                return base.Visit(node);
            }
        }

        /// <remarks>
        ///   <para>The code publishes its current line through its frame stack entry. Compiled code that can't suspend publishes a pointer to
        ///   <see cref="LineNumberExpression"/>, which is a local of the compiled method. Interpreted code that can't suspend publishes its
        ///   interpreted frame, which knows the statement it is running (see <see cref="InterpretedPushFrameExpression"/>), since the
        ///   interpreter keeps its locals in the interpreted frame and passes a reference to a copy of the variable.</para>
        ///
        ///   <para>Other code publishes the <see cref="System.Runtime.CompilerServices.IRuntimeVariables"/> of the variable, which reads the
        ///   variable where the code keeps it: the bodies of generators and async functions, since their variables outlive each suspension,
        ///   in the tuple of a generator (see <see cref="GeneratorRewriter"/>) or in the closure of an async body, and compiled code where
        ///   dynamic code isn't supported, in a box.</para>
        /// </remarks>
        private sealed class FramedCodeExpression : MSAst.Expression, IInstructionProvider {
            private readonly MSAst.Expression _localContext, _codeObject;
            private readonly bool _inGenerator, _publishLineNumber;

            // For an async body: the AsyncBodyFrame the body hands its frame over to.
            private readonly MSAst.Expression? _asyncFrame;

            // Where dynamic code isn't supported, LambdaExpression.Compile interprets the lambda, so its locals aren't on the stack.
#if NET
            private static bool CompiledLocalsOnStack => System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported;
#else
            private static bool CompiledLocalsOnStack => true;
#endif

            public FramedCodeExpression(MSAst.Expression localContext, MSAst.Expression codeObject, MSAst.Expression body, bool inGenerator, bool publishLineNumber, MSAst.Expression? asyncFrame = null) {
                _localContext = localContext;
                _codeObject = codeObject;
                _inGenerator = inGenerator;
                _publishLineNumber = publishLineNumber;
                _asyncFrame = asyncFrame;
                Body = body;
            }

            public override ExpressionType NodeType => ExpressionType.Extension;

            public MSAst.Expression Body { get; }

            // How code that can't suspend publishes its line, see PushFrame
            private enum LineNumberSource {
                LocalOnStack,
                RuntimeVariables,
                InterpretedFrame,
            }

            public override MSAst.Expression Reduce()
                => Reduce(CompiledLocalsOnStack ? LineNumberSource.LocalOnStack : LineNumberSource.RuntimeVariables);

            void IInstructionProvider.AddInstructions(LightCompiler compiler) => compiler.Compile(Reduce(LineNumberSource.InterpretedFrame));

            private MSAst.Expression Reduce(LineNumberSource lineNumberSource) {
                if (_inGenerator) {
                    return Ast.Block(
                        Ast.Call(
                            AstMethods.PushGeneratorFrame,
                            _localContext,
                            GeneratorRewriter._generatorParam,
                            _codeObject,
                            LineNumberHolder()
                        ),
                        Body
                    );
                }

#if FEATURE_NET_ASYNC
                if (_asyncFrame is not null) {
                    return Ast.Block(
                        Ast.Call(
                            AstMethods.PushAsyncFrame,
                            _localContext,
                            _asyncFrame,
                            _codeObject,
                            LineNumberHolder()
                        ),
                        Body
                    );
                }
#endif

#if DEBUG
                // Debug builds check that the entry removed is the one pushed here. The check compares the code object pushed, since the
                // function's __code__ can be reassigned while it runs. Release builds remove the top entry without checking.
                var code = Ast.Variable(typeof(FunctionCode), "$frameCode");
                return Ast.Block(
                    new[] { code },
                    AstUtils.Try(
                        Ast.Assign(
                            FunctionStackVariable,
                            PushFrame(Ast.Assign(code, _codeObject), lineNumberSource)
                        ),
                        Body
                    ).Finally(
                        Ast.Call(
                            AstMethods.PopFrame,
                            _localContext,
                            code,
                            FunctionStackVariable
                        )
                    )
                );
#else
                return AstUtils.Try(
                    Ast.Assign(
                        FunctionStackVariable,
                        PushFrame(_codeObject, lineNumberSource)
                    ),
                    Body
                ).Finally(
                    Ast.Call(
                        AstMethods.PopFrame,
                        FunctionStackVariable
                    )
                );
#endif
            }

            private MSAst.Expression PushFrame(MSAst.Expression codeObject, LineNumberSource lineNumberSource) {
                if (!_publishLineNumber) {
                    return Ast.Call(
                        AstMethods.PushFrame,
                        _localContext,
                        codeObject
                    );
                }

                switch (lineNumberSource) {
                    case LineNumberSource.LocalOnStack:
                        return Ast.Call(
                            AstMethods.PushFrameWithLineNumber,
                            _localContext,
                            codeObject,
                            LineNumberExpression
                        );

                    case LineNumberSource.InterpretedFrame:
                        return new InterpretedPushFrameExpression(_localContext, codeObject);

                    default:
                        return Ast.Call(
                            AstMethods.PushFrameWithLineNumberHolder,
                            _localContext,
                            codeObject,
                            LineNumberHolder()
                        );
                }
            }

            // The holder of the variable of the current line, which makes an interpreter keep the variable in a box.
            private MSAst.Expression LineNumberHolder() {
                if (_publishLineNumber) {
                    return Ast.RuntimeVariables(LineNumberExpression);
                }

                return AstUtils.Constant(null, typeof(System.Runtime.CompilerServices.IRuntimeVariables));
            }

            public override Type Type => Body.Type;

            public override bool CanReduce => true;

            protected override MSAst.Expression VisitChildren(ExpressionVisitor visitor) {
                var localContext = visitor.Visit(_localContext);
                var codeObject = visitor.Visit(_codeObject);
                var body = visitor.Visit(Body);
                var asyncFrame = visitor.Visit(_asyncFrame);

                if (localContext != _localContext || _codeObject != codeObject || body != Body || asyncFrame != _asyncFrame) {
                    return new FramedCodeExpression(localContext, codeObject, body, _inGenerator, _publishLineNumber, asyncFrame);
                }

                return this;
            }
        }

        /// <summary>
        ///   Pushes the frame of interpreted code that can't suspend, which publishes its current line through its interpreted frame (see
        ///   <see cref="PythonOps.PushFrame(CodeContext, FunctionCode, InterpretedFrame, int)"/>). The type of the expression is the frame stack.
        /// </summary>
        /// <remarks>
        ///   The interpreted frame gives the line of the statement it is running from its debug info, so the code doesn't store anything more
        ///   for the line, and <see cref="LineNumberExpression"/> stays an ordinary local of the interpreter. Only the interpreter can push the
        ///   frame this way; anything else that reduces the expression gets a push with the runtime variables of the variable instead.
        /// </remarks>
        private sealed class InterpretedPushFrameExpression : MSAst.Expression, IInstructionProvider {
            private readonly MSAst.Expression _localContext, _codeObject;

            public InterpretedPushFrameExpression(MSAst.Expression localContext, MSAst.Expression codeObject) {
                _localContext = localContext;
                _codeObject = codeObject;
            }

            public override ExpressionType NodeType => ExpressionType.Extension;

            public override Type Type => typeof(List<FunctionStack>);

            public override bool CanReduce => true;

            public override MSAst.Expression Reduce()
                => Ast.Call(
                    AstMethods.PushFrameWithLineNumberHolder,
                    _localContext,
                    _codeObject,
                    Ast.RuntimeVariables(LineNumberExpression)
                );

            void IInstructionProvider.AddInstructions(LightCompiler compiler) {
                int lineNumberIndex = compiler.Locals.GetLocalIndex(LineNumberExpression);
                if (lineNumberIndex < 0) {
                    // the variable isn't a local of the lambda, see ScopeStatement.HasLineNumber
                    Debug.Fail("the variable of the line should be declared around the frame");
                    compiler.Compile(Reduce());
                    return;
                }

                compiler.Compile(_localContext);
                compiler.Compile(_codeObject);
                compiler.Instructions.Emit(new PushInterpretedFrameInstruction(lineNumberIndex));
            }

            protected override MSAst.Expression VisitChildren(ExpressionVisitor visitor) {
                var localContext = visitor.Visit(_localContext);
                var codeObject = visitor.Visit(_codeObject);

                if (localContext != _localContext || codeObject != _codeObject) {
                    return new InterpretedPushFrameExpression(localContext, codeObject);
                }

                return this;
            }
        }

        private sealed class PushInterpretedFrameInstruction : Instruction {
            private readonly int _lineNumberIndex;

            public PushInterpretedFrameInstruction(int lineNumberIndex) {
                _lineNumberIndex = lineNumberIndex;
            }

            public override int ConsumedStack => 2;

            public override int ProducedStack => 1;

            public override int Run(InterpretedFrame frame) {
                var code = (FunctionCode)frame.Pop()!;
                var context = (CodeContext)frame.Pop()!;

                // The frame gives the line from its debug info. The code of a function or module always has some, at least its entry
                // sequence point, unless it is compiled for tracing, since the debug transform replaces them. Traced code must not publish
                // its frame, since the line variable it falls back to is stale in the loops the interpreter compiles: RemoveFrame takes the
                // frame out of it. A class body has no entry sequence point, and none at all if it only defines methods.
                Debug.Assert(code.PythonCode is ClassDefinition || frame.GetDebugInfo(int.MaxValue) is not null,
                    "the code of a function or module that publishes its interpreted frame should have sequence points");

                frame.Push(PythonOps.PushFrame(context, code, frame, _lineNumberIndex));
                return 1;
            }
        }

        internal static MSAst.Expression/*!*/ MakeAssignment(MSAst.ParameterExpression/*!*/ variable, MSAst.Expression/*!*/ right) {
            return Ast.Assign(variable, AstUtils.Convert(right, variable.Type));
        }

        internal MSAst.Expression MakeAssignment(MSAst.ParameterExpression variable, MSAst.Expression right, SourceSpan span) {
            return GlobalParent.AddDebugInfoAndVoid(Ast.Assign(variable, AstUtils.Convert(right, variable.Type)), span);
        }

        internal static MSAst.Expression/*!*/ AssignValue(MSAst.Expression/*!*/ expression, MSAst.Expression value) {
            Debug.Assert(expression != null);
            Debug.Assert(value != null);

            if (expression is IPythonVariableExpression pyGlobal) {
                return pyGlobal.Assign(value);
            }

            return Ast.Assign(expression, value);
        }

        internal static MSAst.Expression/*!*/ Delete(MSAst.Expression/*!*/ expression) {
            if (expression is IPythonVariableExpression pyGlobal) {
                return pyGlobal.Delete();
            }

            return Ast.Assign(expression, Ast.Field(null, typeof(Uninitialized).GetField(nameof(Uninitialized.Instance))!));
        }

        #endregion

        #region Basic Line Number Infrastructure

        /// <summary>
        /// A temporary variable to track if the current line number has been emitted via the fault update block.
        /// 
        /// For example consider:
        /// 
        /// try:
        ///     raise Exception()
        /// except Exception, e:
        ///     # do something here
        ///     raise
        ///     
        /// At "do something here" we need to have already emitted the line number, when we re-raise we shouldn't add it 
        /// again.  If we handled the exception then we should have set the bool back to false.
        /// 
        /// We also sometimes directly check _lineNoUpdated to avoid creating this unless we have nested exceptions.
        /// </summary>
        internal static MSAst.ParameterExpression/*!*/ LineNumberUpdated {
            get {
                return _lineNumberUpdated;
            }
        }
        
        internal static MSAst.Expression UpdateLineNumber(int line) {
            return Ast.Assign(LineNumberExpression, AstUtils.Constant(line));
        }

        internal static MSAst.Expression UpdateLineUpdated(bool updated) {
            return Ast.Assign(LineNumberUpdated, AstUtils.Constant(updated));
        }

        internal static MSAst.Expression PushLineUpdated(bool updated, MSAst.ParameterExpression saveCurrent) {
            return MSAst.Expression.Block(
                Ast.Assign(saveCurrent, LineNumberUpdated),
                Ast.Assign(LineNumberUpdated, AstUtils.Constant(updated))
            );
        }

        internal static MSAst.Expression PopLineUpdated(MSAst.ParameterExpression saveCurrent) {
            return Ast.Assign(LineNumberUpdated, saveCurrent);
        }

        /// <summary>
        /// A temporary variable to track the current line number
        /// </summary>
        internal static MSAst.ParameterExpression/*!*/ LineNumberExpression {
            get {
                return _lineNoVar;
            }
        }

        #endregion
    }
}
