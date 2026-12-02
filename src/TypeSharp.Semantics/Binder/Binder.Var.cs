using TypeSharp.Semantics.Symbols;
using TypeSharp.Semantics.TypeSystem;
using TypeSharp.Syntax;
using TypeSharp.Syntax.SyntaxTree;

namespace TypeSharp.Semantics.Binder;

// RT-51: `var` declarations inside functions.
//
// Every function body is pre-scanned (statements only, never nested functions) for `var` declarators. Each distinct
// name gets ONE symbol, declared in the function's parameter scope before the body is bound, so a use anywhere in the
// function (including before the first declarator, or from a nested function declared earlier) always resolves to the
// hoisted variable and never to an outer one; the slot is created at function entry and reads `undefined` until
// assigned. A `var` named like a parameter reuses the parameter. Every declarator site becomes an assignment, so
// closures created in loops share one binding. The static type is the annotation or the type of the first
// initialiser met in source order (`any` until then).
//
// Module top level: a plain `var a = 1;` / `export var a` is a module-level declaration like `let`; a `var` in the
// header of a `for` that is itself a top-level statement keeps its pre-existing for-local behaviour; any other
// `var` in a nested top-level statement is a diagnostic (it would have to hoist into the module).
public sealed partial class Binder
{
    private sealed class HoistedVar(Symbol target, bool isParameter)
    {
        public Symbol Target { get; } = target;
        public bool IsParameter { get; } = isParameter;
        // The type came from an annotation or an initialiser (or the parameter), not from the `any` placeholder.
        public bool TypeKnown { get; set; } = isParameter;
    }

    private sealed class FunctionVarScope(int depth)
    {
        public int Depth { get; } = depth;
        public Dictionary<string, HoistedVar> Vars { get; } = new(StringComparer.Ordinal);
        // Locals to declare at function entry, in first-use order (parameters are not listed).
        public List<LocalSymbol> Prelude { get; } = new();
    }

    private readonly Stack<FunctionVarScope> _varScopes = new();
    // True while the initialiser of a `for` statement is bound (the one nested-top-level place `var` is accepted).
    private bool _bindingForHeaderInitializer;

    private bool InFunctionVarScope => _varScopes.Count > 0 && _varScopes.Peek().Depth == _functionDepth;

    private sealed class VarScan
    {
        public List<VariableDeclarationSyntax> Declarators { get; } = new();
        public List<VariableDeclarationSyntax> Clashes { get; } = new();
    }

    private static VarScan ScanVars(SyntaxNode? body)
    {
        var scan = new VarScan();
        if (body is StatementSyntax statement)
            ScanVarStatement(statement, scan, new List<HashSet<string>>());
        return scan;
    }

