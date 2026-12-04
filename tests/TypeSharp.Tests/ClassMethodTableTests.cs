using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using Xunit;
using static TypeSharp.Tests.ErrorTestSupport;

namespace TypeSharp.Tests;

// RT-97: what an image says about the instance methods a class answers by name.
// A set is written "method=Declarer,..." followed by "." when it is the whole chain and "?" when it is not.
public sealed class ClassMethodTableTests
{
    public static TheoryData<string, string, string, string> Chains => new()
    {
        { "root", "class A { m(): void {} private p(): void {} #h(): void {} static s(): void {} }", "A", "m=A,p=A." },
        { "empty_root", "class A {}", "A", "." },
        { "nearest_wins", "class A { m(): void {} n(): void {} } class B extends A { n(): void {} } class C extends B {}", "C", "m=A,n=B." },
        { "accessors_are_not_methods", "class A { get x(): number { return 1; } } class B extends A {}", "B", "." },
        { "abstract_has_no_function", "abstract class A { abstract m(): void; n(): void {} } class B extends A { m(): void {} }", "B", "m=B,n=A." },
        { "error_named_user_base", "class SyntaxError { m(): void {} } class S extends SyntaxError { n(): void {} } class T extends S {}", "T", "m=SyntaxError,n=S." },
        { "repeated_error_named_base", "function g(): void { class Error { m(): void {} } class S extends Error { n(): void {} } } function h(): void { class Error {} }", "S", "n=S?" },
        { "builtin_error_base", "class A extends Error { m(): void {} } class B extends A {}", "B", "m=A." },
        { "generic_base", "class G<T> { m(): void {} } class S extends G<number> { n(): void {} }", "S", "n=S?" },
        { "below_a_generic_base", "class G<T> { m(): void {} } class S extends G<number> {} class T extends S { n(): void {} }", "T", "n=T?" },
        { "anonymous_derived", "class A { m(): void {} } const K = class extends A { n(): void {} };", "$class_expr_0", "n=$class_expr_0?" },
        { "class_expression_base", "const K = class Base { m(): void {} }; class S extends K { n(): void {} }", "S", "n=S?" },
        { "local_homonyms", "class B { m(): void {} } function g(): void { class C extends B {} } function h(): void { class C {} }", "C", "?" },
        { "local_homonyms_with_instanceof", "class B { m(): void {} } function g(): void { class C extends B {} } function h(): boolean { class C {} const o: any = new B(); return o instanceof B; }", "C", "?" },
        { "below_a_shared_name", "class B { m(): void {} } function g(): void { class C extends B {} class D extends C { n(): void {} } } function h(): void { class C {} }", "D", "n=D?" },
        { "unlisted_name", "class A { m(): void {} }", "Dto", "?" },
    };

    [Theory]
    [MemberData(nameof(Chains))]
    public async Task ImageAnswers(string name, string source, string type, string expected)
    {
        _ = name;
        await using var runtime = await BuildAsync(("app.ts", source + " export function run(): string { return \"\"; }"));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        Assert.Equal(expected, Describe(image, type));
        Assert.Equal(expected, Describe(RoundTrip(image), type));
    }

    [Fact]
    public async Task EveryUniquelyNamedDerivedClassGetsALineageRow()
    {
        await using var runtime = await BuildAsync(("app.ts", """
            class A {} class B extends A {}
            function g(): void { class C extends A {} }
            function h(): void { class C extends B {} }
            export function run(): string { return ""; }
            """));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        Assert.Equal(new[] { "B:A" },
            image.ClassLineage!.Rows.Select(row => row.Name + ":" + row.Base).OrderBy(x => x, StringComparer.Ordinal));
    }

    // A row naming a class of the script called like a builtin Error would make an Error of the
    // derived class; rows below it, and rows to the builtin or to a class that is an Error, stay.
    [Theory]
    [InlineData("class SyntaxError {} class S extends SyntaxError {} class T extends S {}", "T:S")]
    [InlineData("class SyntaxError extends Error {} class S extends SyntaxError {}", "S:SyntaxError,SyntaxError:Error")]
    [InlineData("class Failure extends Error {} class S extends Failure {}", "Failure:Error,S:Failure")]
    public async Task LineageRowsNameABuiltinErrorOnlyForErrors(string source, string expected)
    {
        await using var runtime = await BuildAsync(("app.ts", source + " export function run(): string { return \"\"; }"));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        Assert.Equal(expected, string.Join(",",
            image.ClassLineage!.Rows.Select(row => row.Name + ":" + row.Base).OrderBy(x => x, StringComparer.Ordinal)));
    }

