using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using TypeSharp.Hosting;
using TypeSharp.Interop.Marshalling;
using Xunit;

namespace TypeSharp.Tests;

// RT-06: module initialisers run in dependency order, not in the alphabetical
// order of the source paths. Every layout below makes the dependency sort AFTER
// its importer, which is the order that used to read a null module global.
public sealed class ModuleInitializationOrderTests
{
    private sealed class Project : IDisposable
    {
        public string Dir { get; } = Directory.CreateTempSubdirectory("ts-module-order-").FullName;
        private readonly List<string> _files = new();

        public Project Add(string relativePath, string source)
        {
            var path = Path.Combine(Dir, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, source);
            _files.Add(path);
            return this;
        }

        public string PathOf(string relativePath) => Path.Combine(Dir, relativePath.Replace('/', Path.DirectorySeparatorChar));

        public TypeSharpRuntimeBuilder Builder(bool reversed = false)
        {
            var builder = new TypeSharpRuntimeBuilder();
            foreach (var file in reversed ? Enumerable.Reverse(_files) : _files)
                builder.AddSourceFile(file);
            return builder;
        }

        public void Dispose() => Directory.Delete(Dir, recursive: true);
    }

    // The result must not depend on the order the files were added in.
    public static IEnumerable<object[]> BothOrders() => new[] { new object[] { false }, new object[] { true } };