    // Names declared lexically (let/const/class/function) directly in a statement list.
    private static HashSet<string> LexicalNames(IEnumerable<SyntaxNode> statements)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in statements)
            switch (statement)
            {
                case VariableDeclarationSyntax { IsVar: false } single: names.Add(single.Name); break;
                case VariableDeclarationListSyntax list:
                    foreach (var declaration in list.Declarations)
                        if (!declaration.IsVar) names.Add(declaration.Name);
                    break;
                case ClassDeclarationSyntax cls: names.Add(cls.Name); break;
                case FunctionDeclarationSyntax { IsOverloadSignature: false } function: names.Add(function.Name); break;
            }
        return names;
    }

    private static void ScanVarDeclarator(VariableDeclarationSyntax declaration, VarScan scan, List<HashSet<string>> lexical)
    {
        if (!declaration.IsVar)
            return;
        scan.Declarators.Add(declaration);
        foreach (var names in lexical)
            if (names.Contains(declaration.Name))
            {
                scan.Clashes.Add(declaration);
                break;
            }
    }

    private static void ScanVarStatement(SyntaxNode? node, VarScan scan, List<HashSet<string>> lexical)
    {
        switch (node)
        {
            case BlockStatementSyntax block:
                lexical.Add(LexicalNames(block.Statements));
                foreach (var child in block.Statements)
                    ScanVarStatement(child, scan, lexical);
                lexical.RemoveAt(lexical.Count - 1);
                break;
            case VariableDeclarationSyntax declaration:
                ScanVarDeclarator(declaration, scan, lexical);
                break;
            case VariableDeclarationListSyntax list:
                foreach (var declaration in list.Declarations)
                    ScanVarDeclarator(declaration, scan, lexical);
                break;
            case IfStatementSyntax ifStatement:
                ScanVarStatement(ifStatement.ThenBranch, scan, lexical);
                ScanVarStatement(ifStatement.ElseBranch, scan, lexical);
                break;
            case WhileStatementSyntax whileStatement:
                ScanVarStatement(whileStatement.Body, scan, lexical);
                break;
            case DoWhileStatementSyntax doWhile:
                ScanVarStatement(doWhile.Body, scan, lexical);
                break;
            case ForStatementSyntax forStatement:
                lexical.Add(forStatement.Initializer is { } initializer ? LexicalNames(new[] { initializer }) : new HashSet<string>());
                ScanVarStatement(forStatement.Initializer, scan, lexical);
                ScanVarStatement(forStatement.Body, scan, lexical);
                lexical.RemoveAt(lexical.Count - 1);
                break;
            case ForOfStatementSyntax forOf:
                lexical.Add(forOf.VariableName.StartsWith("$var_", StringComparison.Ordinal) ? new() : new() { forOf.VariableName });
                ScanVarStatement(forOf.Body, scan, lexical);
                lexical.RemoveAt(lexical.Count - 1);
                break;
            case ForInStatementSyntax forIn:
                lexical.Add(forIn.VariableName.StartsWith("$var_", StringComparison.Ordinal) ? new() : new() { forIn.VariableName });
                ScanVarStatement(forIn.Body, scan, lexical);
                lexical.RemoveAt(lexical.Count - 1);
                break;
            case SwitchStatementSyntax switchStatement:
                lexical.Add(LexicalNames(switchStatement.Clauses.SelectMany(c => c.Statements)));
                foreach (var clause in switchStatement.Clauses)
                    foreach (var child in clause.Statements)
                        ScanVarStatement(child, scan, lexical);
                lexical.RemoveAt(lexical.Count - 1);
                break;
            case TryStatementSyntax tryStatement:
                ScanVarStatement(tryStatement.TryBlock, scan, lexical);
                ScanVarStatement(tryStatement.CatchBlock, scan, lexical);
                ScanVarStatement(tryStatement.FinallyBlock, scan, lexical);
                break;
            case LabelledStatementSyntax labelled:
                ScanVarStatement(labelled.Statement, scan, lexical);
                break;
        }
    }

    // Called with the function's parameter scope current, before the body is bound.
    private FunctionVarScope EnterFunctionVarScope(SyntaxNode? body)
    {
        var varScope = new FunctionVarScope(_functionDepth);
        var scan = ScanVars(body);
        foreach (var clash in scan.Clashes)
            _diagnostics.Error($"Identifier '{clash.Name}' has already been declared (a 'var' cannot share its name with a 'let', 'const', 'class' or 'function' of the same function)", clash.Range.Start);
        var scope = _symbolTable.CurrentScope;
        foreach (var declaration in scan.Declarators)
        {
            if (varScope.Vars.ContainsKey(declaration.Name))
                continue;
            if (scope.GetAll().TryGetValue(declaration.Name, out var existing) && existing is ParameterSymbol)
            {
                varScope.Vars[declaration.Name] = new HoistedVar(existing, isParameter: true);
                continue;
            }
            var local = new LocalSymbol(declaration.Name, TsType.Any, declaration.Range) { HasKnownAssignment = true };
            _symbolFunctionDepth[local] = _functionDepth;
            scope.Define(local);
            varScope.Vars[declaration.Name] = new HoistedVar(local, isParameter: false);
            varScope.Prelude.Add(local);
        }
        _varScopes.Push(varScope);
        return varScope;
    }

    private BoundNode? ExitFunctionVarScope(FunctionVarScope varScope, BoundNode? bound)
    {
        _varScopes.Pop();
        if (varScope.Prelude.Count > 0 && bound is BoundBlockStatement block)
        {
            // Initialised to undefined (not null) so a read through a closure before the first assignment sees undefined.
            var statements = varScope.Prelude.Select(v => (BoundNode)new BoundVariableDeclaration(v, new BoundLiteralExpression(null, TsType.Undefined))).ToList();
            statements.AddRange(block.Statements);
            return new BoundBlockStatement(statements);
        }
        return bound;
    }

    // `var x = e` (or `var x;`) inside a function: an assignment to the hoisted symbol.
    private BoundNode BindVarDeclarator(VariableDeclarationSyntax varDecl)
    {
        if (!_varScopes.Peek().Vars.TryGetValue(varDecl.Name, out var hoisted))
        {
            _diagnostics.Error($"'var {varDecl.Name}' is not supported in this position", varDecl.Range.Start);
            return new BoundBlockStatement(new List<BoundNode>());
        }
        var target = hoisted.Target;
        TsType? annotated = varDecl.TypeAnnotation != null ? ResolveType(varDecl.TypeAnnotation) : null;
        BoundNode? initializer = null;
        if (varDecl.Initializer != null)
        {
            var expected = annotated ?? (hoisted.TypeKnown ? target.Type : null);
            initializer = expected != null
                ? BindExpressionWithExpectedType(varDecl.Initializer, expected)
                : BindExpression(varDecl.Initializer);
        }
        if (!hoisted.TypeKnown && target is LocalSymbol local && (annotated != null || initializer != null))
        {
            TsType type = annotated ?? WidenLiteralType(initializer!.Type);
            if (annotated == null && initializer is BoundLiteralExpression { Type: TsLiteralType { BaseType: { } baseType } } literal &&
                baseType.Equals(TsType.Int32))
            {
                type = TsType.Number;
                initializer = new BoundLiteralExpression(Convert.ToDouble(literal.Value ?? 0), TsType.Number);
            }
            local.Type = type;
            hoisted.TypeKnown = true;
        }
        else if (initializer != null && !TsType.IsCompatibleWith(initializer.Type, target.Type))
        {
            _diagnostics.Error($"Subsequent variable declarations must have the same type. Variable '{varDecl.Name}' must be of type '{target.Type}', but here has type '{initializer.Type}'", varDecl.Range.Start);
        }
        else if (annotated != null && hoisted.TypeKnown && !annotated.Equals(target.Type))
        {
            _diagnostics.Error($"Subsequent variable declarations must have the same type. Variable '{varDecl.Name}' must be of type '{target.Type}', but here has type '{annotated}'", varDecl.Range.Start);
        }
        if (initializer == null)
            return new BoundBlockStatement(new List<BoundNode>());
        return new BoundExpressionStatement(new BoundAssignmentExpression(new BoundVariableExpression(target), initializer));
    }
}
