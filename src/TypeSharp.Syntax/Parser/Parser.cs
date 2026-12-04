using TypeSharp.Syntax.SyntaxTree;
using TypeSharp.Syntax.Diagnostics;

namespace TypeSharp.Syntax.Parser;

public sealed class Parser
{
    private readonly List<Token> _tokens;
    private readonly bool _diagnoseLiteralSeparators;
    private readonly bool _enforcePostfixBangLineBoundary;
    private HashSet<Diagnostic>? _arraySeparatorDiagnostics;
    private Dictionary<Diagnostic, int>? _objectSeparatorOwners;
    private int _position;

    public List<Diagnostic> Diagnostics { get; } = new();

    public Parser(List<Token> tokens)
        : this(tokens, diagnoseLiteralSeparators: true, enforcePostfixBangLineBoundary: true)
    {
    }

    private Parser(List<Token> tokens, bool diagnoseLiteralSeparators, bool enforcePostfixBangLineBoundary)
    {
        _tokens = tokens;
        _diagnoseLiteralSeparators = diagnoseLiteralSeparators;
        _enforcePostfixBangLineBoundary = enforcePostfixBangLineBoundary;
    }

    public SourceFileSyntax Parse(string fileName = "<input>")
    {
        var members = new List<SyntaxNode>();
        List<ParsedTopLevelExport>? exportSites = null;
        var start = Peek().Location;

        while (!IsAtEnd())
        {
            int loopStart = _position;
            var decl = ParseTopLevelDeclaration(out var exportKeyword);
            if (exportKeyword is { } keyword)
                (exportSites ??= []).Add(new ParsedTopLevelExport(keyword, decl));
            if (decl != null)
                members.Add(decl);
            else
                members.Add(ParseStatement());
            if (_position == loopStart)
                Advance();
        }

        var end = Previous().Location;
        return new SourceFileSyntax(fileName, members, new SourceRange(start, end))
        {
            ParsedTopLevelExports = exportSites is null ? [] : exportSites.AsReadOnly()
        };
    }

    private SyntaxNode? ParseTopLevelDeclaration(out SourceLocation? exportKeyword)
    {
        exportKeyword = null;
        if (Check(TokenKind.ExportKeyword))
        {
            var exportKw = Advance();
            exportKeyword = exportKw.Location;
            if (Check(TokenKind.OpenBrace) || Check(TokenKind.Star) ||
                Check(TokenKind.TypeKeyword) && (Peek(1).Kind == TokenKind.OpenBrace || Peek(1).Kind == TokenKind.Star))
            {
                return ParseExportDeclaration(exportKw);
            }

            bool isDefault = false;
            if (Check(TokenKind.DefaultKeyword))
            {
                Advance();
                isDefault = true;

                // `export default name;` is `export { name as default };`
                if (IsPlainIdentifier(Peek()) && EndsDefaultExportedName(Peek(1), Peek().Location))
                {
                    var nameToken = Advance();
                    if (Check(TokenKind.Semicolon))
                        Advance();
                    var specifier = new NamedImportSyntax(nameToken.Text, "default",
                        new SourceRange(nameToken.Location, nameToken.Location));
                    return new ExportDeclarationSyntax(ExportDeclarationKind.Named, new[] { specifier }, null, false,
                        new SourceRange(exportKw.Location, Previous().Location));
                }
            }
            var decl = ParseDeclaration();
            if (decl is DeclarationSyntax declSyntax)
            {
                declSyntax.Modifiers.Add(new SyntaxToken(new Token(TokenKind.ExportKeyword, "export", Peek().Location)));
                if (isDefault)
                    declSyntax.Modifiers.Add(new SyntaxToken(new Token(TokenKind.DefaultKeyword, "default", Peek().Location)));
            }
            else if (decl is VariableDeclarationSyntax varDecl)
            {
                varDecl.IsExported = true;
                varDecl.ExportName = isDefault ? "default" : null;
            }
            else if (decl is VariableDeclarationListSyntax varList)
            {
                foreach (var d in varList.Declarations)
                {
                    d.IsExported = true;
                    d.ExportName = isDefault ? "default" : null;
                }
            }
            return decl;
        }

        var declaration = ParseDeclaration();
        return declaration ?? ParseStatement();
    }

    // The token after `export default <identifier>` ends the statement: `;`, a
    // closing brace, end of input, or a new line (automatic semicolon insertion).
    private static bool EndsDefaultExportedName(Token next, SourceLocation nameLocation) =>
        next.Kind is TokenKind.Semicolon or TokenKind.CloseBrace or TokenKind.EOF ||
        next.Location.Line > nameLocation.Line;

    private SyntaxNode? ParseDeclaration()
    {
        var decorators = ParseDecorators();
        var modifiers = ParseModifiers();

        return Peek().Kind switch
        {
            TokenKind.FuncKeyword => ParseFunctionDeclaration(modifiers, decorators),
            TokenKind.ClassKeyword => ParseClassDeclaration(modifiers, decorators),
            TokenKind.InterfaceKeyword => ParseInterfaceDeclaration(modifiers),
            TokenKind.EnumKeyword => ParseEnumDeclaration(decorators.Count != 0 || modifiers.Count != 0),
            TokenKind.TypeKeyword => ParseTypeAlias(modifiers),
            TokenKind.ImportKeyword => ParseImportDeclaration(),
            TokenKind.LetKeyword => ParseVariableStatement(false),
            TokenKind.ConstKeyword => ParseVariableStatement(true),
            TokenKind.Identifier when IsVarDeclarationStart() => ParseVariableStatement(false),
            _ => null
        };
    }

    private List<SyntaxToken> ParseModifiers()
    {
        var modifiers = new List<SyntaxToken>();
        while (Check(TokenKind.PublicKeyword) || Check(TokenKind.PrivateKeyword) ||
               Check(TokenKind.ProtectedKeyword) || Check(TokenKind.StaticKeyword) ||
               Check(TokenKind.ReadonlyKeyword) || Check(TokenKind.AsyncKeyword) ||
               Check(TokenKind.AbstractKeyword))
        {
            modifiers.Add(new SyntaxToken(Advance()));
        }
        return modifiers;
    }

    private List<DecoratorSyntax> ParseDecorators()
    {
        var decorators = new List<DecoratorSyntax>();
        while (Check(TokenKind.Identifier) && Peek().Text.StartsWith("@", StringComparison.Ordinal))
        {
            var start = Peek().Location;
            var name = Advance().Text[1..];
            ExpressionSyntax expression = new IdentifierExpressionSyntax(name, new SourceRange(start, start));
            while (Check(TokenKind.Dot))
            {
                Advance();
                var member = ExpectMemberName();
                expression = new MemberAccessExpressionSyntax(expression, member, false,
                    new SourceRange(start, Peek(-1).Location));
            }
            if (Check(TokenKind.OpenParen))
            {
                var args = ParseArguments();
                expression = new CallExpressionSyntax(expression, new List<TypeSyntax>(), args,
                    new SourceRange(start, Peek(-1).Location));
            }
            decorators.Add(new DecoratorSyntax(expression, new SourceRange(start, Peek(-1).Location)));
        }
        return decorators;
    }

    private static bool IsPlainIdentifier(Token token) =>
        token.Kind == TokenKind.Identifier && !token.Text.StartsWith('@');

    private bool WasPlainPrimitiveAnnotation(int start, Token colon, Token atom, TypeSyntax? type, bool allowVoid) =>
        _position == start + 2 && colon.Kind == TokenKind.Colon &&
        type is PrimitiveTypeSyntax primitive && primitive.TypeKeyword.Kind == atom.Kind &&
        (atom.Kind is TokenKind.StringKeyword or TokenKind.NumberKeyword or TokenKind.BoolKeyword ||
         allowVoid && atom.Kind == TokenKind.VoidKeyword);

    private FunctionDeclarationSyntax ParseFunctionDeclaration(List<SyntaxToken> modifiers,
        List<DecoratorSyntax>? decorators = null)
    {
        var funcKw = Advance();
        bool isAsync = modifiers.Any(m => m.Token.Kind == TokenKind.AsyncKeyword);
        bool isGenerator = false;
        if (Check(TokenKind.Star))
        {
            Advance();
            isGenerator = true;
        }

        bool hasName = Check(TokenKind.Identifier);
        bool plainName = IsPlainIdentifier(Peek());
        var name = ExpectIdentifier();
        bool hasGenericList = Check(TokenKind.LessThan);
        var genericParams = ParseGenericParameters();
        var parameters = ParseParameterList(allowTerminalInferredOptional: hasName && Check(TokenKind.OpenParen));
        int returnStart = _position;
        var returnColon = Peek();
        var returnAtom = Peek(1);
        var returnType = Check(TokenKind.Colon) ? (TypeSyntax?)ParseTypeAnnotation() : null;
        bool plainReturn = WasPlainPrimitiveAnnotation(returnStart, returnColon, returnAtom, returnType, allowVoid: true);
        bool hasBlock = Check(TokenKind.OpenBrace);

        SyntaxNode body;
        var isOverloadSignature = false;
        if (Check(TokenKind.OpenBrace))
        {
            body = ParseBlock();
            body = ApplyParameterPatterns(parameters, body);
        }
        else if (Check(TokenKind.Semicolon))
        {
            var semi = Advance();
            isOverloadSignature = true;
            body = new BlockStatementSyntax(new List<SyntaxNode>(), new SourceRange(semi.Location, semi.Location));
        }
        else
        {
            if (Check(TokenKind.Arrow) || Check(TokenKind.FatArrow)) Advance();
            else Expect(TokenKind.Arrow);
            body = new ExpressionStatementSyntax(ParseExpression(), Peek().Location);
            if (Check(TokenKind.Semicolon)) Advance();
        }

        var funcDecl = new FunctionDeclarationSyntax(name, parameters, returnType, body, isAsync,
            new SourceRange(funcKw.Location, body.Range.End), isGenerator, isOverloadSignature)
        {
            HasPlainPrimitiveExportHeader = plainName && !hasGenericList && modifiers.Count == 0 &&
                (decorators?.Count ?? 0) == 0 && hasBlock && !isGenerator && plainReturn
        };
        funcDecl.GenericParameters.AddRange(genericParams);
        return funcDecl;
    }

    private ClassDeclarationSyntax ParseClassDeclaration(List<SyntaxToken> modifiers, List<DecoratorSyntax>? decorators = null)
    {
        var classKw = Advance();
        bool plainName = IsPlainIdentifier(Peek());
        var name = ExpectIdentifier();
        bool hasGenericList = Check(TokenKind.LessThan);
        var genericParams = ParseGenericParameters();

        TypeSyntax? baseType = null;
        bool plainErrorBase = false;
        if (Check(TokenKind.ExtendsKeyword))
        {
            Advance();
            int baseStart = _position;
            var baseAtom = Peek();
            baseType = ParseType();
            plainErrorBase = _position == baseStart + 1 &&
                baseAtom is { Kind: TokenKind.Identifier, Text: "Error" } &&
                baseType is NamedTypeSyntax { Name: "Error", TypeArguments.Count: 0 };
        }
        else if (Check(TokenKind.Colon))
        {
            Advance();
            baseType = ParseType();
        }

        var implemented = new List<TypeSyntax>();
        if (Check(TokenKind.Identifier) && Peek().Text == "implements")
        {
            Advance();
            implemented.Add(ParseType());
            while (Check(TokenKind.Comma))
            {
                Advance();
                implemented.Add(ParseType());
            }
        }

        var members = ParseClassBody();
        var classDecl = new ClassDeclarationSyntax(name, members,
            new SourceRange(classKw.Location, Peek(-1).Location))
        {
            GenericParameters = genericParams,
            BaseType = baseType,
            HasPlainErrorHeader = plainName && !hasGenericList && plainErrorBase && modifiers.Count == 0,
            IsAbstract = modifiers.Any(m => m.Token.Kind == TokenKind.AbstractKeyword),
        };
        if (decorators != null)
            classDecl.Decorators.AddRange(decorators);
        classDecl.ImplementedInterfaces.AddRange(implemented);
        return classDecl;
    }

    private InterfaceDeclarationSyntax ParseInterfaceDeclaration(List<SyntaxToken> modifiers)
    {
        var ifaceKw = Advance();
        var name = ExpectIdentifier();
        var genericParams = ParseGenericParameters();

        var extended = new List<TypeSyntax>();
        if (Check(TokenKind.ExtendsKeyword))
        {
            Advance();
            do
            {
                if (extended.Count > 0) Advance();
                extended.Add(ParseType());
            } while (Check(TokenKind.Comma));
        }

        var members = ParseClassBody();
        var declaration = new InterfaceDeclarationSyntax(name, members,
            new SourceRange(ifaceKw.Location, Peek(-1).Location))
        {
            GenericParameters = genericParams,
        };
        declaration.ExtendedInterfaces.AddRange(extended);
        return declaration;
    }

    private EnumDeclarationSyntax ParseEnumDeclaration(bool hasNonOrdinarySourcePrefix)
    {
        var enumKw = Advance();
        var name = ExpectIdentifier();
        Expect(TokenKind.OpenBrace);
        var members = new List<EnumMemberSyntax>();

        while (!Check(TokenKind.CloseBrace) && !IsAtEnd())
        {
            int loopStart = _position;
            var memberName = ExpectIdentifier();
            ExpressionSyntax? value = null;
            if (Check(TokenKind.Equals))
            {
                Advance();
                value = ParseExpression();
            }
            var loc = new SourceRange(Peek(-1).Location, Peek().Location);
            members.Add(new EnumMemberSyntax(memberName, value, loc));
            if (Check(TokenKind.Comma)) Advance();
            if (_position == loopStart) Advance();
        }

        Expect(TokenKind.CloseBrace);
        return new EnumDeclarationSyntax(name, members,
            new SourceRange(enumKw.Location, Peek(-1).Location))
        {
            HasNonOrdinarySourcePrefix = hasNonOrdinarySourcePrefix
        };
    }

    private TypeAliasDeclarationSyntax ParseTypeAlias(List<SyntaxToken> modifiers)
    {
        var typeKw = Advance();
        var name = ExpectIdentifier();
        var genericParams = ParseGenericParameters();
        Expect(TokenKind.Equals);
        var type = ParseType();
        Expect(TokenKind.Semicolon);
        var alias = new TypeAliasDeclarationSyntax(name, type,
            new SourceRange(typeKw.Location, Peek(-1).Location));
        alias.GenericParameters.AddRange(genericParams);
        return alias;
    }