    // The table of one module cannot see that another declares the same name; the compilation can,
    // also when one of the declarations contributes no function.
    [Fact]
    public async Task ANameRepeatedAcrossModulesIsSharedInEveryTable()
    {
        await using var runtime = await BuildAsync(
            ("other.ts", "export class B { m(): string { return \"B\"; } } export class C extends B {}"),
            ("app.ts", "import { B } from \"./other\"; class C {} export function run(): string { new C(); return \"\"; }"));
        foreach (var module in runtime.ActiveGeneration!.Modules.Values)
            Assert.Equal(MethodKind.Shared, module.Bytecode.Methods.Classes["C"]);
        var linked = Link(runtime.ActiveGeneration!.Modules.Values.ToArray());
        Assert.Equal("?", Describe(linked, "C"));
        Assert.Equal("m=B.", Describe(linked, "B"));
    }

    [Fact]
    public async Task ImagesCompiledSeparatelyCannotBothOwnAName()
    {
        await using var one = await BuildAsync(("one.ts", "export class Z { m(): void {} }"));
        await using var two = await BuildAsync(("two.ts", "export class Z {}"));
        var linked = Link(one.ActiveGeneration!.Modules["one"], two.ActiveGeneration!.Modules["two"]);
        Assert.Equal("?", Describe(linked, "Z"));
    }

    // Rows are written for classes without members too: two images compiled apart that give one name
    // different bases do not link.
    [Fact]
    public async Task ImagesCompiledSeparatelyWithDifferentBasesDoNotLink()
    {
        await using var one = await BuildAsync(("one.ts", "export class P {} export class E extends P {}"));
        await using var two = await BuildAsync(("two.ts", "export class Q {} export class E extends Q {}"));
        var error = Assert.Throws<BytecodeVerificationException>(() =>
            Link(one.ActiveGeneration!.Modules["one"], two.ActiveGeneration!.Modules["two"]));
        Assert.Contains("different base classes", error.Message);
    }

    [Fact]
    public async Task ImagesWithoutTablesVouchForNothing()
    {
        await using var runtime = await BuildAsync(("app.ts", "class A { m(): void {} } class B extends A {} export function run(): string { return \"\"; }"));
        var old = WithoutMethodConstants(runtime.ActiveGeneration!.Modules["app"].Bytecode);
        Assert.Equal("?", Describe(old, "B"));
        Assert.Equal("?", Describe(old, "A"));
    }

    [Fact]
    public async Task ReservedConstantsAreNotTargets()
    {
        await using var runtime = await BuildAsync(("app.ts", "class A {} function f(): void {} export function run(): string { f(); return \"\"; }"));
        var image = runtime.ActiveGeneration!.Modules["app"].Bytecode;
        BytecodeModule Rename(string from, string to) => new(image.Name, image.Functions.Select(f => new BytecodeFunction(
            f.Name == from ? to : f.Name, f.Instructions, f.ParameterCount, f.LocalCount, f.IsAsync,
            f.StringConstants.Select(s => s == from ? to : s).ToArray(),
            f.IntegerConstants, f.DoubleConstants, f.DecimalConstants, f.OperandStackCapacity)).ToArray());
        var target = Assert.Throws<BytecodeVerificationException>(() => RoundTrip(Rename("f", "\u0001TSNET.RT97/classes")));
        Assert.Contains("reserved", target.Message);
    }

