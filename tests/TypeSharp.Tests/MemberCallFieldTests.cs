using TypeSharp.Hosting;
using TypeSharp.Hosting.Compilation;
using TypeSharp.Runtime.Generations;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Interpreter;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: a field that redeclares an inherited method, which TypeScript accepts, wins over it on its
// objects also in a typed call. Every expected value is the output of Node.
public sealed class MemberCallFieldTests
{
    private const string Base = """
        class B { tag: string = "t"; m(): string { return "B"; } via(): string { return this.m(); } }
        """;

    private const string Use = """

        export function run(): string { const d = new D(); const b: B = d; const a: any = d; const f = b.m;
          return d.m() + b.m() + d.via() + a.m() + f() + (b.m?.() ?? "-"); }
        """;

    public static TheoryData<string, string, string> Programs => new()
    {
        { "arrow", Base + "\nclass D extends B { m = (): string => \"D\"; }" + Use, "DDDDDD" },
        { "arrow_over_this", Base + "\nclass D extends B { m = (): string => this.tag; }" + Use, "tttttt" },
        { "assigned_in_the_constructor",
            Base + "\nclass D extends B { m!: () => string; constructor() { super(); this.m = () => \"D\"; } }" + Use, "DDDDDD" },
        { "declared_and_assigned",
            Base + "\nclass D extends B { declare m: () => string; constructor() { super(); this.m = () => \"D\"; } }" + Use, "DDDDDD" },
        { "never_assigned", Base + "\nclass D extends B { m!: () => string; }" + Use, "BBBBBB" },
        { "declared_only", Base + "\nclass D extends B { declare m: () => string; }" + Use, "BBBBBB" },
        { "parameter_property", Base + """

            class D extends B { constructor(readonly m: () => string) { super(); } }
            export function run(): string { const b: B = new D(() => "D"); return b.m() + b.via() + new B().via(); }
            """, "DDB" },
        { "several_levels", Base + """

            class M extends B {}
            class D extends M { m = (): string => "D"; }
            class E extends D { m = (): string => "E"; }
            export function run(): string { const xs: B[] = [new B(), new M(), new D(), new E()]; return xs.map(x => x.m() + x.via()).join(""); }
            """, "BBBBDDEE" },
        { "over_an_override", """
            class B { m(): string { return "B"; } }
            class M extends B { m(): string { return "M"; } go(): string { return this.m(); } }
            class D extends M { m = (): string => "D"; }
            class S extends M {}
            export function run(): string { const b: B = new D(); const d: M = new D(); return b.m() + d.m() + d.go() + new S().go(); }
            """, "DDDM" },
        { "class_expression", Base + """

            const D = class extends B { m = (): string => "D"; };
            export function run(): string { const b: B = new D(); return b.m() + b.via(); }
            """, "DD" },
        { "local_classes", """
            export function run(): string { class B { m(): string { return "B"; } go(): string { return this.m(); } }
              class D extends B { m = (): string => "D"; } return new D().go() + new B().go(); }
            """, "DB" },
        { "protected_method", """
            class B { protected m(): string { return "B"; } via(): string { return this.m(); } }
            class D extends B { protected m = (): string => "D"; }
            export function run(): string { return new D().via() + new B().via(); }
            """, "DB" },
        { "error_family", """
            class E extends Error { toString(): string { return "E"; } code(): string { return "e"; } show(): string { return this.code(); } }
            class D extends E { toString = (): string => "D"; code = (): string => "d"; }
            export function run(): string { const e: E = new D("x"); return e.toString() + e.show() + new E("y").show(); }
            """, "Dde" },
        { "the_base_constructor_runs_first", """
            class B { s: string; constructor() { this.s = this.m(); } m(): string { return "B"; } }
            class D extends B { m = (): string => "D"; after(): string { const b: B = this; return this.s + b.m(); } }
            export function run(): string { return new D().after(); }
            """, "BD" },
        { "a_value_that_is_not_a_function", """
            class B { m(): string { return "B"; } call(): string { try { return this.m(); } catch (e: any) { return "" + (e instanceof TypeError); } } }
            class D extends B { m: any = 5; }
            class U extends B { m: any = undefined; }
            export function run(): string { return new D().call() + new U().call() + new B().call(); }
            """, "truetrueB" },
        { "super_reaches_the_method", Base + "\nclass D extends B { m = (): string => \"D\" + super.m(); }" + Use,
            "DBDBDBDBDBDB" },
        { "the_method_held_by_the_field", """
            class B { tag: string = "t"; m(): string { return "B" + this.tag; } call(): string { return this.m(); } }
            class D extends B { m: any = this.m; }
            export function run(): string { return new D().call(); }
            """, "Bt" },
        { "async_and_recursion", """
            class B { n(k: number): number { return -1; } go(): number { return this.n(20); } m(): string { return "B"; } }
            class D extends B { n = (k: number): number => k === 0 ? 0 : 1 + this.again(k - 1); again(k: number): number { const b: B = this; return b.n(k); }
              m = (): string => "D"; }
            export function run(): string { const b: B = new D(); return b.go() + b.m() + new B().go(); }
            """, "20D-1" },
        { "deep_recursion", """
            class B { n(k: number): number { return -1; } go(k: number): number { return this.n(k); } }
            class D extends B { n = (k: number): number => k <= 0 ? 0 : 1 + this.go(k - 1); }
            class F extends B { n = function (k: number): number { const b: B = new D(); return b.go(k); }; }
            class S { n?(k: number): number; go(k: number): number { return this.n!(k); } }
            class A extends S { n = (k: number): number => k <= 0 ? 0 : 1 + this.go(k - 1); }
            export function run(): string { const d: B = new D(); const s: S = new A();
              let r = d.go(3000) + "," + new F().go(3000) + "," + s.go(3000) + ",";
              try { d.go(400000); } catch (e: any) { r += e instanceof RangeError; } return r; }
            """, "3000,3000,3000,true" },
        { "optional_method_without_body", """
            class S { m?(): string; go(): string { return this.m!(); } }
            class A extends S { m = (): string => "A"; }
            class P extends S { constructor(public m: () => string) { super(); } }
            class Y extends S { m: any = () => "Y"; }
            class C extends S { declare m: () => string; constructor() { super(); this.m = () => "C"; } }
            class F extends S { m = function (): string { return "F"; }; }
            export function run(): string { const xs: S[] = [new A(), new P(() => "P"), new Y(), new C(), new F()]; return xs.map(x => x.m!() + x.go()).join(""); }
            """, "AAPPYYCCFF" },
        { "optional_method_never_assigned", """
            class S { m?(): string; go(): string { try { return this.m!(); } catch (e: any) { return "" + (e instanceof TypeError); } } }
            class D extends S { declare m: () => string; }
            export function run(): string { return new D().go(); }
            """, "true" },
        { "anonymous_class_expressions", Base + """

            const X = class extends B { m = (): string => "X"; };
            const Y = class extends B { };
            export function run(): string { const x: B = new X(); const y: B = new Y(); return x.m() + y.m(); }
            """, "XB" },
        { "methods_over_fields_of_local_homonyms", """
            function a(): string { class B { m: string = "x"; } return new B().m; }
            function c(): string { class B { m(): string { return "c"; } } class D extends B { m(): string { return "d"; } } return new D().m(); }
            export function run(): string { return a() + c(); }
            """, "xd" },
        { "a_class_value_is_not_callable", """
            class K {}
            class B { m(): string { return "B"; } go(): string { try { return this.m(); } catch (e: any) { return "" + (e instanceof TypeError) + e.message; } } }
            class D extends B { m: any = K; }
            class S { k?(): string; go(): string { try { return this.k!(); } catch (e: any) { return "" + (e instanceof TypeError); } } }
            class A extends S { k: any = K; }
            export function run(): string { return new D().go() + new A().go(); }
            """, "trueClass constructor K cannot be invoked without 'new'true" },
    };

