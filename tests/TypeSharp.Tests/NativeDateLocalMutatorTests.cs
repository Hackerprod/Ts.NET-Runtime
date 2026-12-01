using System.Security.Cryptography;
using TypeSharp.Hosting;
using TypeSharp.Runtime.Generations;
using TypeSharp.Runtime.Modules;
using TypeSharp.VM.Bytecode;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeDateLocalMutatorTests
{
    private static bool NewYork => TimeZoneInfo.Local.Id == "America/New_York";

    [Fact]
    public async Task SetDateUsesLocalCalendarAndPreservesAlias()
    {
        await Equal(NewYork
            ? """[1705378333456,1705378333456,"2024-01-16T04:12:13.456Z",23,12,13,456,1704082333456,8,1705324953444]"""
            : """[1705291933456,1705291933456,"2024-01-15T04:12:13.456Z",4,12,13,456,1703995933456,12,1705321353444]""", """
            const typed = new Date("2024-01-31T04:12:13.456Z");
            const alias: any = typed;
            const result = typed.setDate(15);
            const zero = new Date("2024-01-31T04:12:13.456Z");
            const summer = new Date("2024-07-15T12:22:33.444Z");
            return [result,alias.getTime(),typed.toISOString(),typed.getHours(),typed.getMinutes(),
                typed.getSeconds(),typed.getMilliseconds(),zero.setDate(0.9),summer.getHours(),summer.setMonth(0)];
            """);
        if (!NewYork)
            await Equal("\"2026:3:1767398400000:2026-01-03T00:00:00.000Z\"", """
                const d = new Date(2026,0,2);
                d.setDate(3);
                return String(d.getFullYear()) + ":" + String(d.getDate()) + ":" +
                    String(Date.UTC(2026,0,3)) + ":" + d.toISOString();
                """);
    }

    [Fact]
    public async Task AllSevenTypedErasedSettersShareOrdinaryRollover()
    {
        var calls = new (string Name, string Args, long Utc, long Ny)[]
        {
            ("setDate", "0.9", 1703995933456, 1704082333456),
            ("setMonth", "1", 1709352733456, 1709352733456),
            ("setFullYear", "2025", 1738296733456, 1738296733456),
            ("setHours", "27", 1706757133456, 1706688733456),
            ("setMinutes", "-1", 1706673553456, 1706673553456),
            ("setSeconds", "61", 1706674381456, 1706674381456),
            ("setMilliseconds", "-1", 1706674332999, 1706674332999)
        };
        foreach (var (name, args, utc, ny) in calls)
        {
            long expected = NewYork ? ny : utc;
            await Equal($"""[{expected},{expected},{expected},{expected},{expected},{expected},"function",NaN,NaN]""", $$"""
                const a = new Date("2024-01-31T04:12:13.456Z");
                const b: any = new Date(a);
                const c: any = new Date(a);
                const key: any = "{{name}}";
                const x = a.{{name}}({{args}});
                const y = b[key]({{args}});
                const z = c.{{name}}({{args}});
                const result: any[] = [x,y,z,a.getTime(),b.getTime(),c.getTime(),typeof b[key],
                    a.setMonth(1,undefined),b.setSeconds(1,undefined)];
                return result;
                """);
        }
    }

    [Fact]
    public async Task SetDateHandlesGapAndOverlapWithLocalFields()
    {
        await Equal(NewYork
            ? "[1710055800000,3,1730611800000,1,1730611800000,1730615400000]"
            : "[1710055800000,7,1730611800000,5,1730615400000,1730615400000]", """
            const gap = new Date("2024-03-09T07:30:00Z");
            const overlap = new Date("2024-11-02T05:30:00Z");
            const later = new Date("2024-11-03T06:30:00Z");
            const utc = new Date(later);
            return [gap.setDate(10),gap.getHours(),overlap.setDate(3),overlap.getHours(),
                later.setDate(3),utc.setUTCDate(3)];
            """);
    }

    [Fact]
    public async Task NativeAndManagedSetDateKeepIndependentDispatch()
    {
        const string consumer = """
            import {makeOldBuiltin} from "./old-builtin.ts";
            import {Date as Foreign, managed} from "./foreign.ts";
            function first(d: any): any { return d.setDate(3); }
            function second(d: any): any { return d.setDate(3); }
            export function main(): any {
                const fresh: any = new Date("2024-01-01T14:00:00Z");
                const foreign = new Foreign();
                const old: any = makeOldBuiltin();
                const copy: any = new Date(old);
                const dispatch = [first(foreign),first(fresh),first(old),second(fresh),second(old),second(foreign),managed()];
                const intrinsic: any = fresh.setDate;
                const reader: any = fresh.getDate;
                let errors = "";
                try { intrinsic(2); } catch (e) { errors += (e as any).name; }
                try { reader(); } catch (e) { errors += (e as any).name; }
                const oldType = typeof old.setDate;
                old.borrowed = intrinsic;
                try { old.borrowed(2); } catch (e) { errors += (e as any).name; }
                copy.borrowed = intrinsic;
                copy.borrowed(2);
                fresh.setDate = (n: number) => 21 + n;
                const change: any = () => { fresh.setDate = () => 77; return 2; };
                const selected = fresh.setDate(change());
                return [dispatch,selected,fresh.setDate(),errors,old.getTime(),old.getMilliseconds(),
                    oldType,typeof copy.setDate,copy.getDate()];
            }
            """;
        var folder = Directory.CreateTempSubdirectory("date-local-dispatch-");
        try
        {
            string path = Path.Combine(folder.FullName, "consumer.ts");
            string foreign = Path.Combine(folder.FullName, "foreign.ts");
            string old = Path.Combine(folder.FullName, "old-builtin.ts");
            string fixture = Path.Combine(AppContext.BaseDirectory,"Fixtures","NativeDateMutators","old-builtin.ts");
            File.WriteAllText(path, consumer);
            File.WriteAllText(foreign, """
                export class Date { setDate(n: number): number { return 70 + n; } }
                export function managed(): number { return new Date().setDate(8); }
                """);
            File.Copy(fixture, old);
            await using var runtime = await new TypeSharpRuntimeBuilder()
                .AddSourceFile(path).AddSourceFile(foreign).AddSourceFile(old).BuildAsync();
            byte[] bytes = File.ReadAllBytes(Path.ChangeExtension(fixture, ".stock.tsc"));
            Assert.Equal("4dc9b9464c53739dc9ef1609da38f082e8d307c1a2e7207335d390c17b2741d6",
                Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
            using var image = new MemoryStream(bytes);
            var historic = BytecodeSerializer.Deserialize(image);
            Assert.Equal(image.Length, image.Position);
            var active = runtime.ActiveGeneration!;
            var restored = new RuntimeGeneration(active.Id + 1, active.Modules.ToDictionary(pair => pair.Key, pair =>
            {
                var m = pair.Value;
                return new TsModule(m.Name, m.FilePath, Path.GetFileName(m.FilePath) == "old-builtin.ts" ? historic : m.Bytecode, active.Id + 1);
            }));
            for (int i = 0; i < 2; ++i)
                Assert.Equal("""[[73,1704290400000,73,1704290400000,73,73,78],23,77,"TypeErrorTypeErrorTypeError",11,11,"undefined","function",2]""",
                    Show(runtime.ExecuteWithGeneration(restored, "main", null)));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task Equal(string expected, string body)
    {
        var folder = Directory.CreateTempSubdirectory("date-local-setter-");
        try
        {
            string source = Path.Combine(folder.FullName, "main.ts");
            File.WriteAllText(source, "export function main(): any { " + body + " }");
            await using var runtime = await new TypeSharpRuntimeBuilder().AddSourceFile(source).BuildAsync();
            Assert.Equal(expected, Show(runtime.Invoke("main")));
        }
        finally { folder.Delete(recursive: true); }
    }

    private static string Show(TsValue? value) => value switch
    {
        TsArrayValue array => "[" + string.Join(",", Enumerable.Range(0, array.Value.Count).Select(i => Show(array.Value.Get(i)))) + "]",
        TsStringValue text => System.Text.Json.JsonSerializer.Serialize(text.Value),
        _ => value?.ToString() ?? "<null CLR>"
    };
}
