using System.Security.Cryptography;
using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeDateLocalReaderTests
{
    private const string Main = """
        export function main(): any {
            const typed = new Date(-1);
            const value: any = typed;
            const f: any = typed.getMilliseconds;
            const result: any[] = [typed.getMilliseconds(),value["getMilliseconds"](),f === value.getMilliseconds];
            value.saved = f;
            let errors = "";
            try { f(value); } catch (e) { errors += (e as any).name; }
            const wrong: any = { saved: f };
            try { wrong.saved(value); } catch (e) { errors += (e as any).name; }
            value.setTime(11);
            let order = "";
            const read: any = () => { order += "R"; return value; };
            const key: any = () => { order += "K"; return "getMilliseconds"; };
            const arg: any = () => { order += "A"; value.getMilliseconds = () => 77; return 0; };
            const early = read()[key()](arg());
            const own = typed.getMilliseconds();
            value.getMilliseconds = 0;
            let masked = "";
            try { typed.getMilliseconds(); } catch (e) { masked = (e as any).name; }
            const empty: any = null;
            return [result,errors,early,own,typeof typed.getMilliseconds,masked,order,value.saved?.(),
                empty?.[key()](arg()), order, new Date("invalid").getTimezoneOffset()];
        }
        """;

    [Fact]
    public async Task DateLocalReaders_KeepSelectedReceiverIdentityMaskingAndLiveSlot()
    {
        using var sources = new Sources();
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(sources.Add("main", Main)).BuildAsync();
        const string expected = """[[999,999,true],"TypeErrorTypeError",11,77,"number","TypeError","RKA",11,undefined,"RKA",NaN]""";
        Assert.Equal(expected, Show(runtime.Invoke("main")));
        Assert.Equal(expected, Show(runtime.Invoke("main")));
        Assert.Equal(expected, Show(new TypeSharp.VM.Interpreter.Interpreter().Execute(
            Seal(runtime.GetInstalledLinkedModule(runtime.ActiveGeneration!)), "main")));
    }

    [Fact]
    public async Task DateLocalReaders_RequireRealBoundDeclarationAndKeepAnnexBFenced()
    {
        foreach (var (source, name) in new[] { ("Date.getFullYear()", "getFullYear"), ("new Date(0).getYear()", "getYear") })
        {
            using var sources = new Sources();
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => new TypeSharpRuntimeBuilder()
                .AddSourceFile(sources.Add("fail", $"export function main(): any {{ return {source}; }}")).BuildAsync());
            Assert.Contains($"No member '{name}'", exception.Message);
        }
    }

    private const string Mixed = """
        import {makeOldBuiltin} from "./old-builtin.ts";
        import {Date as Foreign} from "./foreign.ts";
        function call(d: any): any { return d.getMilliseconds(); }
        function value(d: any): any { return typeof d["getMilliseconds"]; }
        export function forward(): any {
            const foreign = new Foreign(31);
            const fresh = new Date(23);
            const old: any = makeOldBuiltin();
            const a: any[] = [call(foreign),call(fresh),call(old),value(foreign),value(fresh),value(old),foreign.getMilliseconds()];
            old.keep = (fresh as any).getMilliseconds;
            return [a,old.keep(),old["keep"]?.(),old.getTime(),fresh.getMilliseconds()];
        }
        export function backward(): any {
            const foreign = new Foreign(31);
            const fresh = new Date(23);
            const old: any = makeOldBuiltin();
            const a: any[] = [call(fresh),call(old),call(foreign),value(fresh),value(old),value(foreign),foreign.getMilliseconds()];
            old.keep = (fresh as any).getMilliseconds;
            return [a,old.keep(),old["keep"]?.(),old.getTime(),fresh.getMilliseconds()];
        }
        """;

    [Fact]
    public async Task DateLocalReaders_MixedImagesKeepManagedCompetitionInBothSiteOrders()
    {
        using var sources = new Sources();
        string foreign = sources.Add("foreign", "export class Date { getMilliseconds(): number { return 66; } }");
        string historical = sources.Add("old-builtin", File.ReadAllText(HistoricalSource()));
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(foreign).AddSourceFile(historical)
            .AddSourceFile(sources.Add("consumer", Mixed)).BuildAsync();

        // In freshly built source, the old producer function actually uses
        // proven construction. The imported custom Date is still ambiguous.
        Assert.Equal("""[[66,23,11,"undefined","function","function",66],11,11,11,23]""", Show(runtime.Invoke("forward")));
        Assert.Equal("""[[23,11,66,"function","function","undefined",66],11,11,11,23]""", Show(runtime.Invoke("backward")));
        var restored = ReplaceWithHistorical(runtime.ActiveGeneration!);
        const string forward = """[[66,23,66,"undefined","function","undefined",66],11,11,11,23]""";
        const string backward = """[[23,66,66,"function","undefined","undefined",66],11,11,11,23]""";
        for (int run = 0; run < 2; run++)
        {
            Assert.Equal(forward, Show(runtime.ExecuteWithGeneration(restored, "forward", null)));
            Assert.Equal(backward, Show(runtime.ExecuteWithGeneration(restored, "backward", null)));
        }
        var image = Seal(runtime.GetInstalledLinkedModule(restored));
        foreach (var reversed in new[] { false, true })
        {
            var vm = new TypeSharp.VM.Interpreter.Interpreter();
            Assert.Equal(reversed ? backward : forward, Show(vm.Execute(image, reversed ? "backward" : "forward")));
            Assert.Equal(reversed ? forward : backward, Show(vm.Execute(image, reversed ? "forward" : "backward")));
        }
    }

    [Fact]
    public async Task DateLocalReaders_ReadGenuineHistoricalSlotWithoutMakingItMutable()
    {
        using var sources = new Sources();
        await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(sources.Add("old-builtin", File.ReadAllText(HistoricalSource()))).AddSourceFile(sources.Add("consumer", """
            import {makeOldBuiltin} from "./old-builtin.ts";
            export function main(): any {
                const old: any = makeOldBuiltin();
                const copy = new Date(old);
                old.saved = (copy as any).getMilliseconds;
                return [old.getMilliseconds(),old["getMilliseconds"](),old.getMilliseconds?.(),old.getMilliseconds(...[]),
                    old.saved(),old.getTime(),old.getUTCMilliseconds(),typeof old.setTime,copy.setTime(19),
                    copy.getMilliseconds(),old.getMilliseconds()];
            }
            """)).BuildAsync();
        var restored = ReplaceWithHistorical(runtime.ActiveGeneration!);
        var image = Seal(runtime.GetInstalledLinkedModule(restored));
        const string expected = """[11,11,11,11,11,11,11,"undefined",19,19,11]""";
        for (int iteration = 0; iteration < 2; iteration++)
        {
            Assert.Equal(expected, Show(runtime.ExecuteWithGeneration(restored, "main", null)));
            Assert.Equal(expected, Show(new TypeSharp.VM.Interpreter.Interpreter().Execute(image, "main")));
        }
    }

    private static string HistoricalSource() => Path.Combine(AppContext.BaseDirectory,
        "Fixtures", "NativeDateMutators", "old-builtin.ts");

    private static RuntimeGeneration ReplaceWithHistorical(RuntimeGeneration generation)
    {
        var historical = File.ReadAllBytes(Path.ChangeExtension(HistoricalSource(), ".stock.tsc"));
        Assert.Equal("4dc9b9464c53739dc9ef1609da38f082e8d307c1a2e7207335d390c17b2741d6",
            Convert.ToHexString(SHA256.HashData(historical)).ToLowerInvariant());
        return new RuntimeGeneration(generation.Id + 1, generation.Modules.ToDictionary(pair => pair.Key, pair =>
        {
            var module = pair.Value;
            var image = Path.GetFileName(module.FilePath) == "old-builtin.ts" ? Replay(historical) : Seal(module.Bytecode);
            return new TsModule(module.Name, module.FilePath, image, generation.Id + 1);
        }));
    }

    private static BytecodeModule Seal(BytecodeModule module)
    {
        using var bytes = new MemoryStream();
        BytecodeSerializer.Serialize(bytes, module);
        return Replay(bytes.ToArray());
    }

    private static BytecodeModule Replay(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        var module = BytecodeSerializer.Deserialize(input);
        Assert.Equal(input.Length, input.Position);
        using var output = new MemoryStream();
        BytecodeSerializer.Serialize(output, module);
        Assert.Equal(bytes, output.ToArray());
        return module;
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue a => "[" + string.Join(",", Enumerable.Range(0, a.Value.Count).Select(i => Show(a.Value.Get(i)))) + "]",
        TsStringValue s => System.Text.Json.JsonSerializer.Serialize(s.Value),
        TsBoolValue b => b.Value ? "true" : "false",
        TsVoid => "undefined",
        _ => value?.ToString() ?? "<null CLR>"
    };

    private sealed class Sources : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("ts-date-local-");
        internal string Add(string name, string text)
        {
            string path = Path.Combine(_folder.FullName, name + ".ts");
            File.WriteAllText(path, text);
            return path;
        }
        public void Dispose() => _folder.Delete(recursive: true);
    }
}