    private ImportDeclarationSyntax ParseImportDeclaration()
    {
        var importKw = Advance();

        var isTypeOnly = false;
        if (Check(TokenKind.TypeKeyword))
        {
            Advance();
            isTypeOnly = true;
        }

        bool isWildcard = false;
        string? defaultImport = null;
        var imports = new List<NamedImportSyntax>();

        if (IsMemberNameToken(Peek().Kind) && Peek(1).Kind is TokenKind.FromKeyword or TokenKind.Comma)
        {
            defaultImport = ExpectIdentifier();
            if (Check(TokenKind.Comma))
                Advance();
        }

        if (Check(TokenKind.Star))
        {
            Advance();
            Expect(TokenKind.AsKeyword);
            var alias = ExpectIdentifier();
            imports.Add(new NamedImportSyntax("*", alias, new SourceRange(Peek(-1).Location, Peek(-1).Location)));
            isWildcard = true;
        }
        else if (Check(TokenKind.OpenBrace))
        {
            Expect(TokenKind.OpenBrace);
            while (!Check(TokenKind.CloseBrace) && !IsAtEnd())
            {
                int loopStart = _position;
                var impName = ExpectImportExportName();
                string? alias = null;
                if (Check(TokenKind.AsKeyword))
                {
                    Advance();
                    alias = ExpectImportExportName();
                }
                imports.Add(new NamedImportSyntax(impName, alias,
                    new SourceRange(Peek(-1).Location, Peek().Location)));
                if (Check(TokenKind.Comma)) Advance();
                if (_position == loopStart) Advance();
            }
            Expect(TokenKind.CloseBrace);
        }

        Expect(TokenKind.FromKeyword);
        var modulePath = ExpectStringLiteral();
        var importDecl = new ImportDeclarationSyntax(modulePath,
            new SourceRange(importKw.Location, Peek(-1).Location))
        {
            NamedImports = imports,
            IsWildcard = isWildcard,
            IsTypeOnly = isTypeOnly,
            DefaultImport = defaultImport,
        };

        if (Check(TokenKind.Identifier) && Peek().Text == "with")
        {
            Advance();
            Expect(TokenKind.OpenBrace);
            while (!Check(TokenKind.CloseBrace) && !IsAtEnd())
            {
                var key = ExpectIdentifier();
                Expect(TokenKind.Colon);
                var value = ExpectStringLiteral();
                importDecl.Attributes[key] = value;
                if (Check(TokenKind.Comma))
                    Advance();
            }
            Expect(TokenKind.CloseBrace);
        }

        return importDecl;
    }

    private ExportDeclarationSyntax ParseExportDeclaration(Token exportKw)
    {
        var isTypeOnly = false;
        if (Check(TokenKind.TypeKeyword))
        {
            Advance();
            isTypeOnly = true;
        }

        if (Check(TokenKind.Star))
        {
            Advance();
            Expect(TokenKind.FromKeyword);
            var starPath = ExpectStringLiteral();
            return new ExportDeclarationSyntax(
                ExportDeclarationKind.Star,
                Array.Empty<NamedImportSyntax>(),
                starPath,
                isTypeOnly,
                new SourceRange(exportKw.Location, Peek(-1).Location));
        }

        var exports = new List<NamedImportSyntax>();
        Expect(TokenKind.OpenBrace);
        while (!Check(TokenKind.CloseBrace) && !IsAtEnd())
        {
            int loopStart = _position;
            var exportedName = ExpectImportExportName();
            string? alias = null;
            if (Check(TokenKind.AsKeyword))
            {
                Advance();
                alias = ExpectImportExportName();
            }
            exports.Add(new NamedImportSyntax(exportedName, alias,
                new SourceRange(Peek(-1).Location, Peek().Location)));
            if (Check(TokenKind.Comma))
                Advance();
            if (_position == loopStart)
                Advance();
        }
        Expect(TokenKind.CloseBrace);

        string? modulePath = null;
        if (Check(TokenKind.FromKeyword))
        {
            Advance();
            modulePath = ExpectStringLiteral();
        }

        return new ExportDeclarationSyntax(
            ExportDeclarationKind.Named,
            exports,
            modulePath,
            isTypeOnly,
            new SourceRange(exportKw.Location, Peek(-1).Location));
    }

    private List<SyntaxNode> ParseClassBody()
    {
        Expect(TokenKind.OpenBrace);
        var members = new List<SyntaxNode>();

        while (!Check(TokenKind.CloseBrace) && !IsAtEnd())
        {
            int loopStart = _position;
            var member = ParseClassMember();
            if (member != null) members.Add(member);
            if (_position == loopStart) Advance();
        }

        Expect(TokenKind.CloseBrace);
        return members;
    }

    private SyntaxNode? ParseClassMember()
    {
        var decorators = ParseDecorators();
        var mods = ParseModifiers();
        bool isStatic = mods.Any(m => m.Token.Kind == TokenKind.StaticKeyword);
        bool isAbstract = mods.Any(m => m.Token.Kind == TokenKind.AbstractKeyword);

        if (isStatic && Check(TokenKind.OpenBrace))
        {
            var body = ParseBlock();
            return new StaticBlockSyntax(body, body.Range);
        }

        if (Check(TokenKind.OpenBracket))
            return ParseIndexSignature(mods);

        if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.OpenParen)
        {
            if (Peek().Text == "constructor")
                return ParseConstructor(mods, decorators);
            return ParseMethodOrProperty(mods, decorators);
        }

        if ((Check(TokenKind.GetKeyword) || Check(TokenKind.SetKeyword)) &&
            (IsMemberNameToken(Peek(1).Kind) || Peek(1).Kind == TokenKind.Hash))
        {
            return ParseAccessor(mods, decorators);
        }

        if (IsMemberNameToken(Peek().Kind) || Check(TokenKind.Hash))
        {
            return ParseMethodOrProperty(mods, decorators);
        }

        if (mods.Count > 0)
            return null;

