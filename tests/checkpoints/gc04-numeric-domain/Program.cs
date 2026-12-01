using System.Reflection;
using System.Runtime.Loader;
using TypeSharp.Hosting;
using TypeSharp.VM.Memory;

if (args.Length != 3) throw new ArgumentException("engine source mode");
string engine = Path.GetFullPath(args[0]);
var seen = new HashSet<string>(StringComparer.Ordinal);
AssemblyLoadContext.Default.Resolving += (ctx, name) =>
    name.Name?.StartsWith("TypeSharp.", StringComparison.Ordinal) == true
        ? ctx.LoadFromAssemblyPath(Path.Combine(engine, name.Name + ".dll")) : null;
AppDomain.CurrentDomain.AssemblyLoad += (_, e) =>
{
    var a = e.LoadedAssembly;
    if (a.GetName().Name is not string name || !name.StartsWith("TypeSharp.", StringComparison.Ordinal)) return;
    if (a.Location != Path.Combine(engine, name + ".dll")) throw new InvalidOperationException(a.Location);
    if (seen.Add(name))
        Console.WriteLine($"ASSEMBLY\t{name}\t{a.Location}\t{a.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}");
};
await Run(args[1], args[2]);

static async Task Run(string source, string mode)
{
    var api = typeof(TsValue).Assembly.GetType("TypeSharp.VM.Memory.TsJsonValue");
    var parse = api?.GetMethod("Parse", BindingFlags.Public | BindingFlags.Static, null, [typeof(string)], null);
    Console.WriteLine($"PUBLIC_API\t{(parse is not null).ToString().ToLowerInvariant()}");
    if (mode == "absent")
    {
        if (parse is not null) throw new InvalidOperationException("unexpected stock API");
        return;
    }
    var builder = new TypeSharpRuntimeBuilder().AddSourceFile(Path.GetFullPath(source));
    builder.RegisterHostFunction("fixture", "readFixed", _ => TsValue.FromInt64(2147483648L));
    builder.RegisterHostFunction("fixture", "readUnsigned", _ => TsValue.FromUInt64(2147483648UL));
    if (mode == "projection")
    {
        if (parse is null || parse.ReturnType != typeof(TsValue))
            throw new InvalidOperationException("candidate must provide documented signature");
        var asJson = parse.CreateDelegate<Func<string, TsValue>>();
        builder.RegisterHostFunction("fixture", "getJson", a => asJson(((TsStringValue)a[0]).Value));
    }
    else if (mode != "compiler") throw new ArgumentException(mode);

    await using var runtime = await builder.BuildAsync();
    if (runtime.Invoke("cases") is not TsObjectValue result) throw new InvalidOperationException("result object missing");
    foreach (var (name, value) in result.Value.Fields)
    {
        if (value is not TsBoolValue b) throw new InvalidOperationException(name);
        Console.WriteLine($"CASE\t{Path.GetFileName(source)}\t{name}\t{b.Value.ToString().ToLowerInvariant()}");
    }
}
