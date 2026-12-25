// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the Apache 2.0 License.
// See the LICENSE file in the project root for more information.

using System;
using System.Linq.Expressions;

using Microsoft.Scripting.Ast;

namespace IronPython.Compiler {
    /// <summary>
    /// Rethrows an exception that was caught earlier, once the catch block has been left.
    /// Throws a real exception normally, and a light exception in code rewritten for light exceptions.
    /// </summary>
    internal sealed class DeferredRethrowExpression : Expression, ILightExceptionAwareExpression {
        private readonly Expression _exception;

        public DeferredRethrowExpression(Expression exception) {
            _exception = exception;
        }

        public override bool CanReduce => true;

        public override ExpressionType NodeType => ExpressionType.Extension;

        public override Type Type => typeof(void);

        public override Expression Reduce() => Call(Ast.AstMethods.RethrowDeferredException, _exception);

        Expression ILightExceptionAwareExpression.ReduceForLightExceptions() => Throw(_exception);
    }
}