        Advance();
        return null;
    }

    private ConstructorDeclarationSyntax ParseConstructor(List<SyntaxToken> mods, List<DecoratorSyntax>? decorators = null)
    {
        bool plainHeader = Peek() is { Kind: TokenKind.Identifier, Text: "constructor" } && mods.Count == 0;
        var name = ExpectIdentifier();
        var parameters = ParseParameterList();
        RejectParameterPatterns(parameters);
        var body = ParseBlock();
        var ctor = new ConstructorDeclarationSyntax(parameters, body, body.Range)
        {
            HasPlainConstructorHeader = plainHeader
        };
        if (decorators != null)
            ctor.Decorators.AddRange(decorators);
        return ctor;
    }

    private (string Name, bool IsPrivateName) ParseClassMemberName()
    {
        if (Check(TokenKind.Hash))
        {
            Advance();
            var name = ExpectMemberName();
            return ($"#{name}", true);
        }
        return (ExpectMemberName(), false);
    }

    private SyntaxNode ParseAccessor(List<SyntaxToken> mods, List<DecoratorSyntax>? decorators)
    {
        var accessorToken = Advance();
        bool isGetter = accessorToken.Kind == TokenKind.GetKeyword;
        var (name, isPrivateName) = ParseClassMemberName();
        ParameterSyntax? parameter = null;
        if (Check(TokenKind.OpenParen))
        {
            var parameters = ParseParameterList();
            RejectParameterPatterns(parameters);
            if (isGetter && parameters.Count != 0)
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "A getter cannot have parameters", accessorToken.Location));
            if (!isGetter && parameters.Count != 1)
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "A setter must have exactly one parameter", accessorToken.Location));
            parameter = parameters.FirstOrDefault();
        }
        else if (!isGetter)
        {
            Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "A setter requires one parameter", accessorToken.Location));
        }

        var type = Check(TokenKind.Colon) ? ParseTypeAnnotation() : null;
        SyntaxNode? body = Check(TokenKind.OpenBrace) ? ParseBlock() : null;
        if (body == null && Check(TokenKind.Semicolon)) Advance();
        var range = new SourceRange(accessorToken.Location, Peek(-1).Location);
        var accessor = new AccessorDeclarationSyntax(name, isGetter, parameter, type, body, range,
            mods.Any(m => m.Token.Kind == TokenKind.StaticKeyword),
            mods.Any(m => m.Token.Kind == TokenKind.AbstractKeyword),
            isPrivateName)
        {
            HasNonPublicAccess = mods.Any(m => m.Token.Kind is TokenKind.PrivateKeyword or TokenKind.ProtectedKeyword)
        };
        if (decorators != null)
            accessor.Decorators.AddRange(decorators);
        return accessor;
    }

    private SyntaxNode ParseIndexSignature(List<SyntaxToken> mods)
    {
        var open = Expect(TokenKind.OpenBracket);
        var name = ExpectIdentifier();
        Expect(TokenKind.Colon);
        var keyType = ParseType();
        Expect(TokenKind.CloseBracket);
        Expect(TokenKind.Colon);
        var valueType = ParseType();
        if (Check(TokenKind.Semicolon)) Advance();
        return new IndexSignatureSyntax(name, keyType, valueType,
            mods.Any(m => m.Token.Kind == TokenKind.ReadonlyKeyword),
            new SourceRange(open.Location, Peek(-1).Location));
    }

    private SyntaxNode ParseMethodOrProperty(List<SyntaxToken> mods, List<DecoratorSyntax>? decorators = null)
    {
        bool plainName = IsPlainIdentifier(Peek());
        var (name, isPrivateName) = ParseClassMemberName();
        bool optionalMethod = Check(TokenKind.Question) && Peek(1).Kind is TokenKind.OpenParen or TokenKind.LessThan;
        if (optionalMethod) Advance();
        bool hasGenericList = Check(TokenKind.LessThan);
        var genericParams = ParseGenericParameters();

        if (Check(TokenKind.OpenParen))
        {
            var parameters = ParseParameterList();
            var returnType = Check(TokenKind.Colon) ? (TypeSyntax?)ParseTypeAnnotation() : null;
            SyntaxNode? body = Check(TokenKind.OpenBrace) ? ParseBlock() : null;
            if (body != null) body = ApplyParameterPatterns(parameters, body);
            if (body == null && Check(TokenKind.Semicolon)) Advance();

            bool isAsync = mods.Any(m => m.Token.Kind == TokenKind.AsyncKeyword);
            var range = new SourceRange(Peek(-1).Location, Peek().Location);
            var method = new MethodDeclarationSyntax(name, parameters, returnType, body, isAsync, range,
                mods.Any(m => m.Token.Kind == TokenKind.StaticKeyword),
                mods.Any(m => m.Token.Kind == TokenKind.AbstractKeyword),
                isPrivateName)
            {
                HasNonPublicAccess = mods.Any(m => m.Token.Kind is TokenKind.PrivateKeyword or TokenKind.ProtectedKeyword)
            };
            method.IsOptional = optionalMethod;
            method.GenericParameters.AddRange(genericParams);
            if (decorators != null)
                method.Decorators.AddRange(decorators);
            return method;
        }

        if (genericParams.Count > 0)
        {
            Diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                "Generic parameters are only valid on methods",
                Peek(-1).Location));
        }

        bool fieldOptional = false;
        if (Check(TokenKind.Question) && Peek(1).Kind == TokenKind.Colon)
        {
            fieldOptional = true;
            Advance();
        }
        TypeSyntax? type = null;
        if (Check(TokenKind.Colon))
        {
            Advance();
            type = ParseType();
            if (fieldOptional && type is not NullableTypeSyntax)
                type = new NullableTypeSyntax(type, type.Range);
        }
        ExpressionSyntax? initializer = null;
        if (Check(TokenKind.Equals))
        {
            Advance();
            initializer = ParseExpression();
        }
        if (Check(TokenKind.Semicolon)) Advance();
        var fieldRange = new SourceRange(Peek(-1).Location, Peek().Location);

        bool isReadonly = mods.Any(m => m.Token.Kind == TokenKind.ReadonlyKeyword);
        var field = new FieldDeclarationSyntax(name, type ?? AnyType(fieldRange.Start), initializer, fieldRange, isReadonly,
            mods.Any(m => m.Token.Kind == TokenKind.StaticKeyword),
            mods.Any(m => m.Token.Kind == TokenKind.AbstractKeyword),
            isPrivateName)
        {
            HasPlainFieldHeader = plainName && !hasGenericList && mods.Count == 0,
            HasTypeAnnotation = type != null,
            HasNonPublicAccess = mods.Any(m => m.Token.Kind is TokenKind.PrivateKeyword or TokenKind.ProtectedKeyword)
        };
        if (decorators != null)
            field.Decorators.AddRange(decorators);
        return field;
    }

    private List<ParameterSyntax> ParseParameterList(bool allowTerminalInferredOptional = false)
    {
        Expect(TokenKind.OpenParen);
        var parameters = new List<ParameterSyntax>();

        while (!Check(TokenKind.CloseParen) && !IsAtEnd())
        {
            int loopStart = _position;
            bool isPropertyParameter = false;
            bool isNonPublic = false;
            bool isRest = false;
            while (Check(TokenKind.PrivateKeyword) || Check(TokenKind.PublicKeyword) ||
                   Check(TokenKind.ProtectedKeyword) || Check(TokenKind.ReadonlyKeyword))
            {
                isPropertyParameter = true;
                isNonPublic |= Check(TokenKind.PrivateKeyword) || Check(TokenKind.ProtectedKeyword);
                Advance();
            }
            if (Check(TokenKind.DotDotDot))
            {
                isRest = true;
                Advance();
            }
            bool hasIdentifierName = Check(TokenKind.Identifier);
            bool plainName = IsPlainIdentifier(Peek());
            ExpressionSyntax? bindingPattern = null;
            string name;
            SourceLocation nameLocation;
            if (!isPropertyParameter && (Check(TokenKind.OpenBracket) || Check(TokenKind.OpenBrace)))
            {
                // `([k, v]: T)` / `({ a, b }: T)`: a synthetic parameter plus a
                // destructuring declaration prepended to the body.
                bindingPattern = ParseBindingPatternSyntax();
                name = SyntheticPatternName("$pat", bindingPattern);
                nameLocation = bindingPattern.Range.Start;
                plainName = false;
            }
            else
            {
                name = ExpectMemberName();
                nameLocation = Peek(-1).Location;
            }
            bool optional = false;
            if (Check(TokenKind.Question) && Peek(1).Kind == TokenKind.Colon)
            {
                optional = true;
                Advance();
            }
            else if (allowTerminalInferredOptional && hasIdentifierName && !isRest && !isPropertyParameter &&
                     Check(TokenKind.Question) &&
                     (Peek(1).Kind == TokenKind.CloseParen ||
                      Peek(1).Kind == TokenKind.Comma && Peek(2).Kind == TokenKind.CloseParen))
            {
                optional = true;
                Advance();
            }
            bool typeWasInferred = !Check(TokenKind.Colon);
            int annotationStart = _position;
            var annotationColon = Peek();
            var annotationAtom = Peek(1);
            TypeSyntax type = !typeWasInferred
                ? ParseTypeAnnotation()
                : AnyType(nameLocation);
            bool plainType = WasPlainPrimitiveAnnotation(annotationStart, annotationColon, annotationAtom, type, allowVoid: false);
            if (optional && type is not NullableTypeSyntax)
                type = new NullableTypeSyntax(type, type.Range);
            ExpressionSyntax? defaultVal = null;
            if (Check(TokenKind.Equals))
            {
                if (isRest)
                    Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                        "A rest parameter cannot have a default value", Peek().Location));
                Advance();
                defaultVal = ParseExpression();
            }
            var paramRange = new SourceRange(Peek(-1).Location, Peek().Location);
            var parameter = new ParameterSyntax(name, type, defaultVal, paramRange, typeWasInferred, isRest)
            {
                IsPropertyParameter = isPropertyParameter,
                HasNonPublicAccess = isNonPublic,
                HasPlainPrimitiveParameter = plainName && plainType && !isPropertyParameter &&
                    !isRest && !optional && defaultVal == null
            };
            parameters.Add(parameter);
            if (bindingPattern != null)
                _parameterPatterns[parameter] = bindingPattern;
            if (isRest && !Check(TokenKind.CloseParen))
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    "A rest parameter must be the last parameter", Peek().Location));
            if (Check(TokenKind.Comma)) Advance();
            // Malformed input must not stall the cursor; skip the bad token.
            if (_position == loopStart) Advance();
        }

        Expect(TokenKind.CloseParen);
        return parameters;
    }

    private readonly Dictionary<ParameterSyntax, ExpressionSyntax> _parameterPatterns =
        new(ReferenceEqualityComparer.Instance);

    // Array or object binding pattern in a parameter or for-of header. The
    // pattern is kept as the same literal syntax that a destructuring
    // declaration uses, so the binder needs no new construct.
    private ExpressionSyntax ParseBindingPatternSyntax()
    {
        int patternDiagnostics = Diagnostics.Count;
        var pattern = Check(TokenKind.OpenBracket) ? (ExpressionSyntax)ParseArrayLiteral() : ParseObjectLiteral();
        DiscardBindingSeparatorDiagnostics(patternDiagnostics, pattern);
        ValidateBindingPattern(pattern);
        return pattern;
    }

    private static string SyntheticPatternName(string prefix, ExpressionSyntax pattern)
    {
        var at = pattern.Range.Start;
        return $"{prefix}{at.Line}_{at.Column}_{at.Offset}";
    }

    // Prepends `let <pattern> = <synthetic parameter>` for every pattern
    // parameter. The declarations live in the function body scope, like the
    // parameters themselves.
    private SyntaxNode ApplyParameterPatterns(List<ParameterSyntax> parameters, SyntaxNode body)
    {
        List<SyntaxNode>? declarations = null;
        foreach (var parameter in parameters)
        {
            if (!_parameterPatterns.TryGetValue(parameter, out var pattern)) continue;
            declarations ??= new List<SyntaxNode>();
            declarations.Add(new DestructuringVariableDeclarationSyntax(pattern is ArrayLiteralExpressionSyntax,
                new List<BindingElementSyntax>(),
                new IdentifierExpressionSyntax(parameter.Name, new SourceRange(pattern.Range.Start, pattern.Range.Start)),
                isConst: false, pattern.Range, pattern)
            { IsLet = true });
        }
        if (declarations == null) return body;
        if (body is BlockStatementSyntax block)
        {
            declarations.AddRange(block.Statements);
            return new BlockStatementSyntax(declarations, block.Range);
        }
        declarations.Add(body);
        return new BlockStatementSyntax(declarations, body.Range);
    }

    private void RejectParameterPatterns(List<ParameterSyntax> parameters)
    {
        foreach (var parameter in parameters)
            if (_parameterPatterns.TryGetValue(parameter, out var pattern))
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    "Destructuring parameters are not supported in constructors and accessors", pattern.Range.Start));
    }

    // True when the parenthesis at `openPosition` closes before `=>` or a `:`
    // return type. Keeps the tentative pattern parse away from `({ ... })`
    // expressions, which would otherwise be parsed twice per nesting level.
    private bool ParenListEndsInArrowOrReturnType(int openPosition)
    {
        int depth = 0;
        for (int i = openPosition; i < _tokens.Count; i++)
        {
            var kind = _tokens[i].Kind;
            if (kind == TokenKind.OpenParen) depth++;
            else if (kind == TokenKind.CloseParen && --depth == 0)
                return i + 1 < _tokens.Count &&
                    _tokens[i + 1].Kind is TokenKind.FatArrow or TokenKind.Colon;
        }
        return false;
    }

    // `[` or `{` at `openPosition`: true when its matching close is followed by `of`.
    private bool PatternFollowedByOf(int openPosition)
    {
        int depth = 0;
        for (int i = openPosition; i < _tokens.Count; i++)
        {
            var kind = _tokens[i].Kind;
            if (kind is TokenKind.OpenBracket or TokenKind.OpenBrace) depth++;
            else if (kind is TokenKind.CloseBracket or TokenKind.CloseBrace && --depth == 0)
                return i + 1 < _tokens.Count && _tokens[i + 1].Kind == TokenKind.OfKeyword;
        }
        return false;
    }

    private List<GenericParameterSyntax> ParseGenericParameters()
    {
        var result = new List<GenericParameterSyntax>();
        if (!Check(TokenKind.LessThan)) return result;

        Advance();
        while (!CheckCloseAngle() && !IsAtEnd())
        {
            int loopStart = _position;
            bool isConst = false;
            var start = Peek().Location;
            if (Check(TokenKind.ConstKeyword))
            {
                isConst = true;
                start = Advance().Location;
            }
            var name = ExpectIdentifier();
            var param = new GenericParameterSyntax(name, start, isConst);
            if (Check(TokenKind.ExtendsKeyword))
            {
                Advance();
                param.Constraints.Add(ParseType());
            }
            if (Check(TokenKind.Equals))
            {
                Advance();
                param.DefaultType = ParseType();
            }
            result.Add(param);
            if (Check(TokenKind.Comma)) Advance();
            if (_position == loopStart) Advance();
        }
        ExpectCloseAngle();
        return result;
    }

    // Type parsing
    public TypeSyntax ParseType()
    {
        var hasLeadingPipe = Check(TokenKind.Pipe);
        if (hasLeadingPipe)
        {
            Advance();
        }

        if (Check(TokenKind.Identifier) && Peek().Text == "asserts")
        {
            var assertsTok = Advance();
            var parameterName = ExpectMemberName();
            TypeSyntax? targetType = null;
            if (Check(TokenKind.Identifier) && Peek().Text == "is")
            {
                Advance();
                targetType = ParseType();
            }

            return new AssertionTypeSyntax(parameterName, targetType,
                new SourceRange(assertsTok.Location, (targetType?.Range.End) ?? Peek(-1).Location));
        }

        var type = ParseIntersectionType();

        if (Check(TokenKind.ExtendsKeyword))
        {
            Advance();
            var extendsType = ParseIntersectionType();
            Expect(TokenKind.Question);
            var trueType = ParseType();
            Expect(TokenKind.Colon);
            var falseType = ParseType();
            type = new ConditionalTypeSyntax(type, extendsType, trueType, falseType,
                new SourceRange(type.Range.Start, falseType.Range.End));
        }

        if (hasLeadingPipe || Check(TokenKind.Pipe))
        {
            var members = new List<TypeSyntax> { type };
            while (Check(TokenKind.Pipe))
            {
                Advance();
                members.Add(ParseIntersectionType());
            }
            type = new UnionTypeSyntax(members,
                new SourceRange(members[0].Range.Start, members[^1].Range.End));
        }

        if (Check(TokenKind.Question))
        {
            Advance();
            type = new NullableTypeSyntax(type, new SourceRange(type.Range.Start, Peek(-1).Location));
        }

        if (type is NamedTypeSyntax { TypeArguments.Count: 0 } namedPredicateTarget &&
            Check(TokenKind.Identifier) &&
            Peek().Text == "is")
        {
            Advance();
            var targetType = ParseType();
            type = new TypePredicateSyntax(namedPredicateTarget.Name, targetType,
                new SourceRange(namedPredicateTarget.Range.Start, targetType.Range.End));
        }

        return type;
    }

    private TypeSyntax ParseIntersectionType()
    {
        var type = ParseTypeWithSuffixes();
        if (!Check(TokenKind.Ampersand))
            return type;

        var members = new List<TypeSyntax> { type };
        while (Check(TokenKind.Ampersand))
        {
            Advance();
            members.Add(ParseTypeWithSuffixes());
        }

        return new IntersectionTypeSyntax(members,
            new SourceRange(members[0].Range.Start, members[^1].Range.End));
    }

    private TypeSyntax ParseTypeWithSuffixes()
    {
        var isReadonlyArray = false;
        var readonlyLocation = Peek().Location;
        if (Check(TokenKind.ReadonlyKeyword))
        {
            isReadonlyArray = true;
            readonlyLocation = Advance().Location;
        }

        var type = ParsePrimaryType();

        while (Check(TokenKind.OpenBracket))
        {
            if (Peek(1).Kind == TokenKind.CloseBracket)
            {
                Advance();
                Advance();
                type = new ArrayTypeSyntax(
                    type,
                    new SourceRange(isReadonlyArray ? readonlyLocation : type.Range.Start, Peek(-1).Location),
                    isReadonlyArray);
            }
            else
            {
                Advance();
                var indexType = ParseType();
                Expect(TokenKind.CloseBracket);
                type = new IndexedAccessTypeSyntax(
                    type,
                    indexType,
                    new SourceRange(isReadonlyArray ? readonlyLocation : type.Range.Start, Peek(-1).Location));
            }

            isReadonlyArray = false;
        }

        return type;
    }

    private TypeSyntax ParsePrimaryType()
    {
        if (Check(TokenKind.Identifier) && Peek().Text == "keyof")
        {
            var keyofTok = Advance();
            var operand = ParseTypeWithSuffixes();
            return new KeyofTypeSyntax(operand, new SourceRange(keyofTok.Location, operand.Range.End));
        }

        if (Check(TokenKind.Identifier) && Peek().Text == "typeof")
        {
            var typeofTok = Advance();
            var operand = ParsePostfix();
            return new TypeofTypeSyntax(operand, new SourceRange(typeofTok.Location, operand.Range.End));
        }

        if (Check(TokenKind.Identifier) && Peek().Text == "infer")
        {
            var inferTok = Advance();
            var name = ExpectIdentifier();
            return new InferTypeSyntax(name, new SourceRange(inferTok.Location, Peek(-1).Location));
        }

        if (Check(TokenKind.OpenBrace))
        {
            return ParseMapType();
        }

        if (Check(TokenKind.OpenParen))
        {
            if (IsFunctionTypeAhead())
                return ParseFunctionType();

            Advance();
            var innerType = ParseType();
            Expect(TokenKind.CloseParen);
            return innerType;
        }

        if (Check(TokenKind.OpenBracket))
        {
            // Tuple [A, B, ...]; [T] is a one-element tuple, not T[]. Tuples surface as
            // arrays: homogeneous element type when members agree, any otherwise.
            Advance();
            var members = new List<TypeSyntax> { ParseType() };
            while (Check(TokenKind.Comma))
            {
                Advance();
                members.Add(ParseType());
            }
            Expect(TokenKind.CloseBracket);
            return new TupleTypeSyntax(members,
                new SourceRange(members[0].Range.Start, members[^1].Range.End));
        }

        if (Check(TokenKind.NullLiteral))
        {
            var nullTok = Advance();
            return new NamedTypeSyntax("null", nullTok.Location);
        }

        if (Check(TokenKind.StringLiteral) ||
            Check(TokenKind.IntegerLiteral) ||
            Check(TokenKind.FloatLiteral) ||
            Check(TokenKind.TrueLiteral) ||
            Check(TokenKind.FalseLiteral) ||
            Check(TokenKind.TemplateLiteral))
        {
            var literal = Advance();
            if (literal.Template is { } templateType) ValidatePlainTemplate(templateType);
            return new LiteralTypeSyntax(literal, new SourceRange(literal.Location, literal.Location));
        }

        if (Check(TokenKind.ConstKeyword))
        {
            var constTok = Advance();
            return new NamedTypeSyntax("const", constTok.Location);
        }

        // `new (…) => T` constructor types parse as plain function types.
        if (Check(TokenKind.NewKeyword) && Peek(1).Kind == TokenKind.OpenParen)
        {
            Advance();
            return ParseFunctionType();
        }

        if (Check(TokenKind.AwaitKeyword) || Check(TokenKind.PromiseKeyword))
        {
            Advance();
            Expect(TokenKind.LessThan);
            var elemType = ParseType();
            ExpectCloseAngle();
            return new PromiseTypeSyntax(elemType, elemType.Range);
        }

        if (IsTypeKeyword(Peek().Kind))
        {
            var token = Advance();
            return new PrimitiveTypeSyntax(token, new SourceRange(token.Location, token.Location));
        }

        return ParseNamedType();
    }

    private static bool IsTypeKeyword(TokenKind kind) => kind switch
    {
        TokenKind.VoidKeyword or TokenKind.BoolKeyword or
        TokenKind.Int8Keyword or TokenKind.UInt8Keyword or
        TokenKind.Int16Keyword or TokenKind.UInt16Keyword or
        TokenKind.Int32Keyword or TokenKind.UInt32Keyword or
        TokenKind.Int64Keyword or TokenKind.UInt64Keyword or
        TokenKind.Float32Keyword or TokenKind.Float64Keyword or
        TokenKind.DecimalKeyword or TokenKind.BigintKeyword or
        TokenKind.StringKeyword or TokenKind.BytesKeyword or
        TokenKind.DateTimeKeyword or TokenKind.GuidKeyword or
        TokenKind.NumberKeyword or TokenKind.AnyKeyword => true,
        _ => false
    };

    private TypeSyntax ParseFunctionType()
    {
        // (a: T, b: U) => R
        var open = Expect(TokenKind.OpenParen);
        var parameters = new List<ParameterSyntax>();
        while (!Check(TokenKind.CloseParen) && !IsAtEnd())
        {
            int loopStart = _position;
            var name = ExpectMemberName();
            bool optional = false;
            if (Check(TokenKind.Question) && Peek(1).Kind == TokenKind.Colon)
            {
                optional = true;
                Advance();
            }
            bool typeWasInferred = !Check(TokenKind.Colon);
            TypeSyntax paramType = !typeWasInferred
                ? ParseTypeAnnotation()
                : AnyType(Peek().Location);
            if (optional && paramType is not NullableTypeSyntax)
                paramType = new NullableTypeSyntax(paramType, paramType.Range);
            parameters.Add(new ParameterSyntax(name, paramType, null,
                new SourceRange(Peek(-1).Location, Peek().Location),
                typeWasInferred));
            if (Check(TokenKind.Comma)) Advance();
            if (_position == loopStart) Advance();
        }
        Expect(TokenKind.CloseParen);
        Expect(TokenKind.FatArrow);
        var returnType = ParseType();
        return new FunctionTypeSyntax(parameters, returnType,
            new SourceRange(open.Location, Peek(-1).Location));
    }

    private bool IsFunctionTypeAhead()
    {
        if (!Check(TokenKind.OpenParen))
            return false;

        var depth = 0;
        for (var i = _position; i < _tokens.Count; i++)
        {
            var kind = _tokens[i].Kind;
            if (kind == TokenKind.OpenParen)
            {
                depth++;
                continue;
            }

            if (kind == TokenKind.CloseParen)
            {
                depth--;
                if (depth == 0)
                    return i + 1 < _tokens.Count && _tokens[i + 1].Kind == TokenKind.FatArrow;
            }
        }

        return false;
    }

    private static PrimitiveTypeSyntax AnyType(SourceLocation location) =>
        new(new Token(TokenKind.AnyKeyword, "any", location), new SourceRange(location, location));


    private TypeSyntax ParseMapType()
    {
        // `{K: V}` (legacy map shorthand, single type-keyword key) or an
        // anonymous object type `{ a: T; b?: U }`.
        var open = Expect(TokenKind.OpenBrace);

        if (Check(TokenKind.OpenBracket))
        {
            Advance();
            var typeParameterName = ExpectMemberName();
            Expect(TokenKind.InKeyword);
            var sourceType = ParseType();
            Expect(TokenKind.CloseBracket);
            Expect(TokenKind.Colon);
            var valueType = ParseType();
            if (Check(TokenKind.Semicolon) || Check(TokenKind.Comma)) Advance();
            Expect(TokenKind.CloseBrace);
            return new MappedTypeSyntax(typeParameterName, sourceType, valueType,
                new SourceRange(open.Location, Peek(-1).Location));
        }

        if (IsTypeKeyword(Peek().Kind) && Peek(1).Kind == TokenKind.Colon)
        {
            var keyType = ParseType();
            Expect(TokenKind.Colon);
            var valueType = ParseType();
            Expect(TokenKind.CloseBrace);
            return new MapTypeSyntax(keyType, valueType, new SourceRange(keyType.Range.Start, Peek(-1).Location));
        }

        var members = new List<ObjectTypeMemberSyntax>();
        while (!Check(TokenKind.CloseBrace) && !IsAtEnd())
        {
            int loopStart = _position;
            var isReadonly = false;
            if (Check(TokenKind.ReadonlyKeyword))
            {
                isReadonly = true;
                Advance();
            }
            var name = ExpectMemberName();
            bool optional = false;
            if (Check(TokenKind.Question))
            {
                optional = true;
                Advance();
            }
            Expect(TokenKind.Colon);
            var memberType = ParseType();
            members.Add(new ObjectTypeMemberSyntax(name, memberType, optional, isReadonly));
            if (Check(TokenKind.Semicolon) || Check(TokenKind.Comma)) Advance();
            if (_position == loopStart) Advance();
        }
        Expect(TokenKind.CloseBrace);
        return new ObjectTypeSyntax(members, new SourceRange(open.Location, Peek(-1).Location));
    }

    private TypeSyntax ParseNamedType()
    {
        var name = ExpectIdentifier();
        var type = new NamedTypeSyntax(name, Peek(-1).Location);

        if (Check(TokenKind.LessThan))
        {
            Advance();
            while (!CheckCloseAngle() && !IsAtEnd())
            {
                int loopStart = _position;
                type.TypeArguments.Add(ParseType());
                if (Check(TokenKind.Comma)) Advance();
                if (_position == loopStart) Advance();
            }
            ExpectCloseAngle();
        }

        return type;
    }

    private TypeSyntax ParseTypeAnnotation()
    {
        Expect(TokenKind.Colon);
        return ParseType();
    }

    // Statement parsing
    public SyntaxNode ParseStatement()
    {
        if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.Colon)
        {
            var label = Advance();
            Advance(); // colon
            var statement = ToStatement(ParseStatement());
            return new LabelledStatementSyntax(label.Text, statement,
                new SourceRange(label.Location, statement.Range.End));
        }

        return Peek().Kind switch
        {
            TokenKind.OpenBrace => ParseBlock(),
            TokenKind.FuncKeyword => ParseFunctionDeclaration(new List<SyntaxToken>()),
            TokenKind.ReturnKeyword => ParseReturnStatement(),
            TokenKind.YieldKeyword => ParseYieldStatement(),
            TokenKind.IfKeyword => ParseIfStatement(),
            TokenKind.SwitchKeyword => ParseSwitchStatement(),
            TokenKind.WhileKeyword => ParseWhileStatement(),
            TokenKind.DoKeyword => ParseDoWhileStatement(),
            TokenKind.ForKeyword => ParseForStatement(),
            TokenKind.BreakKeyword => ParseBreakStatement(),
            TokenKind.ContinueKeyword => ParseContinueStatement(),
            TokenKind.ThrowKeyword => ParseThrowStatement(),
            TokenKind.TryKeyword => ParseTryStatement(),
            TokenKind.LetKeyword => ParseVariableStatement(false),
            TokenKind.ConstKeyword => ParseVariableStatement(true),
            TokenKind.Identifier when IsVarDeclarationStart() => ParseVariableStatement(false),
            TokenKind.ClassKeyword => ParseClassDeclaration(new List<SyntaxToken>()),
            TokenKind.Semicolon => new ExpressionStatementSyntax(
                new LiteralExpressionSyntax(Advance(), Peek().Location), Peek().Location),
            _ => ParseExpressionStatement(),
        };
    }

    private BlockStatementSyntax ParseBlock()
    {
        var openBrace = Advance();
        var statements = new List<SyntaxNode>();

        while (!Check(TokenKind.CloseBrace) && !IsAtEnd())
        {
            int loopStart = _position;
            statements.Add(ParseStatement());
            if (_position == loopStart) Advance();
        }

        var closeBrace = Expect(TokenKind.CloseBrace);
        return new BlockStatementSyntax(statements, new SourceRange(openBrace.Location, closeBrace.Location));
    }

    private ReturnStatementSyntax ParseReturnStatement()
    {
        var returnKw = Advance();
        ExpressionSyntax? value = null;
        // ASI: a line break after `return` terminates the statement.
        if (!Check(TokenKind.Semicolon) && !Check(TokenKind.CloseBrace) && !IsAtEnd() &&
            Peek().Location.Line == returnKw.Location.Line)
        {
            value = ParseExpression();
        }
        if (Check(TokenKind.Semicolon)) Advance();
        return new ReturnStatementSyntax(value, new SourceRange(returnKw.Location, Peek(-1).Location));
    }

    private YieldStatementSyntax ParseYieldStatement()
    {
        var yieldKw = Advance();
        ExpressionSyntax? value = null;
        if (!Check(TokenKind.Semicolon) && !Check(TokenKind.CloseBrace) && !IsAtEnd() &&
            Peek().Location.Line == yieldKw.Location.Line)
        {
            value = ParseExpression();
        }
        if (Check(TokenKind.Semicolon)) Advance();
        return new YieldStatementSyntax(value, new SourceRange(yieldKw.Location, Peek(-1).Location));
    }

    private IfStatementSyntax ParseIfStatement()
    {
        var ifKw = Advance();
        Expect(TokenKind.OpenParen);
        var condition = ParseExpression();
        Expect(TokenKind.CloseParen);
        var thenBranch = ParseStatement();
        StatementSyntax? elseBranch = null;
        if (Check(TokenKind.ElseKeyword))
        {
            Advance();
            var elseStmt = ParseStatement();
            elseBranch = ToStatement(elseStmt);
        }
        return new IfStatementSyntax(condition, ToStatement(thenBranch), elseBranch,
            new SourceRange(ifKw.Location, Peek(-1).Location));
    }

    private SwitchStatementSyntax ParseSwitchStatement()
    {
        var switchKeyword = Advance();
        Expect(TokenKind.OpenParen);
        var expression = ParseExpression();
        Expect(TokenKind.CloseParen);
        Expect(TokenKind.OpenBrace);

        var clauses = new List<SwitchClauseSyntax>();
        bool seenDefault = false;
        while (!Check(TokenKind.CloseBrace) && !IsAtEnd())
        {
            int clauseStart = _position;
            ExpressionSyntax? test;
            var start = Peek().Location;
            if (Check(TokenKind.CaseKeyword))
            {
                Advance();
                test = ParseExpression();
                Expect(TokenKind.Colon);
            }
            else if (Check(TokenKind.DefaultKeyword))
            {
                Advance();
                test = null;
                if (seenDefault)
                    Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                        "A switch statement can only contain one default clause", start));
                seenDefault = true;
                Expect(TokenKind.Colon);
            }
            else
            {
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    $"Expected 'case' or 'default', got {Peek().Kind}", start));
                Advance();
                continue;
            }

            var statements = new List<SyntaxNode>();
            while (!Check(TokenKind.CaseKeyword) && !Check(TokenKind.DefaultKeyword) &&
                   !Check(TokenKind.CloseBrace) && !IsAtEnd())
            {
                int statementStart = _position;
                statements.Add(ParseStatement());
                if (_position == statementStart) Advance();
            }

            clauses.Add(new SwitchClauseSyntax(test, statements,
                new SourceRange(start, Previous().Location)));
            if (_position == clauseStart) Advance();
        }

        var closeBrace = Expect(TokenKind.CloseBrace);
        return new SwitchStatementSyntax(expression, clauses,
            new SourceRange(switchKeyword.Location, closeBrace.Location));
    }

    private WhileStatementSyntax ParseWhileStatement()
    {
        var whileKw = Advance();
        Expect(TokenKind.OpenParen);
        var condition = ParseExpression();
        Expect(TokenKind.CloseParen);
        var body = ToStatement(ParseStatement());
        return new WhileStatementSyntax(condition, body, new SourceRange(whileKw.Location, Peek(-1).Location));
    }

    private DoWhileStatementSyntax ParseDoWhileStatement()
    {
        var doKw = Advance();
        var body = ToStatement(ParseStatement());
        Expect(TokenKind.WhileKeyword);
        Expect(TokenKind.OpenParen);
        var condition = ParseExpression();
        Expect(TokenKind.CloseParen);
        Expect(TokenKind.Semicolon);
        return new DoWhileStatementSyntax(body, condition, new SourceRange(doKw.Location, Peek(-1).Location));
    }

    private StatementSyntax ParseForStatement()
    {
        var forKw = Advance();
        Expect(TokenKind.OpenParen);

        // for (const [k, v] of pairs) / for (let { id } of rows): the variable
        // becomes a synthetic one and the pattern a destructuring declaration
        // at the top of each iteration's body.
        if ((Check(TokenKind.LetKeyword) || Check(TokenKind.ConstKeyword)) &&
            (Peek(1).Kind is TokenKind.OpenBracket or TokenKind.OpenBrace) &&
            PatternFollowedByOf(_position + 1))
        {
            bool patternConst = Check(TokenKind.ConstKeyword);
            var declarationKeyword = Advance();
            var pattern = ParseBindingPatternSyntax();
            Advance(); // of
            var patternIterable = ParseExpression();
            Expect(TokenKind.CloseParen);
            var patternBody = ToStatement(ParseStatement());
            string synthetic = SyntheticPatternName("$of_", pattern);
            var declaration = new DestructuringVariableDeclarationSyntax(pattern is ArrayLiteralExpressionSyntax,
                new List<BindingElementSyntax>(),
                new IdentifierExpressionSyntax(synthetic, new SourceRange(pattern.Range.Start, pattern.Range.Start)),
                patternConst, pattern.Range, pattern)
            { IsLet = !patternConst };
            var wrapped = new BlockStatementSyntax(new List<SyntaxNode> { declaration, patternBody }, patternBody.Range);
            return new ForOfStatementSyntax(synthetic, true, patternIterable, wrapped,
                new SourceRange(forKw.Location, Peek(-1).Location));
        }

        // RT-51: for (var x of xs) / for (var k in o) -> for (const $var_x of xs) { var x = $var_x; ... }
        // so the binder only has to hoist declarators.
        if (IsVarDeclarationStart() && IsMemberNameToken(Peek(1).Kind) &&
            (Peek(2).Kind == TokenKind.OfKeyword || Peek(2).Kind == TokenKind.InKeyword))
        {
            var varKw = Advance();
            var varName = Advance().Text;
            var varKind = Advance().Kind;
            var varEnumerable = ParseExpression();
            Expect(TokenKind.CloseParen);
            var varBody = ToStatement(ParseStatement());
            string tmp = "$var_" + varName;
            var tmpRange = new SourceRange(varKw.Location, varKw.Location);
            var assign = new VariableDeclarationSyntax(varName, null,
                new IdentifierExpressionSyntax(tmp, tmpRange), false, tmpRange) { IsVar = true };
            var varWrapped = new BlockStatementSyntax(new List<SyntaxNode> { assign, varBody }, varBody.Range);
            var varRange = new SourceRange(forKw.Location, Peek(-1).Location);
            return varKind == TokenKind.OfKeyword
                ? new ForOfStatementSyntax(tmp, true, varEnumerable, varWrapped, varRange)
                : new ForInStatementSyntax(tmp, true, varEnumerable, varWrapped, varRange);
        }

        // for (const x of iterable) { ... } / for (const key in value) { ... }
        if ((Check(TokenKind.LetKeyword) || Check(TokenKind.ConstKeyword)) &&
            IsMemberNameToken(Peek(1).Kind) &&
            (Peek(2).Kind == TokenKind.OfKeyword || Peek(2).Kind == TokenKind.InKeyword))
        {
            bool isConst = Check(TokenKind.ConstKeyword);
            Advance();
            var variable = Advance().Text;
            var kind = Advance().Kind;
            var enumerable = ParseExpression();
            Expect(TokenKind.CloseParen);
            var loopBody = ToStatement(ParseStatement());
            return kind == TokenKind.OfKeyword
                ? new ForOfStatementSyntax(variable, isConst, enumerable, loopBody,
                    new SourceRange(forKw.Location, Peek(-1).Location))
                : new ForInStatementSyntax(variable, isConst, enumerable, loopBody,
                    new SourceRange(forKw.Location, Peek(-1).Location));
        }

        SyntaxNode? initializer = null;
        if (!Check(TokenKind.Semicolon))
        {
            // Ciclo 9 (T, §3.47): el inicializador respeta `const`. Antes se
            // pasaba `false` siempre y `for (const i = 0; ...)` se ligaba
            // como `let`: el símbolo perdía `IsConst`, no se plegaba y
            // ningún diagnóstico de `const` disparaba sobre él.
            if (Check(TokenKind.LetKeyword) || Check(TokenKind.ConstKeyword) || IsVarDeclarationStart())
                initializer = ParseVariableStatement(Check(TokenKind.ConstKeyword));
            else
            {
                // RT-51: expression initializer, comma allowed: for (i = 0, j = 5; ...)
                var initExpr = ParseCommaExpression();
                Expect(TokenKind.Semicolon);
                initializer = new ExpressionStatementSyntax(initExpr, initExpr.Range);
            }
        }
        else
        {
            Advance();
        }

        ExpressionSyntax? condition = null;
        if (!Check(TokenKind.Semicolon))
        {
            condition = ParseExpression();
        }
        Advance();

        ExpressionSyntax? iterator = null;
        if (!Check(TokenKind.CloseParen))
        {
            iterator = ParseCommaExpression();
        }
        Expect(TokenKind.CloseParen);

        var body = ToStatement(ParseStatement());
        return new ForStatementSyntax(initializer, condition, iterator, body,
            new SourceRange(forKw.Location, Peek(-1).Location));
    }

    private BreakStatementSyntax ParseBreakStatement()
    {
        var keyword = Advance();
        string? label = null;
        if (Check(TokenKind.Identifier) && Peek().Location.Line == keyword.Location.Line)
            label = Advance().Text;
        if (Check(TokenKind.Semicolon)) Advance();
        return new BreakStatementSyntax(new SourceRange(keyword.Location, Peek(-1).Location), label);
    }

    private ContinueStatementSyntax ParseContinueStatement()
    {
        var keyword = Advance();
        string? label = null;
        if (Check(TokenKind.Identifier) && Peek().Location.Line == keyword.Location.Line)
            label = Advance().Text;
        if (Check(TokenKind.Semicolon)) Advance();
        return new ContinueStatementSyntax(new SourceRange(keyword.Location, Peek(-1).Location), label);
    }

    private ThrowStatementSyntax ParseThrowStatement()
    {
        var throwKw = Advance();
        var next = Peek();
        if (next.Location.Line > throwKw.Location.Line)
        {
            Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                "Line break not permitted after 'throw'.", next.Location));

            // Leave the next token to the enclosing parser for recovery.
            var range = new SourceRange(throwKw.Location, throwKw.Location);
            var placeholder = new LiteralExpressionSyntax(new Token(TokenKind.NullLiteral, "", throwKw.Location), range);
            return new ThrowStatementSyntax(placeholder, range);
        }

        var expr = ParseExpression();
        if (Check(TokenKind.Semicolon)) Advance();
        return new ThrowStatementSyntax(expr, new SourceRange(throwKw.Location, Peek(-1).Location));
    }

    private TryStatementSyntax ParseTryStatement()
    {
        var tryKw = Advance();
        var tryBlock = ParseBlock();

        string? catchVar = null;
        TypeSyntax? catchType = null;
        BlockStatementSyntax? catchBlock = null;

        if (Check(TokenKind.CatchKeyword))
        {
            Advance();
            if (Check(TokenKind.OpenParen))
            {
                Advance();
                catchVar = ExpectIdentifier();
                if (Check(TokenKind.Colon))
                {
                    Advance();
                    catchType = ParseType();
                }
                Expect(TokenKind.CloseParen);
            }
            catchBlock = ParseBlock();
        }

        BlockStatementSyntax? finallyBlock = null;
        if (Check(TokenKind.FinallyKeyword))
        {
            Advance();
            finallyBlock = ParseBlock();
        }

        return new TryStatementSyntax(tryBlock, catchVar, catchType, catchBlock, finallyBlock,
            new SourceRange(tryKw.Location, Peek(-1).Location));
    }

    private SyntaxNode ParseVariableStatement(bool isConst)
    {
        var letKw = Advance();
        if (Check(TokenKind.OpenBracket) || Check(TokenKind.OpenBrace))
        {
            if (letKw.Kind == TokenKind.Identifier && letKw.Text == "var")
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    "'var' destructuring is not supported; use 'let' or 'const'", letKw.Location));
            return ParseDestructuringVariableStatement(isConst, letKw);
        }

        var declarations = new List<VariableDeclarationSyntax>();

        while (true)
        {
            var nameToken = Peek();
            var name = ExpectMemberName();
            TypeSyntax? typeAnn = null;
            if (Check(TokenKind.Colon))
            {
                typeAnn = ParseTypeAnnotation();
            }

            ExpressionSyntax? initializer = null;
            if (Check(TokenKind.Equals))
            {
                Advance();
                initializer = ParseExpression();
            }
            else if (isConst && IsMemberNameToken(nameToken.Kind))
            {
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    "'const' declarations must be initialized", nameToken.Location));
            }

            declarations.Add(new VariableDeclarationSyntax(name, typeAnn, initializer, isConst,
                new SourceRange(letKw.Location, Peek(-1).Location))
            { IsLet = letKw.Kind == TokenKind.LetKeyword, IsVar = letKw.Kind == TokenKind.Identifier && letKw.Text == "var" });

            if (Check(TokenKind.Comma))
            {
                Advance();
                continue;
            }
            break;
        }

        if (Check(TokenKind.Semicolon)) Advance();

        if (declarations.Count == 1)
            return declarations[0];
        return new VariableDeclarationListSyntax(declarations,
            new SourceRange(letKw.Location, Peek(-1).Location));
    }

    private SyntaxNode ParseDestructuringVariableStatement(bool isConst, Token keyword)
    {
        bool isArray = Check(TokenKind.OpenBracket);
        int patternDiagnostics = Diagnostics.Count;
        var pattern = isArray ? ParseArrayLiteral() : ParseObjectLiteral();
        DiscardBindingSeparatorDiagnostics(patternDiagnostics, pattern);
        ValidateBindingPattern(pattern);
        ExpressionSyntax? initializer = null;
        if (Check(TokenKind.Equals))
        {
            Advance();
            initializer = ParseExpression();
        }
        else
        {
            Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error, "A destructuring declaration requires an initializer", pattern.Range.Start));
        }
        if (Check(TokenKind.Semicolon)) Advance();
        return new DestructuringVariableDeclarationSyntax(isArray, new List<BindingElementSyntax>(), initializer, isConst,
            new SourceRange(keyword.Location, Peek(-1).Location), pattern) { IsLet = keyword.Kind == TokenKind.LetKeyword };
    }

    private void ValidateBindingPattern(ExpressionSyntax pattern)
    {
        switch (pattern)
        {
            case ArrayLiteralExpressionSyntax array:
                for (int i = 0; i < array.Elements.Count; i++)
                {
                    var element = array.Elements[i];
                    if (element is SpreadExpressionSyntax spread)
                    {
                        if (i != array.Elements.Count - 1)
                            Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                                "A rest binding must be the last element in a binding pattern", spread.Range.Start));
                        if (spread.Expression is AssignmentExpressionSyntax)
                            Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                                "A rest binding cannot have an initializer", spread.Range.Start));
                    }
                    else
                    {
                        ValidateBindingPatternElement(element);
                    }
                }
                break;

            case ObjectLiteralExpressionSyntax obj:
                for (int i = 0; i < obj.Properties.Count; i++)
                {
                    var property = obj.Properties[i];
                    if (property is ObjectSpreadPropertySyntax spread)
                    {
                        if (i != obj.Properties.Count - 1)
                            Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                                "A rest binding must be the last element in a binding pattern", spread.Range.Start));
                    }
                    else
                    {
                        ValidateBindingPatternElement(property.Value);
                    }
                }
                break;
        }
    }

    private void ValidateBindingPatternElement(ExpressionSyntax element)
    {
        if (element is AssignmentExpressionSyntax { OperatorToken.Kind: TokenKind.Equals } assignment)
        {
            ValidateBindingPatternElement(assignment.Target);
            return;
        }

        ValidateBindingPattern(element);
    }

    private ExpressionStatementSyntax ParseExpressionStatement()
    {
        var expr = ParseCommaExpression();
        if (Check(TokenKind.Semicolon)) Advance();
        return new ExpressionStatementSyntax(expr, expr.Range);
    }

    private static StatementSyntax ToStatement(SyntaxNode node)
    {
        if (node is StatementSyntax stmt) return stmt;
        return new ExpressionStatementSyntax(
            new LiteralExpressionSyntax(new Token(TokenKind.Nop, "", node.Range.Start), node.Range),
            node.Range);
    }

    // Expression parsing
    public ExpressionSyntax ParseExpression()
    {
        return ParseAssignment();
    }

    // RT-51: comma operator. Only entered where a comma cannot be an argument/element/declarator
    // separator: for headers, expression statements and parenthesised expressions.
    // `return a, b;` and `throw a, b;` are not supported (they keep ParseExpression).
    private ExpressionSyntax ParseCommaExpression()
    {
        var first = ParseAssignment();
        if (!Check(TokenKind.Comma)) return first;
        var list = new List<ExpressionSyntax> { first };
        while (Check(TokenKind.Comma))
        {
            Advance();
            list.Add(ParseAssignment());
        }
        return new SequenceExpressionSyntax(list, new SourceRange(first.Range.Start, list[^1].Range.End));
    }

    // RT-51: `var` is a contextual keyword recognised only at the start of a statement or `for`
    // initialiser, when a binding name (or pattern) follows. Everywhere else it stays an ordinary
    // identifier, so `.var`, `{ var: 1 }` and a class member called `var` keep parsing.
    private bool IsVarDeclarationStart() =>
        Check(TokenKind.Identifier) && Peek().Text == "var" &&
        (IsMemberNameToken(Peek(1).Kind) ||
         Peek(1).Kind is TokenKind.OpenBracket or TokenKind.OpenBrace && Peek(1).Location.Line == Peek().Location.Line);

    private ExpressionSyntax ParseAssignment()
    {
        int leftDiagnostics = Diagnostics.Count;
        var left = ParseTernary();

        if (Check(TokenKind.Equals) || Check(TokenKind.PlusEquals) ||
            Check(TokenKind.MinusEquals) || Check(TokenKind.StarEquals) ||
            Check(TokenKind.SlashEquals) || Check(TokenKind.PercentEquals) ||
            Check(TokenKind.AmpersandEquals) || Check(TokenKind.PipeEquals) ||
            Check(TokenKind.CaretEquals) || Check(TokenKind.ShiftLeftEquals) ||
            Check(TokenKind.ShiftRightEquals) || Check(TokenKind.StarStarEquals) ||
            Check(TokenKind.AmpersandAmpersandEquals) || Check(TokenKind.PipePipeEquals) ||
            Check(TokenKind.QuestionQuestionEquals))
        {
            var op = Advance();
            CheckAssignmentTarget(left);
            // The same literal parse also represents destructuring targets.
            if (op.Kind == TokenKind.Equals && left is ArrayLiteralExpressionSyntax or ObjectLiteralExpressionSyntax)
                DiscardBindingSeparatorDiagnostics(leftDiagnostics, left);
            var right = ParseAssignment();
            return new AssignmentExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }

        return left;
    }

    private ExpressionSyntax ParseTernary()
    {
        var cond = ParseNullishCoalescing();

        if (Check(TokenKind.Question))
        {
            Advance();
            var whenTrue = ParseExpression();
            Expect(TokenKind.Colon);
            var whenFalse = ParseExpression();
            return new ConditionalExpressionSyntax(cond, whenTrue, whenFalse,
                new SourceRange(cond.Range.Start, whenFalse.Range.End));
        }

        return cond;
    }

    private ExpressionSyntax ParseNullishCoalescing()
    {
        var left = ParseOr();
        while (Check(TokenKind.QuestionQuestion))
        {
            var op = Advance();
            var right = ParseOr();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private ExpressionSyntax ParseOr()
    {
        var left = ParseAnd();
        while (Check(TokenKind.PipePipe))
        {
            var op = Advance();
            var right = ParseAnd();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private ExpressionSyntax ParseAnd()
    {
        var left = ParseBitwiseOr();
        while (Check(TokenKind.AmpersandAmpersand))
        {
            var op = Advance();
            var right = ParseBitwiseOr();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private ExpressionSyntax ParseBitwiseOr()
    {
        var left = ParseBitwiseXor();
        while (Check(TokenKind.Pipe))
        {
            var op = Advance();
            var right = ParseBitwiseXor();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private ExpressionSyntax ParseBitwiseXor()
    {
        var left = ParseBitwiseAnd();
        while (Check(TokenKind.Caret))
        {
            var op = Advance();
            var right = ParseBitwiseAnd();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private ExpressionSyntax ParseBitwiseAnd()
    {
        var left = ParseEquality();
        while (Check(TokenKind.Ampersand))
        {
            var op = Advance();
            var right = ParseEquality();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private ExpressionSyntax ParseEquality()
    {
        var left = ParseComparison();
        while (Check(TokenKind.DoubleEquals) || Check(TokenKind.TripleEquals) ||
               Check(TokenKind.StrictNotEquals) || Check(TokenKind.NotEquals))
        {
            var op = Advance();
            var right = ParseComparison();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private ExpressionSyntax ParseComparison()
    {
        var left = ParseShift();
        while (Check(TokenKind.LessThan) || Check(TokenKind.GreaterThan) ||
               Check(TokenKind.LessOrEqual) || Check(TokenKind.GreaterOrEqual) ||
               Check(TokenKind.InKeyword) || Check(TokenKind.InstanceofKeyword) ||
               IsContextualInstanceof())
        {
            var op = Advance();
            if (op.Kind == TokenKind.Identifier)
                op = new Token(TokenKind.InstanceofKeyword, op.Text, op.Location);
            var right = ParseShift();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private bool IsContextualInstanceof() =>
        Peek() is { Kind: TokenKind.Identifier, Text: "instanceof", Location: var location } &&
        location.Source == Previous().Location.Source && location.Line == Previous().Location.Line;

    private ExpressionSyntax ParseShift()
    {
        var left = ParseAdditive();
        while (Check(TokenKind.ShiftLeft) || Check(TokenKind.ShiftRight) ||
               Check(TokenKind.ShiftRightUnsigned))
        {
            var op = Advance();
            var right = ParseAdditive();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private ExpressionSyntax ParseAdditive()
    {
        var left = ParseMultiplicative();
        while (Check(TokenKind.Plus) || Check(TokenKind.Minus))
        {
            var op = Advance();
            var right = ParseMultiplicative();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End))
            {
                // Untagged template concatenation manufactures Plus nodes elsewhere.
                IsOrdinarySourcePlus = op.Kind == TokenKind.Plus
            };
        }
        return left;
    }

    private ExpressionSyntax ParseMultiplicative()
    {
        var left = ParseExponent();
        while (Check(TokenKind.Star) || Check(TokenKind.Slash) || Check(TokenKind.Percent))
        {
            var op = Advance();
            var right = ParseExponent();
            left = new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private ExpressionSyntax ParseExponent()
    {
        var startsWithMinus = Check(TokenKind.Minus);
        var startsWithPlus = Check(TokenKind.Plus);
        var left = ParseUnary();
        if (Check(TokenKind.StarStar))
        {
            var op = Advance();
            if (startsWithMinus)
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    "Parentheses are required around a unary minus expression used as the base of exponentiation", op.Location));
            else if (startsWithPlus)
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    "Parentheses are required around a unary plus expression used as the base of exponentiation", op.Location));
            var right = ParseExponent(); // right-associative
            return new BinaryExpressionSyntax(left, op, right, new SourceRange(left.Range.Start, right.Range.End));
        }
        return left;
    }

    private ExpressionSyntax ParseUnary()
    {
        if (Check(TokenKind.Minus) || Check(TokenKind.Plus) ||
            Check(TokenKind.Bang) || Check(TokenKind.Tilde) ||
            Check(TokenKind.PlusPlus) || Check(TokenKind.MinusMinus))
        {
            var op = Advance();
            var operand = ParseUnary();
            if (op.Kind is TokenKind.PlusPlus or TokenKind.MinusMinus && OptionalChain.IsRoot(operand))
                ReportChainTarget(operand);
            return new UnaryExpressionSyntax(op, operand, true, new SourceRange(op.Location, operand.Range.End));
        }

        if (Check(TokenKind.Identifier) && Peek().Text == "typeof")
        {
            var typeofTok = Advance();
            var operand = ParseUnary();
            return new TypeofExpressionSyntax(operand, new SourceRange(typeofTok.Location, operand.Range.End));
        }

        if (Check(TokenKind.VoidKeyword))
        {
            var voidTok = Advance();
            var operand = ParseUnary();
            return new VoidExpressionSyntax(operand, new SourceRange(voidTok.Location, operand.Range.End));
        }

        if (Check(TokenKind.DeleteKeyword))
        {
            var deleteTok = Advance();
            var operand = ParseUnary();
            return new DeleteExpressionSyntax(operand, new SourceRange(deleteTok.Location, operand.Range.End));
        }

        if (Check(TokenKind.AwaitKeyword))
        {
            var awaitKw = Advance();
            var expr = ParseUnary();
            return new AwaitExpressionSyntax(expr, new SourceRange(awaitKw.Location, expr.Range.End));
        }

        if (Check(TokenKind.NewKeyword))
        {
            var newKw = Advance();
            int typeStart = _position;
            var typeAtom = Peek();
            var type = ParseType();
            if (Check(TokenKind.QuestionDot))
            {
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    "Invalid optional chain from new expression", Peek().Location));
                while (Check(TokenKind.QuestionDot) || Check(TokenKind.Dot))
                {
                    Advance();
                    ExpectMemberName();
                }
            }
            bool plainNamed = _position == typeStart + 1 && IsPlainIdentifier(typeAtom) &&
                type is NamedTypeSyntax { TypeArguments.Count: 0 } named && named.Name == typeAtom.Text;
            Expect(TokenKind.OpenParen);
            var args = ParseArguments();
            Expect(TokenKind.CloseParen);
            return ParsePostfixContinuation(
                new NewExpressionSyntax(type, args, new SourceRange(newKw.Location, Peek(-1).Location))
                {
                    HasPlainNamedAllocation = plainNamed
                });
        }

        return ParsePostfix();
    }

    private ExpressionSyntax ParsePostfix()
    {
        return ParsePostfixContinuation(ParsePrimary());
    }

    private ExpressionSyntax ParsePostfixContinuation(ExpressionSyntax expr)
    {
        bool optionalChain = false;
        while (true)
        {
            bool inChain = optionalChain;
            var typeArguments = TryParseCallTypeArguments();
            if (typeArguments != null)
            {
                Expect(TokenKind.OpenParen);
                var args = ParseArguments();
                Expect(TokenKind.CloseParen);
                expr = new CallExpressionSyntax(expr, typeArguments, args, new SourceRange(expr.Range.Start, Peek(-1).Location))
                {
                    HasExplicitCallTypeArgumentList = true
                };
                ((CallExpressionSyntax)expr).ContinuesChain = inChain;
            }
            else if (Check(TokenKind.OpenParen))
            {
                Advance();
                var args = ParseArguments();
                Expect(TokenKind.CloseParen);
                expr = new CallExpressionSyntax(expr, new List<TypeSyntax>(), args, new SourceRange(expr.Range.Start, Peek(-1).Location))
                {
                    HasPlainSuperCall = expr is SuperExpressionSyntax { WasParenthesized: false }
                };
                ((CallExpressionSyntax)expr).ContinuesChain = inChain;
            }
            else if (Check(TokenKind.Dot))
            {
                Advance();
                var member = Check(TokenKind.Hash)
                    ? ParseClassMemberName().Name
                    : Check(TokenKind.AsyncKeyword) ? Advance().Text : ExpectMemberName();
                expr = new MemberAccessExpressionSyntax(expr, member, false,
                    new SourceRange(expr.Range.Start, Peek(-1).Location));
                ((MemberAccessExpressionSyntax)expr).ContinuesChain = inChain;
            }
            else if (Check(TokenKind.QuestionDot))
            {
                optionalChain = true;
                Advance();
                if (Check(TokenKind.OpenParen))
                {
                    Advance();
                    var args = ParseArguments();
                    Expect(TokenKind.CloseParen);
                    expr = new CallExpressionSyntax(expr, new List<TypeSyntax>(), args,
                        new SourceRange(expr.Range.Start, Peek(-1).Location), isNullConditional: true);
                    ((CallExpressionSyntax)expr).ContinuesChain = inChain;
                }
                else if (Check(TokenKind.OpenBracket))
                {
                    Advance();
                    var index = ParseExpression();
                    Expect(TokenKind.CloseBracket);
                    expr = new IndexExpressionSyntax(expr, index,
                        new SourceRange(expr.Range.Start, Peek(-1).Location), isNullConditional: true);
                    ((IndexExpressionSyntax)expr).ContinuesChain = inChain;
                }
                else
                {
                    var member = ExpectMemberName();
                    expr = new MemberAccessExpressionSyntax(expr, member, true,
                        new SourceRange(expr.Range.Start, Peek(-1).Location));
                    ((MemberAccessExpressionSyntax)expr).ContinuesChain = inChain;
                }
            }
            else if (Check(TokenKind.TemplateLiteral))
            {
                var token = Advance();
                var template = GetTemplate(token);
                if (optionalChain)
                    Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                        "Tagged template cannot follow an ungrouped optional chain", token.Location));
                var range = new SourceRange(token.Location, template.End);
                var args = new List<ExpressionSyntax> { new TemplateObjectSyntax(template.Segments, range) };
                foreach (var tokens in template.Substitutions) args.Add(ParseTemplateSubstitution(tokens, tagged: true));
                expr = new TaggedTemplateSyntax(expr, args, new SourceRange(expr.Range.Start, template.End));
            }
            else if (Check(TokenKind.OpenBracket))
            {
                Advance();
                var index = ParseExpression();
                Expect(TokenKind.CloseBracket);
                expr = new IndexExpressionSyntax(expr, index,
                    new SourceRange(expr.Range.Start, Peek(-1).Location));
                ((IndexExpressionSyntax)expr).ContinuesChain = inChain;
            }
            else if ((Check(TokenKind.PlusPlus) || Check(TokenKind.MinusMinus))
                && Previous().Location.Line == Peek().Location.Line)
            {
                var op = Advance();
                if (optionalChain && OptionalChain.IsChainNode(expr) || OptionalChain.IsRoot(expr))
                    ReportChainTarget(expr);
                expr = new UnaryExpressionSyntax(op, expr, false,
                    new SourceRange(expr.Range.Start, Peek(-1).Location));
            }
            else if (Check(TokenKind.AsKeyword))
            {
                Advance();
                var castType = ParseType();
                expr = new AsExpressionSyntax(expr, castType,
                    new SourceRange(expr.Range.Start, Peek(-1).Location));
                optionalChain = false;
            }
            else if (Check(TokenKind.Identifier) && Peek().Text == "satisfies")
            {
                Advance();
                var targetType = ParseType();
                expr = new SatisfiesExpressionSyntax(expr, targetType,
                    new SourceRange(expr.Range.Start, Peek(-1).Location));
                optionalChain = false;
            }
            else if (Check(TokenKind.Bang)
                && (!_enforcePostfixBangLineBoundary || !Peek().HasPrecedingLineTerminator))
            {
                // Postfix non-null assertion `expr!`. A bare Bang can never
                // continue a binary expression (`!=`/`!==` lex as one token).
                Advance();
                expr = new NonNullAssertionSyntax(expr,
                    new SourceRange(expr.Range.Start, Peek(-1).Location));
                ((NonNullAssertionSyntax)expr).ContinuesChain = inChain;
            }
            else
            {
                break;
            }
        }

        if (optionalChain) OptionalChain.MarkRoot(expr);
        return expr;
    }

    private void ReportChainTarget(ExpressionSyntax target) =>
        Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
            "The left-hand side of an assignment cannot be an optional chain", target.Range.Start));

    // `l?.v = x`, `[l?.v] = xs`, `({ p: l?.v } = o)`: an optional chain is never a write target.
    private void CheckAssignmentTarget(ExpressionSyntax target)
    {
        switch (target)
        {
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements) CheckAssignmentTarget(element);
                break;
            case ObjectLiteralExpressionSyntax obj:
                foreach (var property in obj.Properties) CheckAssignmentTarget(property.Value);
                break;
            case AssignmentExpressionSyntax { OperatorToken.Kind: TokenKind.Equals } withDefault:
                CheckAssignmentTarget(withDefault.Target);
                break;
            case SpreadExpressionSyntax spread:
                CheckAssignmentTarget(spread.Expression);
                break;
            default:
                if (OptionalChain.IsRoot(target)) ReportChainTarget(target);
                break;
        }
    }

    private List<TypeSyntax>? TryParseCallTypeArguments()
    {
        if (!Check(TokenKind.LessThan))
            return null;

        int savedPosition = _position;
        int savedDiagnostics = Diagnostics.Count;
        var typeArguments = new List<TypeSyntax>();

        Advance();
        while (!CheckCloseAngle() && !IsAtEnd())
        {
            int loopStart = _position;
            typeArguments.Add(ParseType());
            if (Check(TokenKind.Comma)) Advance();
            if (_position == loopStart) Advance();
        }

        if (!CheckCloseAngle())
        {
            RestoreTentativeParse(savedPosition, savedDiagnostics);
            return null;
        }

        ConsumeCloseAngle();
        if (!Check(TokenKind.OpenParen))
        {
            RestoreTentativeParse(savedPosition, savedDiagnostics);
            return null;
        }

        return typeArguments;
    }

    private ExpressionSyntax ParsePrimary()
    {
        if (Check(TokenKind.AsyncKeyword))
        {
            var asyncArrow = TryParseAsyncArrowFunction();
            if (asyncArrow != null)
                return asyncArrow;
        }

        if (Check(TokenKind.IntegerLiteral) || Check(TokenKind.FloatLiteral) ||
            Check(TokenKind.StringLiteral) || Check(TokenKind.TrueLiteral) ||
            Check(TokenKind.FalseLiteral) || Check(TokenKind.NullLiteral))
        {
            var token = Advance();
            return new LiteralExpressionSyntax(token, new SourceRange(token.Location, Peek(-1).Location));
        }

        if (Check(TokenKind.TemplateLiteral))
        {
            return ParseTemplateLiteral(Advance());
        }

        if (Check(TokenKind.TemplateRegex))
        {
            var token = Advance();
            var opaque = (TemplateRegex)token.Value!;
            // The token spans the whole literal on one line: the range ends on its last character.
            var last = new SourceLocation(token.Location.Source, token.Location.Line,
                token.Location.Column + token.Text.Length - 1, token.Location.Offset + token.Text.Length - 1);
            return new RegexLiteralExpressionSyntax(opaque.Pattern, opaque.Flags,
                new SourceRange(token.Location, last));
        }

        if (Check(TokenKind.Slash) || Check(TokenKind.SlashEquals))
        {
            // Fallback only: the lexer already scans regex literals where one can start.
            var regex = TryParseRegexLiteral();
            if (regex != null)
                return regex;
        }

        if (Check(TokenKind.DotDotDot))
        {
            var spread = Advance();
            var expression = ParseAssignment();
            return new SpreadExpressionSyntax(expression,
                new SourceRange(spread.Location, expression.Range.End));
        }

        if (Check(TokenKind.ThisKeyword))
        {
            var token = Advance();
            return new ThisExpressionSyntax(new SourceRange(token.Location, Peek(-1).Location));
        }

        if (Check(TokenKind.SuperKeyword))
        {
            var token = Advance();
            return new SuperExpressionSyntax(new SourceRange(token.Location, Peek(-1).Location));
        }

        if (Check(TokenKind.FuncKeyword))
        {
            // Function expressions share the lambda semantic node. A supplied
            // name is parsed for source compatibility; closure-local recursion
            // is introduced by the binder when it lifts the expression.
            var functionKeyword = Advance();
            bool isGenerator = false;
            if (Check(TokenKind.Star))
            {
                Advance();
                isGenerator = true;
            }
            string? selfName = IsMemberNameToken(Peek().Kind) && Peek(1).Kind == TokenKind.OpenParen
                ? Advance().Text : null;
            var parameters = ParseParameterList();
            TypeSyntax? returnType = Check(TokenKind.Colon) ? ParseTypeAnnotation() : null;
            var body = ApplyParameterPatterns(parameters, ParseBlock());
            return new LambdaExpressionSyntax(parameters, returnType, body, false,
                new SourceRange(functionKeyword.Location, body.Range.End), isGenerator)
                { IsOrdinaryFunction = true, OrdinarySelfName = selfName };
        }

        if (Check(TokenKind.ClassKeyword))
        {
            return ParseClassExpression();
        }

        if (Check(TokenKind.Identifier))
        {
            // Single-parameter arrow shorthand: x => body
            if (Peek(1).Kind == TokenKind.FatArrow)
            {
                var paramToken = Advance();
                Advance(); // =>
                var lambdaParams = new List<ParameterSyntax>
                {
                    new(paramToken.Text, AnyType(paramToken.Location), null,
                        new SourceRange(paramToken.Location, paramToken.Location),
                        typeWasInferred: true)
                };
                var lambdaBody = ParseArrowBody();
                return new LambdaExpressionSyntax(lambdaParams, null, lambdaBody, false,
                    new SourceRange(paramToken.Location, lambdaBody.Range.End));
            }

            var name = ExpectIdentifier();
            return new IdentifierExpressionSyntax(name, new SourceRange(Peek(-1).Location, Peek(-1).Location));
        }

        if (Check(TokenKind.OpenParen))
        {
            var arrow = TryParseArrowFunction();
            if (arrow != null)
                return arrow;

            Advance();
            var expr = ParseCommaExpression();
            Expect(TokenKind.CloseParen);
            if (expr is SuperExpressionSyntax super)
                super.WasParenthesized = true;
            else if (expr is CallExpressionSyntax call)
                call.WasParenthesized = true;
            return expr;
        }

        // Generic arrow: `<T>(arr: T[]) => …`. `<` can never start any other
        // primary expression, so this probe is unambiguous.
        if (Check(TokenKind.LessThan))
        {
            var genericArrow = TryParseGenericArrowFunction();
            if (genericArrow != null)
                return genericArrow;
        }

        if (Check(TokenKind.OpenBracket))
        {
            return ParseArrayLiteral();
        }

        if (Check(TokenKind.OpenBrace))
        {
            return ParseObjectLiteral();
        }

        // Keyword-shaped names (`number`, `type`, …) used as plain identifiers.
        if (IsMemberNameToken(Peek().Kind))
        {
            var keywordTok = Advance();
            return new IdentifierExpressionSyntax(keywordTok.Text,
                new SourceRange(keywordTok.Location, keywordTok.Location));
        }

        var errorToken = Advance();
        Diagnostics.Add(new Diagnostic(
            DiagnosticSeverity.Error,
            $"Unexpected token: {errorToken.Kind} '{errorToken.Text}'",
            errorToken.Location));
        return new LiteralExpressionSyntax(errorToken, new SourceRange(errorToken.Location, errorToken.Location));
    }

    private ExpressionSyntax ParseArrayLiteral()
    {
        var openBracket = Advance();
        var elements = new List<ExpressionSyntax>();
        bool previousNeedsSeparator = false;

        while (!Check(TokenKind.CloseBracket) && !IsAtEnd())
        {
            int loopStart = _position;
            var firstToken = Peek();
            int elementDiagnostics = Diagnostics.Count;
            if (Check(TokenKind.Comma))
            {
                // Elision (`[, b]`, `[a, , c]`): a hole. Only valid in a pattern; the binder rejects it elsewhere.
                var hole = Advance();
                elements.Add(new OmittedExpressionSyntax(new SourceRange(hole.Location, hole.Location)));
                // Plain array literals keep rejecting holes with the historical message; a binding or
                // assignment pattern discards it (DiscardBindingSeparatorDiagnostics), the binder rejects the rest.
                var holeDiagnostic = new Diagnostic(DiagnosticSeverity.Error,
                    $"Unexpected token: {hole.Kind} '{hole.Text}'", hole.Location);
                Diagnostics.Add(holeDiagnostic);
                (_arraySeparatorDiagnostics ??= new HashSet<Diagnostic>(ReferenceEqualityComparer.Instance)).Add(holeDiagnostic);
                previousNeedsSeparator = false;
                continue;
            }
            if (Check(TokenKind.DotDotDot))
            {
                var spread = Advance();
                var expression = ParseAssignment();
                elements.Add(new SpreadExpressionSyntax(expression,
                    new SourceRange(spread.Location, expression.Range.End)));
            }
            else
            {
                elements.Add(ParseExpression());
            }

            bool cleanElement = _diagnoseLiteralSeparators && _position > loopStart &&
                !HasNonSeparatorDiagnostics(elementDiagnostics);
            if (previousNeedsSeparator && cleanElement)
            {
                var diagnostic = new Diagnostic(DiagnosticSeverity.Error,
                    $"Expected Comma, got {firstToken.Kind} '{firstToken.Text}'", firstToken.Location);
                Diagnostics.Add(diagnostic);
                (_arraySeparatorDiagnostics ??= new HashSet<Diagnostic>(ReferenceEqualityComparer.Instance)).Add(diagnostic);
            }

            bool hasSeparator = Check(TokenKind.Comma);
            if (hasSeparator) Advance();
            previousNeedsSeparator = cleanElement && !hasSeparator;
            if (_position == loopStart) Advance();
        }

        Expect(TokenKind.CloseBracket);
        return new ArrayLiteralExpressionSyntax(elements,
            new SourceRange(openBracket.Location, Peek(-1).Location));
    }

    private ClassExpressionSyntax ParseClassExpression()
    {
        var classKw = Advance();
        string? name = null;
        if (Check(TokenKind.Identifier))
            name = ExpectIdentifier();

        var genericParams = ParseGenericParameters();
        TypeSyntax? baseType = null;
        if (Check(TokenKind.ExtendsKeyword))
        {
            Advance();
            baseType = ParseType();
        }
        else if (Check(TokenKind.Colon))
        {
            Advance();
            baseType = ParseType();
        }

        var implemented = new List<TypeSyntax>();
        if (Check(TokenKind.Identifier) && Peek().Text == "implements")
        {
            Advance();
            implemented.Add(ParseType());
            while (Check(TokenKind.Comma))
            {
                Advance();
                implemented.Add(ParseType());
            }
        }

        var members = ParseClassBody();
        var expression = new ClassExpressionSyntax(name, members,
            new SourceRange(classKw.Location, Peek(-1).Location))
        {
            BaseType = baseType
        };
        expression.GenericParameters.AddRange(genericParams);
        expression.ImplementedInterfaces.AddRange(implemented);
        return expression;
    }

    private RegexLiteralExpressionSyntax? TryParseRegexLiteral()
    {
        var slash = Advance();
        var pattern = new System.Text.StringBuilder();
        if (slash.Kind == TokenKind.SlashEquals) pattern.Append('='); // `/=` opens a pattern starting with `=`
        int classDepth = 0;
        bool oddBackslashes = false;
        Token? previousBackslash = null;

        while (!IsAtEnd())
        {
            var token = Advance();
            pattern.Append(' ', token.LeadingPlainSpaces);
            // These particular lexer tokens have a raw one-character spelling.
            // A cooked token or discarded trivia cannot extend an escape run.
            bool adjacent = previousBackslash is not null
                && string.Equals(previousBackslash.Location.Source, token.Location.Source, StringComparison.Ordinal)
                && previousBackslash.Location.Offset + 1 == token.Location.Offset;
            bool escaped = adjacent && oddBackslashes;
            bool backslash = token.Kind == TokenKind.Error && token.Text == "\\";
            previousBackslash = backslash ? token : null;
            oddBackslashes = backslash && !escaped;
            if (!escaped && token.Kind == TokenKind.OpenBracket) classDepth++;
            else if (!escaped && token.Kind == TokenKind.CloseBracket && classDepth > 0) classDepth--;
            else if (!escaped && token.Kind == TokenKind.Slash && classDepth == 0)
            {
                var flags = "";
                if (Check(TokenKind.Identifier))
                    flags = Advance().Text;
                return new RegexLiteralExpressionSyntax(pattern.ToString(), flags,
                    new SourceRange(slash.Location, Peek(-1).Location));
            }

            pattern.Append(token.Text);
        }

        Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
            "Unterminated regular expression literal", slash.Location));
        return null;
    }

    // Attempts `(params) [: ReturnType] => body`. Restores position and drops
    // any speculative diagnostics when the parenthesized run is not an arrow.
    private ExpressionSyntax? TryParseArrowFunction()
        => TryParseArrowFunction(isAsync: false);

    private ExpressionSyntax? TryParseArrowFunction(bool isAsync)
    {
        int savedPosition = _position;
        int savedDiagnostics = Diagnostics.Count;

        var open = Advance(); // (
        var parameters = new List<ParameterSyntax>();
        bool wellFormed = true;

        while (!Check(TokenKind.CloseParen) && !IsAtEnd())
        {
            ExpressionSyntax? bindingPattern = null;
            Token nameToken;
            string parameterName;
            if ((Check(TokenKind.OpenBracket) || Check(TokenKind.OpenBrace)) && ParenListEndsInArrowOrReturnType(savedPosition))
            {
                // `([k, v]) => ...`: synthetic parameter plus a destructuring
                // declaration at the top of the body.
                var patternStart = Peek();
                bindingPattern = ParseBindingPatternSyntax();
                nameToken = patternStart;
                parameterName = SyntheticPatternName("$pat", bindingPattern);
            }
            else
            {
                if (!IsMemberNameToken(Peek().Kind))
                {
                    wellFormed = false;
                    break;
                }
                nameToken = Advance();
                parameterName = nameToken.Text;
            }
            // Only an explicitly annotated optional parameter belongs to this tentative path.
            bool isOptional = Check(TokenKind.Question) && Peek(1).Kind == TokenKind.Colon;
            if (isOptional)
                Advance();

            bool typeWasInferred = !Check(TokenKind.Colon);
            TypeSyntax paramType = !typeWasInferred
                ? ParseTypeAnnotation()
                : AnyType(nameToken.Location);
            if (isOptional && paramType is not NullableTypeSyntax)
                paramType = new NullableTypeSyntax(paramType, paramType.Range);

            ExpressionSyntax? defaultVal = null;
            if (Check(TokenKind.Equals))
            {
                Advance();
                defaultVal = ParseExpression();
            }
            var arrowParameter = new ParameterSyntax(parameterName, paramType, defaultVal,
                new SourceRange(nameToken.Location, Peek(-1).Location),
                typeWasInferred);
            parameters.Add(arrowParameter);
            if (bindingPattern != null)
                _parameterPatterns[arrowParameter] = bindingPattern;
            if (Check(TokenKind.Comma))
            {
                Advance();
                continue;
            }
            break;
        }

        if (wellFormed && Check(TokenKind.CloseParen))
        {
            Advance();
            TypeSyntax? returnType = null;
            if (Check(TokenKind.Colon))
                returnType = ParseTypeAnnotation();

            if (Check(TokenKind.FatArrow))
            {
                Advance();
                var body = ApplyParameterPatterns(parameters, ParseArrowBody());
                return new LambdaExpressionSyntax(parameters, returnType, body, isAsync,
                    new SourceRange(open.Location, body.Range.End));
            }
        }

        RestoreTentativeParse(savedPosition, savedDiagnostics);
        return null;
    }

    private ExpressionSyntax? TryParseAsyncArrowFunction()
    {
        int savedPosition = _position;
        int savedDiagnostics = Diagnostics.Count;
        var asyncToken = Advance();

        if (Check(TokenKind.Identifier) && Peek(1).Kind == TokenKind.FatArrow)
        {
            var paramToken = Advance();
            Advance(); // =>
            var lambdaParams = new List<ParameterSyntax>
            {
                new(paramToken.Text, AnyType(paramToken.Location), null,
                    new SourceRange(paramToken.Location, paramToken.Location),
                    typeWasInferred: true)
            };
            var lambdaBody = ParseArrowBody();
            return new LambdaExpressionSyntax(lambdaParams, null, lambdaBody, true,
                new SourceRange(asyncToken.Location, lambdaBody.Range.End));
        }

        if (Check(TokenKind.OpenParen))
        {
            var arrow = TryParseArrowFunction(isAsync: true);
            if (arrow != null)
                return arrow;
        }

        if (Check(TokenKind.LessThan))
        {
            var genericArrow = TryParseGenericArrowFunction(isAsync: true);
            if (genericArrow != null)
                return genericArrow;
        }

        RestoreTentativeParse(savedPosition, savedDiagnostics);
        return null;
    }

    // Splits a template literal into text/`${expr}` segments and lowers it to
    // a string concatenation chain. Placeholder expressions are lexed and
    // parsed with the real pipeline, so any expression form works inside.
    private void ValidatePlainTemplate(TemplateToken template)
    {
        foreach (var segment in template.Segments)
            if (segment.Cooked is null)
                Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                    "Invalid escape in untagged template literal", segment.Range.Start));
    }

    private static TemplateToken GetTemplate(Token token) => token.Template ??
        new TemplateToken([new TemplateSegment(token.Text, token.Value as string ?? token.Text,
            new SourceRange(token.Location, token.Location))], [], token.Location);

    private ExpressionSyntax ParseTemplateSubstitution(System.Collections.Immutable.ImmutableArray<Token> tokens, bool tagged)
    {
        // The older ordinary interpolation path never diagnosed literal
        // separator recovery. Preserve that contract while using real locations.
        var parser = new Parser(tokens.ToList(), diagnoseLiteralSeparators: tagged,
            enforcePostfixBangLineBoundary: true);
        var expression = parser.ParseExpression();
        if (!parser.IsAtEnd())
            parser.Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                "Unexpected tokens in template substitution", parser.Peek().Location));
        Diagnostics.AddRange(parser.Diagnostics);
        return expression;
    }

    private ExpressionSyntax ParseTemplateLiteral(Token token)
    {
        var template = GetTemplate(token);
        ValidatePlainTemplate(template);
        var range = new SourceRange(token.Location, template.End);
        ExpressionSyntax? result = null;
        void Append(ExpressionSyntax part) => result = result is null ? part :
            new BinaryExpressionSyntax(result, new Token(TokenKind.Plus, "+", token.Location), part, range);

        for (int i = 0; i < template.Segments.Length; i++)
        {
            var segment = template.Segments[i];
            if (segment.Cooked is { Length: > 0 } text)
                Append(TextPart(text, segment.Range));
            if (i < template.Substitutions.Length)
                Append(new TemplatePartSyntax(ParseTemplateSubstitution(template.Substitutions[i], tagged: false), range));
        }

        if (result is TemplatePartSyntax standalone)
            standalone.IsStandalone = true;
        return result ?? TextPart("", range);

        static ExpressionSyntax TextPart(string text, SourceRange range) =>
            new LiteralExpressionSyntax(new Token(TokenKind.StringLiteral, text, range.Start, text) { IsTemplateText = true }, range);
    }

    private ExpressionSyntax? TryParseGenericArrowFunction()
        => TryParseGenericArrowFunction(isAsync: false);

    private ExpressionSyntax? TryParseGenericArrowFunction(bool isAsync)
    {
        int savedPosition = _position;
        int savedDiagnostics = Diagnostics.Count;

        var generics = ParseGenericParameters();
        if (generics.Count > 0 && Check(TokenKind.OpenParen))
        {
            var arrow = TryParseArrowFunction(isAsync);
            if (arrow is LambdaExpressionSyntax lambda)
            {
                lambda.GenericParameters.AddRange(generics);
                return lambda;
            }
        }

        RestoreTentativeParse(savedPosition, savedDiagnostics);
        return null;
    }

    private SyntaxNode ParseArrowBody()
    {
        if (Check(TokenKind.OpenBrace))
            return ParseBlock();
        var expr = ParseExpression();
        return new ReturnStatementSyntax(expr, expr.Range);
    }

    private ObjectLiteralExpressionSyntax ParseObjectLiteral()
    {
        var openBrace = Advance();
        var properties = new List<ObjectPropertySyntax>();
        bool previousNeedsSeparator = false;

        while (!Check(TokenKind.CloseBrace) && !IsAtEnd())
        {
            int loopStart = _position;
            if (Check(TokenKind.DotDotDot))
            {
                var spread = Advance();
                var spreadValue = ParseExpression();
                properties.Add(new ObjectSpreadPropertySyntax(spreadValue, new SourceRange(spread.Location, Peek(-1).Location)));
                previousNeedsSeparator = false;
                if (Check(TokenKind.Comma)) Advance();
                if (_position == loopStart) Advance();
                continue;
            }

            if (IsObjectMethodShorthandStart())
            {
                ParseObjectMethodShorthand(properties);
                previousNeedsSeparator = false;
                if (Check(TokenKind.Comma)) Advance();
                if (_position == loopStart) Advance();
                continue;
            }

            if (Check(TokenKind.OpenBracket))
            {
                var computedKeyStart = Advance().Location;
                var keyExpression = ParseExpression();
                Expect(TokenKind.CloseBracket);
                Expect(TokenKind.Colon);
                var computedValue = ParseExpression();
                properties.Add(new ComputedObjectPropertySyntax(keyExpression, computedValue,
                    new SourceRange(computedKeyStart, computedValue.Range.End)));
                previousNeedsSeparator = false;
                if (Check(TokenKind.Comma)) Advance();
                if (_position == loopStart) Advance();
                continue;
            }

            var keyToken = Peek();
            var keyStart = keyToken.Location;
            int propertyDiagnostics = Diagnostics.Count;
            var key = ExpectObjectPropertyName();
            bool consumedName = _position > loopStart;
            ExpressionSyntax value;
            bool hasColon = Check(TokenKind.Colon);
            bool textualDataProperty = consumedName && (hasColon
                ? IsMemberNameToken(keyToken.Kind) && string.Equals(keyToken.Text, key, StringComparison.Ordinal) ||
                    keyToken.Kind == TokenKind.StringLiteral && keyToken.Value is string text &&
                    string.Equals(text, key, StringComparison.Ordinal)
                : IsObjectShorthandIdentifier(keyToken.Kind) &&
                    string.Equals(keyToken.Text, key, StringComparison.Ordinal));
            if (hasColon)
            {
                Advance();
                value = ParseExpression();
            }
            else
            {
                value = new IdentifierExpressionSyntax(key, new SourceRange(keyStart, Peek(-1).Location));
                if (consumedName && Check(TokenKind.Equals) && IsObjectShorthandIdentifier(keyToken.Kind))
                {
                    // RT-39: `{ a = 5 }` is only valid as a destructuring pattern. It is parsed as the
                    // same `a = 5` assignment shape that `{ a: x = 5 }` has. When the literal is not
                    // later reinterpreted as a pattern, the diagnostic below stays (it shares the
                    // owner map of the separator diagnostics, which pattern parsing discards).
                    var equals = Advance();
                    var initializer = ParseAssignment();
                    value = new AssignmentExpressionSyntax(value, equals, initializer,
                        new SourceRange(keyStart, initializer.Range.End));
                    textualDataProperty = false;
                    var shorthandDiagnostic = new Diagnostic(DiagnosticSeverity.Error,
                        "Invalid shorthand property initializer: `{ a = value }` is only valid in a destructuring pattern",
                        equals.Location);
                    Diagnostics.Add(shorthandDiagnostic);
                    (_objectSeparatorOwners ??= new Dictionary<Diagnostic, int>(ReferenceEqualityComparer.Instance))
                        .Add(shorthandDiagnostic, openBrace.Location.Offset);
                }
            }
            var propRange = new SourceRange(Peek(-1).Location, Peek().Location);
            properties.Add(new ObjectPropertySyntax(key, value, propRange)
            {
                // Preserve historical recovery, but never certify a field without a real delimiter.
                IsTextualDataProperty = textualDataProperty && Peek().Kind is TokenKind.Comma or TokenKind.CloseBrace,
            });

            bool cleanProperty = _diagnoseLiteralSeparators && keyToken.Kind == TokenKind.Identifier &&
                hasColon && _position > loopStart && !HasNonSeparatorDiagnostics(propertyDiagnostics);
            if (previousNeedsSeparator && cleanProperty)
            {
                var diagnostic = new Diagnostic(DiagnosticSeverity.Error,
                    $"Expected Comma, got {keyToken.Kind} '{keyToken.Text}'", keyStart);
                Diagnostics.Add(diagnostic);
                (_objectSeparatorOwners ??= new Dictionary<Diagnostic, int>(ReferenceEqualityComparer.Instance))
                    .Add(diagnostic, openBrace.Location.Offset);
            }

            bool hasComma = Check(TokenKind.Comma);
            previousNeedsSeparator = cleanProperty && !hasComma;
            if (hasComma) Advance();
            if (_position == loopStart) Advance();
        }

        var closeBrace = Expect(TokenKind.CloseBrace);
        return new ObjectLiteralExpressionSyntax(properties,
            new SourceRange(openBrace.Location, closeBrace.Location));
    }

    private static bool IsObjectMethodNameToken(TokenKind kind) =>
        IsMemberNameToken(kind) || kind is TokenKind.AsyncKeyword or TokenKind.StringLiteral or
            TokenKind.IntegerLiteral or TokenKind.FloatLiteral;

    // Lookahead for `name(`, `name<`, `async name(`, `*name(`, `get|set name(`, `[expr](`.
    // `get`/`set`/`async` are modifiers only when a property name follows them; otherwise
    // they are ordinary names (`{ get: 1 }`, `{ get() {} }`, `{ async }`).
    private bool IsObjectMethodShorthandStart()
    {
        int p = 0;
        var first = Peek(0).Kind;
        if (first is TokenKind.GetKeyword or TokenKind.SetKeyword or TokenKind.AsyncKeyword)
        {
            var next = Peek(1).Kind;
            if (IsObjectMethodNameToken(next) || next == TokenKind.OpenBracket ||
                (first == TokenKind.AsyncKeyword && next == TokenKind.Star))
                p = 1;
        }
        if (Peek(p).Kind == TokenKind.Star)
            p++;
        if (Peek(p).Kind == TokenKind.OpenBracket)
        {
            int depth = 0;
            while (true)
            {
                var kind = Peek(p).Kind;
                if (kind == TokenKind.EOF) return false;
                if (kind == TokenKind.OpenBracket) depth++;
                else if (kind == TokenKind.CloseBracket && --depth == 0) { p++; break; }
                p++;
            }
        }
        else if (IsObjectMethodNameToken(Peek(p).Kind))
            p++;
        else
            return false;
        return Peek(p).Kind is TokenKind.OpenParen or TokenKind.LessThan;
    }

    // `name(params): T { body }` is the function expression `name: function(params): T { body }`
    // (own `this`, no self-name binding). Accessors and generator methods are diagnosed once.
    private void ParseObjectMethodShorthand(List<ObjectPropertySyntax> properties)
    {
        var start = Peek().Location;
        bool isAsync = false, isGenerator = false, isAccessor = false;
        var first = Peek().Kind;
        if (first is TokenKind.GetKeyword or TokenKind.SetKeyword or TokenKind.AsyncKeyword)
        {
            var next = Peek(1).Kind;
            if (IsObjectMethodNameToken(next) || next == TokenKind.OpenBracket ||
                (first == TokenKind.AsyncKeyword && next == TokenKind.Star))
            {
                Advance();
                isAsync = first == TokenKind.AsyncKeyword;
                isAccessor = !isAsync;
            }
        }
        if (Check(TokenKind.Star))
        {
            Advance();
            isGenerator = true;
        }

        ExpressionSyntax? computedKey = null;
        string key = string.Empty;
        if (Check(TokenKind.OpenBracket))
        {
            Advance();
            computedKey = ParseExpression();
            Expect(TokenKind.CloseBracket);
        }
        else if (Check(TokenKind.AsyncKeyword))
            key = Advance().Text;
        else
            key = ExpectObjectPropertyName();

        var genericParams = ParseGenericParameters();
        var parameters = ParseParameterList();
        TypeSyntax? returnType = Check(TokenKind.Colon) ? ParseTypeAnnotation() : null;
        var body = ApplyParameterPatterns(parameters, ParseBlock());
        var range = new SourceRange(start, body.Range.End);

        if (isAccessor)
        {
            Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                "Accessors ('get'/'set') in object literals are not supported", start));
            return;
        }
        if (isGenerator)
        {
            Diagnostics.Add(new Diagnostic(DiagnosticSeverity.Error,
                "Generator methods in object literals are not supported", start));
            return;
        }

        var lambda = new LambdaExpressionSyntax(parameters, returnType, body, isAsync, range)
        {
            IsOrdinaryFunction = true,
            IsMethodShorthand = true,
        };
        lambda.GenericParameters.AddRange(genericParams);
        properties.Add(computedKey != null
            ? new ComputedObjectPropertySyntax(computedKey, lambda, range)
            : new ObjectPropertySyntax(key, lambda, range));
    }

    private List<ExpressionSyntax> ParseArguments()
    {
        var args = new List<ExpressionSyntax>();
        if (Check(TokenKind.CloseParen)) return args;

        while (!IsAtEnd())
        {
            if (Check(TokenKind.DotDotDot))
            {
                var spread = Advance();
                var expression = ParseAssignment();
                args.Add(new SpreadExpressionSyntax(expression,
                    new SourceRange(spread.Location, expression.Range.End)));
            }
            else
            {
                args.Add(ParseExpression());
            }
            if (!Check(TokenKind.Comma)) break;
            Advance();
            if (Check(TokenKind.CloseParen)) break;
        }
        return args;
    }

    // Helpers
    private bool Check(TokenKind kind) => _position < _tokens.Count && Peek().Kind == kind;

    private Token Peek(int offset = 0)
    {
        int idx = _position + offset;
        return idx >= 0 && idx < _tokens.Count ? _tokens[idx] : new Token(TokenKind.EOF, "", new SourceLocation("", 0, 0, 0));
    }

    private Token Advance()
    {
        var token = Peek();
        if (_position < _tokens.Count) _position++;
        return token;
    }

    // RT-36: a closing `>>`, `>>>`, `>=` or `>>=` is split in place when it ends type arguments (the lexer is context free).
    // Invariant: only RestoreTentativeParse rewinds _position, so it is also the only place that has to undo splits.
    private readonly List<(int Index, Token Original)> _angleSplits = new();

    private static bool IsCloseAngleStart(TokenKind k) => k is TokenKind.GreaterThan or TokenKind.ShiftRight
        or TokenKind.ShiftRightUnsigned or TokenKind.GreaterOrEqual or TokenKind.ShiftRightEquals;

    private bool CheckCloseAngle() => _position < _tokens.Count && IsCloseAngleStart(Peek().Kind);

    private void ConsumeCloseAngle()
    {
        var t = Peek();
        if (t.Kind == TokenKind.GreaterThan) { Advance(); return; }
        _angleSplits.Add((_position, t));
        var rest = t.Text.Substring(1);
        var kind = rest switch { ">" => TokenKind.GreaterThan, ">>" => TokenKind.ShiftRight, "=" => TokenKind.Equals, ">=" => TokenKind.GreaterOrEqual, _ => TokenKind.Error };
        var loc = new SourceLocation(t.Location.Source, t.Location.Line, t.Location.Column + 1, t.Location.Offset + 1);
        _tokens[_position] = new Token(kind, rest, loc);
    }

    private Token ExpectCloseAngle()
    {
        if (!CheckCloseAngle()) return Expect(TokenKind.GreaterThan);
        var t = Peek();
        ConsumeCloseAngle();
        return t;
    }

    private void RestoreTentativeParse(int position, int diagnosticCount)
    {
        for (int i = _angleSplits.Count - 1; i >= 0 && _angleSplits[i].Index >= position; i--)
        {
            _tokens[_angleSplits[i].Index] = _angleSplits[i].Original;
            _angleSplits.RemoveAt(i);
        }
        _position = position;
        if (Diagnostics.Count > diagnosticCount)
        {
            if (_arraySeparatorDiagnostics is { Count: > 0 } || _objectSeparatorOwners is { Count: > 0 })
            {
                for (int i = diagnosticCount; i < Diagnostics.Count; i++)
                {
                    _arraySeparatorDiagnostics?.Remove(Diagnostics[i]);
                    _objectSeparatorOwners?.Remove(Diagnostics[i]);
                }
            }
            Diagnostics.RemoveRange(diagnosticCount, Diagnostics.Count - diagnosticCount);
        }
    }

    private bool HasNonSeparatorDiagnostics(int start)
    {
        for (int i = start; i < Diagnostics.Count; i++)
        {
            var diagnostic = Diagnostics[i];
            if (_arraySeparatorDiagnostics?.Contains(diagnostic) != true &&
                _objectSeparatorOwners?.ContainsKey(diagnostic) != true)
                return true;
        }
        return false;
    }

    private void DiscardBindingSeparatorDiagnostics(int start, ExpressionSyntax pattern)
    {
        var arrayMarkers = _arraySeparatorDiagnostics;
        var objectOwners = _objectSeparatorOwners;
        if (arrayMarkers is not { Count: > 0 } && objectOwners is not { Count: > 0 })
            return;

        HashSet<int>? targetObjects = null;
        bool collectedTargets = false;
        // Preserve the old array rule across the entire suffix. Object markers
        // belong to a specific literal; computed keys and default values stay ordinary.
        int write = start;
        for (int read = start; read < Diagnostics.Count; read++)
        {
            var diagnostic = Diagnostics[read];
            if (arrayMarkers?.Remove(diagnostic) == true)
                continue;
            if (objectOwners != null && objectOwners.TryGetValue(diagnostic, out int owner))
            {
                if (!collectedTargets)
                {
                    CollectBindingObjectOffsets(pattern, ref targetObjects);
                    collectedTargets = true;
                }
                if (targetObjects?.Contains(owner) == true)
                {
                    objectOwners.Remove(diagnostic);
                    continue;
                }
            }

            if (write != read)
                Diagnostics[write] = diagnostic;
            write++;
        }
        if (write < Diagnostics.Count)
            Diagnostics.RemoveRange(write, Diagnostics.Count - write);
    }

    private static void CollectBindingObjectOffsets(ExpressionSyntax target, ref HashSet<int>? offsets)
    {
        switch (target)
        {
            case ObjectLiteralExpressionSyntax obj:
                (offsets ??= new HashSet<int>()).Add(obj.Range.Start.Offset);
                foreach (var property in obj.Properties)
                    CollectBindingObjectOffsets(property.Value, ref offsets);
                break;
            case ArrayLiteralExpressionSyntax array:
                foreach (var element in array.Elements)
                    CollectBindingObjectOffsets(element, ref offsets);
                break;
            case SpreadExpressionSyntax spread:
                CollectBindingObjectOffsets(spread.Expression, ref offsets);
                break;
            case AssignmentExpressionSyntax assignment when assignment.OperatorToken.Kind == TokenKind.Equals:
                CollectBindingObjectOffsets(assignment.Target, ref offsets);
                break;
        }
    }

    private bool IsAtEnd() => _position >= _tokens.Count || Peek().Kind == TokenKind.EOF;

    private Token Previous() => _position > 0 ? _tokens[_position - 1] : _tokens[0];

    private string ExpectIdentifier()
    {
        if (!Check(TokenKind.Identifier))
        {
            Diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                $"Expected identifier, got {Peek().Kind}",
                Peek().Location));
            return Peek().Text;
        }
        return Advance().Text;
    }

    private string ExpectImportExportName()
    {
        if (!IsMemberNameToken(Peek().Kind) && Peek().Kind != TokenKind.DefaultKeyword)
        {
            Diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                $"Expected import/export name, got {Peek().Kind}",
                Peek().Location));
            return Peek().Text;
        }
        return Advance().Text;
    }

    // Member positions (object keys, `.name`, class/interface members) accept
    // keyword-shaped names like `number` or `type` the way TypeScript does.
    private static bool IsMemberNameToken(TokenKind kind) =>
        kind == TokenKind.Identifier || IsTypeKeyword(kind) ||
        kind is TokenKind.TypeKeyword or TokenKind.FromKeyword or TokenKind.AsKeyword or
        TokenKind.OfKeyword or TokenKind.MatchKeyword or TokenKind.DeleteKeyword or
        TokenKind.ReturnKeyword or TokenKind.ThrowKeyword or TokenKind.YieldKeyword or
        TokenKind.GetKeyword or TokenKind.SetKeyword or TokenKind.AbstractKeyword;

    // Contextual names accepted as bindings are also shorthand identifiers.
    // Member positions additionally allow reserved names only as explicit keys.
    private static bool IsObjectShorthandIdentifier(TokenKind kind) =>
        IsMemberNameToken(kind) && kind is not (TokenKind.VoidKeyword or TokenKind.DeleteKeyword or
            TokenKind.ReturnKeyword or TokenKind.ThrowKeyword or TokenKind.YieldKeyword);

    private string ExpectMemberName()
    {
        if (!IsMemberNameToken(Peek().Kind))
        {
            Diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                $"Expected identifier, got {Peek().Kind}",
                Peek().Location));
            return Peek().Text;
        }
        return Advance().Text;
    }

    private string ExpectObjectPropertyName()
    {
        if (Check(TokenKind.StringLiteral) || Check(TokenKind.IntegerLiteral) || Check(TokenKind.FloatLiteral))
        {
            var token = Advance();
            return token.Value switch
            {
                double number => NumberFormatting.ToJsString(number),
                IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.InvariantCulture),
                var other => other?.ToString() ?? token.Text,
            };
        }
        if (Check(TokenKind.AsyncKeyword))
            return Advance().Text;
        return ExpectMemberName();
    }

    private Token Expect(TokenKind kind)
    {
        if (!Check(kind))
        {
            Diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                $"Expected {kind}, got {Peek().Kind} '{Peek().Text}'",
                Peek().Location));
            return Peek();
        }
        return Advance();
    }

    private string ExpectStringLiteral()
    {
        if (!Check(TokenKind.StringLiteral))
        {
            Diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Error,
                $"Expected string literal, got {Peek().Kind}",
                Peek().Location));
            return "";
        }
        return (string)(Advance().Value ?? "");
    }
}