    private static async Task<string> RunAsync(Project project, bool reversed, string function = "run")
    {
        await using var runtime = await project.Builder(reversed).BuildAsync();
        return await runtime.InvokeAsync<string>("app", function);
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task NonLiteralConstFromLaterSortingDependencyIsInitialisedFirst(bool reversed)
    {
        using var p = new Project()
            .Add("zdep.ts", """
                function mk(): number { return 42; }
                export const A = mk();
                export const ARR = [1, 2, 3];
                export const OBJ = { k: 7 };
                """)
            .Add("alpha.ts", """
                import { A, ARR, OBJ } from "./zdep";
                export const B = A;
                export const C = A + 1;
                export const L = ARR.length;
                export const K = OBJ.k;
                """)
            .Add("app.ts", """
                import { B, C, L, K } from "./alpha";
                export function run(): string { return B + "," + C + "," + L + "," + K; }
                """);

        Assert.Equal("42,43,3,7", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task PureLiteralAliasChainReadsTheLiteral(bool reversed)
    {
        // A is inlined, but B = A and C = B are real module globals.
        using var p = new Project()
            .Add("zz.ts", "export const A = 2013;")
            .Add("mm.ts", """
                import { A } from "./zz";
                export const B = A;
                """)
            .Add("aa.ts", """
                import { B } from "./mm";
                export const C = B;
                """)
            .Add("app.ts", """
                import { C } from "./aa";
                export function run(): string { return "" + C; }
                """);

        Assert.Equal("2013", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task AssertedLiteralAliasChainReadsTheLiteral(bool reversed)
    {
        using var p = new Project()
            .Add("zz.ts", "export const A = 2013 as number;")
            .Add("mm.ts", """
                import { A } from "./zz";
                export const B = A;
                """)
            .Add("aa.ts", """
                import { B } from "./mm";
                export const C = B;
                """)
            .Add("app.ts", """
                import { C } from "./aa";
                export function run(): string { return "" + C; }
                """);

        Assert.Equal("2013", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ReverseAlphabeticalThreeLevelChain(bool reversed)
    {
        using var p = new Project()
            .Add("zc.ts", """
                function mk(): number { return 42; }
                export const C = mk();
                """)
            .Add("yb.ts", """
                import { C } from "./zc";
                export const H = C;
                """)
            .Add("xa.ts", """
                import { H } from "./yb";
                export const G = H + 1;
                """)
            .Add("app.ts", """
                import { G } from "./xa";
                export function run(): string { return "" + G; }
                """);

        Assert.Equal("43", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task LiteralConstAndLiveBindingStillWork(bool reversed)
    {
        using var p = new Project()
            .Add("zdep.ts", """
                export const A = 2013;
                export let n = 1;
                export function bump(): void { n = n + 5; }
                """)
            .Add("alpha.ts", """
                import { A, n, bump } from "./zdep";
                export function read(): string { bump(); return A + "," + n; }
                """)
            .Add("app.ts", """
                import { read } from "./alpha";
                export function run(): string { return read(); }
                """);

        Assert.Equal("2013,6", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task DiamondInitialisesTheSharedBaseExactlyOnce(bool reversed)
    {
        int ticks = 0;
        using var p = new Project()
            .Add("zbase.ts", "export const T = tick();")
            .Add("amid.ts", """
                import { T } from "./zbase";
                export const M1 = T;
                """)
            .Add("bmid.ts", """
                import { T } from "./zbase";
                export const M2 = T;
                """)
            .Add("app.ts", """
                import { M1 } from "./amid";
                import { M2 } from "./bmid";
                export function run(): string { return M1 + "," + M2; }
                """);

        await using var runtime = await p.Builder(reversed)
            .RegisterHostFunction("h", "tick", _ => Marshaller.FromManaged(Interlocked.Increment(ref ticks)))
            .BuildAsync();

        Assert.Equal("1,1", await runtime.InvokeAsync<string>("app", "run"));
        Assert.Equal("1,1", await runtime.InvokeAsync<string>("app", "run"));
        Assert.Equal(1, ticks);
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task ReExportBarrelOfNonLiteralConstFromLaterSortingModules(bool reversed)
    {
        using var p = new Project()
            .Add("zdep.ts", """
                function mk(): number { return 40; }
                export const X = mk();
                """)
            .Add("zdep2.ts", """
                function mk2(): number { return 2; }
                export const Y = mk2();
                """)
            .Add("mbarrel.ts", """
                export { X } from "./zdep";
                export * from "./zdep2";
                """)
            .Add("alpha.ts", """
                import { X, Y } from "./mbarrel";
                export const B = X + Y;
                """)
            .Add("app.ts", """
                import { B } from "./alpha";
                export function run(): string { return "" + B; }
                """);

        Assert.Equal("42", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task TopLevelRegistrationOnImportedFrameworkInstance(bool reversed)
    {
        // `app` comes from a module that sorts after the handler modules that
        // register on it at top level.
        using var p = new Project()
            .Add("zframework.ts", Framework)
            .Add("zapp.ts", """
                import { backend } from "./zframework";
                export const app = backend();
                """)
            .Add("modules/auth.ts", """
                import { app } from "../zapp";
                export function handleAuthorize(n: number): number { return n + 1; }
                app.post("/authorize", handleAuthorize);
                """)
            .Add("app.ts", """
                import { app } from "./zapp";
                import { handleAuthorize } from "./modules/auth";
                export function run(): string { return app.call(0, 10) + "," + handleAuthorize(1); }
                """);

        Assert.Equal("11,2", await RunAsync(p, reversed));
    }

    [Theory, MemberData(nameof(BothOrders))]
    public async Task HandlersFromSeveralModulesWithSameNamesPassedWithoutWrapper(bool reversed)
    {
        using var p = new Project()
            .Add("zframework.ts", Framework)
            .Add("modules/auth.ts", """
                export function handle(n: number): number { return n + 1; }
                export function handleAuthorize(n: number): number { return n + 2; }
                """)
            .Add("modules/users.ts", """
                export function handle(n: number): number { return n + 100; }
                export function handleAuthorize(n: number): number { return n + 200; }
                """)
            .Add("app.ts", """
                import { backend } from "./zframework";
                import { handle as authHandle, handleAuthorize } from "./modules/auth";
                import { handle as userHandle, handleAuthorize as userAuthorize } from "./modules/users";
                const app = backend();
                app.post("/a", handleAuthorize);
                app.post("/b", authHandle);
                app.post("/c", userHandle);
                app.post("/d", userAuthorize);
                export function run(): string {
                    return app.call(0, 0) + "," + app.call(1, 0) + "," + app.call(2, 0) + "," + app.call(3, 0);
                }
                """);

        Assert.Equal("2,1,100,200", await RunAsync(p, reversed));
    }

    [Fact]
    public async Task CircularImportsStillReportTs3003()
    {
        using var p = new Project()
            .Add("a.ts", """
                import { b } from "./b";
                export function a(): number { return b(); }
                """)
            .Add("b.ts", """
                import { a } from "./a";
                export function b(): number { return a(); }
                """)
            .Add("app.ts", "import { a } from \"./a\"; export function run(): string { return \"\" + a(); }");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => p.Builder().BuildAsync());
        Assert.Contains("Circular dependency", failure.Message);
    }

    [Fact]
    public async Task LinkedImageListsInitialisersInDependencyOrder()
    {
        using var p = new Project()
            .Add("zdep.ts", """
                function mk(): number { return 1; }
                export const A = mk();
                """)
            .Add("alpha.ts", """
                import { A } from "./zdep";
                export const B = A;
                """)
            .Add("app.ts", """
                import { B } from "./alpha";
                export function run(): string { return "" + B; }
                """);

        await using var runtime = await p.Builder().BuildAsync();
        var generation = runtime.ActiveGeneration!;
        Assert.Equal(new[] { "zdep", "alpha", "app" }, generation.ModuleInitOrder.ToArray());

        var linked = runtime.GetInstalledLinkedModule(generation);
        var order = linked.ModuleInitOrder!;
        int zdep = order.ToList().FindIndex(name => name.Contains("zdep", StringComparison.Ordinal));
        int alpha = order.ToList().FindIndex(name => name.Contains("alpha", StringComparison.Ordinal));
        Assert.InRange(zdep, 0, order.Count);
        Assert.True(zdep < alpha, string.Join(",", order));
    }

    [Fact]
    public async Task HotReloadKeepsDependencyOrder()
    {
        using var p = new Project()
            .Add("zdep.ts", """
                function mk(): number { return 42; }
                export const A = mk();
                """)
            .Add("alpha.ts", """
                import { A } from "./zdep";
                export const B = A;
                """)
            .Add("app.ts", """
                import { B } from "./alpha";
                export function run(): string { return "" + B; }
                """);

        await using var runtime = await p.Builder()
            .EnableHotReload()
            .ConfigureHotReload(o => o.DebounceInterval = Timeout.InfiniteTimeSpan)
            .BuildAsync();
        Assert.Equal("42", await runtime.InvokeAsync<string>("app", "run"));

        var errors = new List<string>();
        runtime.ReloadError += (_, args) => errors.Add(args.ErrorMessage);
        File.WriteAllText(p.PathOf("zdep.ts"), """
            function mk(): number { return 50; }
            export const A = mk();
            """);
        Assert.True(await runtime.ReloadAsync(p.PathOf("zdep.ts")), string.Join(Environment.NewLine, errors));
        Assert.Equal("50", await runtime.InvokeAsync<string>("app", "run"));

        // The edited module may also start importing a module that sorts after it.
        File.WriteAllText(p.PathOf("alpha.ts"), """
            import { A } from "./zdep";
            export const B = A + 1;
            """);
        Assert.True(await runtime.ReloadAsync(p.PathOf("alpha.ts")), string.Join(Environment.NewLine, errors));
        Assert.Equal("51", await runtime.InvokeAsync<string>("app", "run"));
    }

    private const string Framework = """
        export class Backend {
            paths: string[] = [];
            handlers: ((n: number) => number)[] = [];
            post(path: string, handler: (n: number) => number): void {
                this.paths.push(path);
                this.handlers.push(handler);
            }
            call(index: number, n: number): number { return this.handlers[index](n); }
        }
        export function backend(): Backend { return new Backend(); }
        """;
}