    // A reload that makes a name shared or unique again replaces the unchanged module that declares
    // it, also when the new declaration has no member. A module with pending changes keeps its table.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReloadingChangesTheStatusOfAName(bool otherPending)
    {
        const string other = "export class B { m(): string { return \"B\"; } } export class C extends B {}";
        const string alone = "export function run(): string { return \"\"; }";
        const string homonym = "export function run(): string { class C {} return \"\"; }";
        var dir = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            void Write(string name, string text) => File.WriteAllText(Path.Combine(dir.FullName, name + ".ts"), text);
            Write("other", other);
            Write("app", alone);
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var errors = new List<string>();
            runtime.ReloadError += (_, e) => errors.Add(e.ModuleName);
            Task<bool> Reload(string name) => runtime.ReloadAsync(Path.Combine(dir.FullName, name + ".ts"));
            string Other() => Describe(runtime.ActiveGeneration!.Modules["other"].Bytecode, "C");
            Assert.Equal("m=B.", Other());

            if (otherPending)
                Write("other", other + " export const edited: number = 1;");
            Write("app", homonym);
            Assert.True(await Reload("app"));
            Assert.Equal(otherPending ? "m=B." : "?", Other());
            Assert.Equal(otherPending ? new[] { "other" } : Array.Empty<string>(), errors);
            if (otherPending)
            {
                Assert.True(await Reload("other"));
                Assert.Equal("?", Other());
                Write("other", other + " export const edited: number = 2;");
            }

            errors.Clear();
            Write("app", alone);
            Assert.True(await Reload("app"));
            Assert.Equal(otherPending ? "?" : "m=B.", Other());
            Assert.Equal(otherPending ? new[] { "other" } : Array.Empty<string>(), errors);
        }
        finally { dir.Delete(recursive: true); }
    }

    // The running image of the pending module still gives the moved name its old base.
    [Fact]
    public async Task AMovedDerivedClassCannotChangeItsBaseWhileItsOldModuleIsPending()
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            void Write(string name, string text) => File.WriteAllText(Path.Combine(dir.FullName, name + ".ts"), text);
            Write("other", "export class P {} export class E extends P {}");
            Write("app", "export function run(): string { return \"old\"; }");
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            Task<bool> Reload(string name) => runtime.ReloadAsync(Path.Combine(dir.FullName, name + ".ts"));
            Write("other", "export class P {}");
            Write("app", "class Q {} class E extends Q {} export function run(): string { return \"new\"; }");
            Assert.False(await Reload("app"));
            Assert.True(await Reload("other"));
            // The failed reload is not retried by the one that removed its cause.
            Assert.Equal("old", await runtime.InvokeAsync<string>("app", "run"));
            Assert.True(await Reload("app"));
            Assert.Equal("new", await runtime.InvokeAsync<string>("app", "run"));
        }
        finally { dir.Delete(recursive: true); }
    }

    // What a pending edit adds or removes is not a difference with the running image.
    [Theory]
    [InlineData("export class B { m(): void {} n(): void {} }")]
    [InlineData("export class B { m(): void {} } export class D extends B {}")]
    [InlineData("export class B {}")]
    public async Task PendingMembersAndClassesAreNotReported(string edited)
    {
        var dir = Directory.CreateTempSubdirectory("ts-rt97-");
        try
        {
            void Write(string name, string text) => File.WriteAllText(Path.Combine(dir.FullName, name + ".ts"), text);
            Write("other", "export class B { m(): void {} }");
            Write("app", "export function run(): string { return \"\"; }");
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName)
                .EnableHotReload().ConfigureHotReload(o => o.DebounceInterval = TimeSpan.FromMinutes(5)).BuildAsync();
            var errors = new List<string>();
            runtime.ReloadError += (_, e) => errors.Add(e.ModuleName);
            Write("other", edited);
            Write("app", "export function run(): string { return \"x\"; }");
            Assert.True(await runtime.ReloadAsync(Path.Combine(dir.FullName, "app.ts")));
            Assert.Empty(errors);
        }
        finally { dir.Delete(recursive: true); }
    }

    private static class MethodKind
    {
        internal const char Shared = 'S';
    }

    private static string Describe(BytecodeModule image, string type)
    {
        var set = image.Methods.For(type);
        return string.Join(",", set.Methods.OrderBy(m => m.Key, StringComparer.Ordinal)
            .Select(m => m.Key + "=" + image.Functions[m.Value].Name.Split("::")[0])) + (set.Complete ? "." : "?");
    }

    private static BytecodeModule Link(params TsModule[] modules)
    {
        var names = new HashSet<string>();
        return TypeSharpRuntime.CreateLinkedModule(
            new RuntimeGeneration(1, modules.ToDictionary(module => module.Name)), names, names);
    }

    private static BytecodeModule RoundTrip(BytecodeModule image)
    {
        using var stream = new MemoryStream();
        BytecodeSerializer.Serialize(stream, image);
        stream.Position = 0;
        return BytecodeSerializer.Deserialize(stream);
    }

    // The image as a compiler without the class tables wrote it.
    private static BytecodeModule WithoutMethodConstants(BytecodeModule image) => new(image.Name, image.Functions
        .Where(f => !f.Name.Contains("TSNET.RT97/", StringComparison.Ordinal))
        .Select(f => new BytecodeFunction(f.Name, f.Instructions, f.ParameterCount, f.LocalCount, f.IsAsync,
            f.StringConstants.Where(s => !s.Contains("TSNET.RT97/", StringComparison.Ordinal)).ToArray(),
            f.IntegerConstants, f.DoubleConstants, f.DecimalConstants, f.OperandStackCapacity)).ToArray())
    { ClassLineage = image.ClassLineage };
}