    [Theory]
    [MemberData(nameof(Programs))]
    public async Task FromSource(string name, string source, string expected)
    {
        _ = name;
        Assert.Equal(expected, await RunAsync(("app.ts", source)));
    }

    [Theory]
    [MemberData(nameof(Programs))]
    public async Task FromASerializedImage(string name, string source, string expected)
    {
        _ = name;
        await using var runtime = await BuildAsync(("app.ts", source));
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, runtime.ActiveGeneration!.Modules["app"].Bytecode);
        stream.Position = 0;
        var image = BytecodeSerializer.Deserialize(stream);
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        foreach (var init in image.FunctionIndex.Keys.Where(n => n.StartsWith("$module_init_", StringComparison.Ordinal)))
            vm.Execute(image, init, context: context);
        Assert.Equal(expected, vm.Execute(image, "run", context: context)?.ToString());
    }

    // Classes that share a name share a constructor, so on them and on their subclasses a typed call
    // runs the method, as it did before a field could replace it. Node runs the field of each class.
    public static TheoryData<string, string, string> SharedNames => new()
    {
        { "local_classes", Base + """

            function a(): string { class F extends B { m = (): string => "a"; } return new F().via(); }
            function c(): string { class F extends B { calls: number = 0; } return new F().via(); }
            export function run(): string { return a() + c(); }
            """, "BB" },
        { "a_local_class_before_a_module_class", Base + """

            function f(): string { class D extends B { m = (): string => "F"; } return new D().via(); }
            class D extends B {}
            export function run(): string { return new D().via() + f(); }
            """, "BB" },
        { "a_homonym_of_an_unrelated_class", Base + """

            class O extends B { m = (): string => "O"; }
            class X { m = (): string => "X"; }
            function f(): string { class X extends B {} return new X().via(); }
            export function run(): string { return f() + new O().via(); }
            """, "BO" },
        { "a_subclass_of_a_shared_name", Base + """

            function a(): string { class F extends B { m = (): string => "a"; } return new F().via(); }
            function c(): string { class F extends B {} class S extends F {} return new S().via(); }
            export function run(): string { return a() + c(); }
            """, "BB" },
        { "an_anonymous_expression_over_a_shared_base", Base + """

            function f(): string { class B {} return ""; }
            const X = class extends B { m = (): string => "X"; };
            export function run(): string { const x: B = new X(); return x.m() + f(); }
            """, "B" },
    };

    [Theory]
    [MemberData(nameof(SharedNames))]
    public Task SharedNamesFromSource(string name, string source, string expected) => FromSource(name, source, expected);

    [Theory]
    [MemberData(nameof(SharedNames))]
    public Task SharedNamesFromASerializedImage(string name, string source, string expected) =>
        FromASerializedImage(name, source, expected);

    private const string GoBase = "export class B { m(): string { return \"B\"; } go(): string { return this.m(); } }";

    [Theory]
    // Two anonymous class expressions that are both the first of their module.
    [InlineData("const X = class extends B { m = (): string => \"A\"; };", "const X = class extends B {};")]
    // Two modules with an exported class of one name, one of them without members.
    [InlineData("class X extends B { m = (): string => \"A\"; }", "class X extends B {}")]
    public async Task SharedNamesAcrossModules(string first, string second)
    {
        var files = new[]
        {
            ("base.ts", GoBase),
            ("a.ts", $"import {{ B }} from \"./base\"; {first} export function a(): string {{ return new X().go(); }}"),
            ("c.ts", $"import {{ B }} from \"./base\"; {second} export function c(): string {{ return new X().go(); }}"),
            ("app.ts", "import { a } from \"./a\"; import { c } from \"./c\"; export function run(): string { return a() + c(); }"),
        };
        await using var runtime = await BuildAsync(files);
        Assert.Equal("BB", await runtime.InvokeAsync<string>("app", "run"));
    }

    // Images compiled separately: a name both declare is shared once they are linked.
    [Theory]
    [InlineData("export class Other {}", "E")]
    [InlineData("export class E {}", "B")]
    [InlineData("export class B {}", "B")]
    public async Task AnImageThatRepeatsAName(string extra, string expected)
    {
        await using var runtime = await BuildAsync(("base.ts", GoBase), ("app.ts", """
            import { B } from "./base";
            class E extends B { m = (): string => "E"; }
            export function run(): string { return new E().go(); }
            """));
        await using var other = await BuildAsync(("extra.ts", extra));
        var modules = runtime.ActiveGeneration!.Modules;
        var names = new HashSet<string>();
        var linked = TypeSharpRuntime.CreateLinkedModule(new RuntimeGeneration(1,
            new[] { modules["base"], modules["app"], other.ActiveGeneration!.Modules["extra"] }
                .ToDictionary(module => module.Name)), names, names);
        var vm = new Interpreter();
        using var context = vm.CreateContext();
        Assert.Equal(expected, vm.Execute(linked, "run", context: context)?.ToString());
    }

    [Fact]
    public async Task AClassNamedLikeAnImportAliasKeepsAMethodOverTheImportedMethod() =>
        Assert.Equal("mine3", await RunAsync(
            ("base.ts", """export class Handler { name(): string { return "base"; } }"""),
            ("app.ts", """
                import { Handler as Base } from "./base";
                function helper(): number { class Base { name: number = 3; } return 3; }
                class Mine extends Base { name(): string { return "mine"; } }
                export function run(): string { return new Mine().name() + helper(); }
                """)));

    [Fact]
    public async Task AClassNamedLikeADefaultImportKeepsAMethodOverTheImportedMethod() =>
        Assert.Equal("D", await RunAsync(
            ("base.ts", """export default class B { m(): string { return "B"; } }"""),
            ("app.ts", """
                import P from "./base";
                function f(): void { class P { m: string = "x"; } }
                class D extends P { m(): string { return "D"; } }
                export function run(): string { return new D().m(); }
                """)));

    [Fact]
    public async Task AcrossModules() =>
        Assert.Equal("DDPA", await RunAsync(
            ("base.ts", """
                export class B { m(): string { return "B"; } go(): string { return this.m(); } }
                export class S { k?(): string; go(): string { return this.k!(); } }
                """),
            ("impl.ts", """
                import { B, S } from "./base";
                export class D extends B { m = (): string => "D"; }
                export class P extends B { constructor(public m: () => string) { super(); } }
                export class A extends S { k = (): string => "A"; }
                """),
            ("app.ts", """
                import { B, S } from "./base";
                import { D, P, A } from "./impl";
                export function run(): string { const b: B = new D(); const s: S = new A(); return b.m() + b.go() + new P(() => "P").go() + s.go(); }
                """)));

    [Theory]
    // TS2425: a method over an inherited field.
    [InlineData("class B { m: () => string = () => \"B\"; } class D extends B { m(): string { return \"D\"; } }",
        "cannot redeclare the field 'm' inherited from 'B' as a method")]
    [InlineData("class B { constructor(public m: () => string) {} } class M extends B {} class D extends M { m(): string { return \"D\"; } }",
        "cannot redeclare the field 'm' inherited from 'B' as a method")]
    [InlineData("class B { m(): string { return \"B\"; } } class M extends B { m = (): string => \"M\"; } class D extends M { m(): string { return \"D\"; } }",
        "cannot redeclare the field 'm' inherited from 'M' as a method")]
    // An accessor still cannot redeclare a method.
    [InlineData("class B { m(): string { return \"B\"; } } class D extends B { get m(): () => string { return () => \"D\"; } }",
        "cannot redeclare the method 'm' inherited from 'B' as an accessor")]
    public async Task Rejected(string source, string error)
    {
        var failure = await BuildErrorAsync(("app.ts", source + "\nexport function run(): string { return \"\"; }"));
        Assert.Contains(error, failure);
    }

    // A local class named as an imported base shares its type: its field is not the base's. The
    // runtime refuses to link the two classes, so only the compilation is asked.
    [Fact]
    public void AMethodOverAnImportedMethodWithALocalHomonym()
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "base.ts"), "export class B { m(): string { return \"B\"; } }");
            File.WriteAllText(Path.Combine(dir.FullName, "app.ts"), """
                import { B } from "./base";
                function f(): string { class B { m: string = "x"; } return new B().m; }
                class D extends B { m(): string { return "D"; } }
                export function run(): string { return f() + new D().m(); }
                """);
            var compilation = new TypeScriptCompilation(dir.FullName);
            foreach (var file in Directory.GetFiles(dir.FullName, "*.ts"))
                compilation.AddSourceFile(file);
            compilation.Compile();
            Assert.False(compilation.Diagnostics.HasErrors);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    // The method belongs to the base module and the field to the module of the subclass.
    private const string MethodBase = "export class B { m(): string { return \"B\"; } go(): string { return this.m(); } }";
    private const string FieldBase =
        "export class B { m: () => string = () => \"b\"; go(): string { return this.m(); } }";
    private const string Plain = "import { B } from \"./base\"; export class E extends B {} export function make(): B { return new E(); }";
    private const string Field =
        "import { B } from \"./base\"; export class E extends B { m = (): string => \"E\"; } export function make(): B { return new E(); }";
    private const string App =
        "import { B } from \"./base\"; import { make } from \"./impl\"; export function run(): string { const b: B = make(); return b.m() + b.go(); }";

    // The files before, the file the reload writes, and what run() answers before and after.
    public static TheoryData<string, string, string, string, string, string> Reloads => new()
    {
        { "a_subclass_gains_a_field", MethodBase, Plain, "impl", Field, "BB>EE" },
        { "a_subclass_drops_its_field", MethodBase, Field, "impl", Plain, "EE>BB" },
        { "the_base_field_becomes_a_method", FieldBase, Field, "base", MethodBase, "EE>EE" },
    };

    [Theory]
    [MemberData(nameof(Reloads))]
    public async Task Reloading(string name, string baseSource, string impl, string changed, string text, string expected)
    {
        _ = name;
        await using var session = await Session.StartAsync(baseSource, impl, App);
        var before = await session.RunAsync();
        Assert.Empty(await session.Reload(changed, text));
        Assert.Equal(expected, before + ">" + await session.RunAsync());
    }

    [Fact]
    public async Task APendingSubclassOfABaseFieldThatBecomesAMethodIsReported()
    {
        await using var session = await Session.StartAsync(FieldBase, Field, App);
        session.Write("impl", Field + " // edited");
        Assert.Equal(["impl"], await session.Reload("base", MethodBase));
        Assert.Empty(await session.Reload("impl", Field + " // reloaded"));
        Assert.Equal("EE", await session.RunAsync());
    }

    private const string Homonym =
        "import { B } from \"./base\"; import { make } from \"./impl\"; function other(): void { class E extends B {} } export function run(): string { const b: B = make(); return b.m() + b.go(); }";

    [Fact]
    public async Task ReloadingANameThatBecomesSharedAndUniqueAgain()
    {
        await using var session = await Session.StartAsync(MethodBase, Field, App);
        Assert.Equal("EE", await session.RunAsync());
        Assert.Empty(await session.Reload("app", Homonym));
        Assert.Equal("BB", await session.RunAsync());
        Assert.Empty(await session.Reload("app", App));
        Assert.Equal("EE", await session.RunAsync());
    }

    [Fact]
    public async Task ANameThatChangesWhileItsFieldModuleIsPendingIsReported()
    {
        await using var session = await Session.StartAsync(MethodBase, Field, App);
        session.Write("impl", Field + " // edited");
        Assert.Equal(["impl"], await session.Reload("app", Homonym));
        Assert.Equal("BB", await session.RunAsync());
        Assert.Empty(await session.Reload("impl", Field + " // reloaded"));
        Assert.Equal("BB", await session.RunAsync());
        session.Write("impl", Field + " // edited again");
        Assert.Equal(["impl"], await session.Reload("app", App));
        Assert.Equal("BB", await session.RunAsync());
        Assert.Empty(await session.Reload("impl", Field));
        Assert.Equal("EE", await session.RunAsync());
    }

    private sealed class Session(DirectoryInfo directory, TypeSharpRuntime runtime) : IAsyncDisposable
    {
        private readonly List<string> _errors = new();

        internal static async Task<Session> StartAsync(string baseSource, string impl, string app)
        {
            var directory = Directory.CreateTempSubdirectory("ts-rt97-");
            foreach (var (name, source) in new[] { ("base", baseSource), ("impl", impl), ("app", app) })
                File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);
            var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(directory.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var session = new Session(directory, runtime);
            runtime.ReloadError += (_, e) => session._errors.Add(e.ModuleName);
            return session;
        }

        internal void Write(string name, string source) =>
            File.WriteAllText(Path.Combine(directory.FullName, name + ".ts"), source);

        internal Task<string> RunAsync() => runtime.InvokeAsync<string>("app", "run");

        // The modules ReloadError named.
        internal async Task<string[]> Reload(string name, string source)
        {
            _errors.Clear();
            Write(name, source);
            Assert.True(await runtime.ReloadAsync(Path.Combine(directory.FullName, name + ".ts")),
                string.Join(",", _errors));
            return _errors.ToArray();
        }

        public async ValueTask DisposeAsync()
        {
            await runtime.DisposeAsync();
            directory.Delete(recursive: true);
        }
    }
}
