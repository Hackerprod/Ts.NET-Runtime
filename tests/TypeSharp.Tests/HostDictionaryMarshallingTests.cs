using System.Dynamic;
using TypeSharp.Hosting;
using TypeSharp.Interop.HostExports;
using TypeSharp.Interop.Marshalling;
using TypeSharp.Runtime.Collections;
using TypeSharp.VM.Memory;
using Xunit;

namespace TypeSharp.Tests;

// RT-13-e: string-keyed host dictionaries become plain script objects of their entries behind an
// opt-in builder option (default off); POCOs and every other host object stay property bags.
public sealed class HostDictionaryMarshallingTests
{
    private sealed class Item
    {
        public int Id { get; set; } = 1;
        public string Name { get; set; } = "n";
    }

    private sealed class Holder
    {
        public Dictionary<string, object?> Inner { get; } = new() { ["k"] = 1 };
        public string Label => "holder";
    }

    private sealed class Service
    {
        [TsExport("makeDict")]
        public Dictionary<string, object?> MakeDict() => new() { ["b"] = 1, ["a"] = "x" };

        [TsExport("makeItem")]
        public Item MakeItem() => new();
    }

    private static Dictionary<string, TsValue> FieldsOf(TsValue value, string typeName)
    {
        var obj = Assert.IsType<TsObjectValue>(value).Value;
        Assert.Equal(typeName, obj.TypeName);
        return obj.Fields;
    }

    [Fact]
    public void DefaultKeepsTheClrPropertyBagForDictionaries()
    {
        var fields = FieldsOf(Marshaller.FromManaged(new Dictionary<string, object?> { ["b"] = 1 }), "Dictionary`2");
        Assert.Contains("Count", fields.Keys);
        Assert.Contains("Keys", fields.Keys);
        Assert.DoesNotContain("b", fields.Keys);
        Assert.Contains("Count", FieldsOf(Marshaller.FromManaged(new Dictionary<string, object?>(), MarshalOptions.Default), "Dictionary`2").Keys);
    }

    [Fact]
    public void OptionTurnsStringKeyedDictionariesIntoPlainObjectsInEnumerationOrder()
    {
        var options = MarshalOptions.DictionariesAsObjects;
        var dictionary = new Dictionary<string, object?> { ["b"] = 1, ["2"] = null, ["a"] = "x", ["1"] = 2.5, ["private:hidden"] = 9 };
        var fields = FieldsOf(Marshaller.FromManaged(dictionary, options), "Object");
        Assert.Equal(["b", "2", "a", "1"], fields.Keys.ToArray());
        Assert.Same(TsValue.Null, fields["2"]);
        Assert.Equal("x", Assert.IsType<TsStringValue>(fields["a"]).Value);

        FieldsOf(Marshaller.FromManaged(new SortedDictionary<string, int> { ["z"] = 1, ["y"] = 2 }, options), "Object");
        var readOnly = FieldsOf(Marshaller.FromManaged((IReadOnlyDictionary<string, int>)new Dictionary<string, int> { ["q"] = 1 }, options), "Object");
        Assert.Equal(["q"], readOnly.Keys.ToArray());
        dynamic expando = new ExpandoObject();
        expando.name = "e";
        Assert.Equal(["name"], FieldsOf(Marshaller.FromManaged((object)expando, options), "Object").Keys.ToArray());
        var runtime = new TsDictionary<string, int>();
        runtime.Set("one", 1);
        Assert.Equal(["one"], FieldsOf(Marshaller.FromManaged(runtime, options), "Object").Keys.ToArray());
        var nested = FieldsOf(Marshaller.FromManaged(new Dictionary<string, object?> { ["inner"] = new Dictionary<string, int> { ["x"] = 1 } }, options), "Object");
        Assert.Equal(["x"], FieldsOf(nested["inner"], "Object").Keys.ToArray());
    }

    [Fact]
    public void NonStringKeysAndPocosKeepTheirPropertyBag()
    {
        var options = MarshalOptions.DictionariesAsObjects;
        Assert.Contains("Count", FieldsOf(Marshaller.FromManaged(new Dictionary<int, string> { [1] = "a" }, options), "Dictionary`2").Keys);
        var item = FieldsOf(Marshaller.FromManaged(new Item(), options), "Item");
        Assert.Equal(["Id", "Name"], item.Keys.ToArray());
        // A dictionary property of a POCO is converted; the POCO itself is still a bag.
        var holder = FieldsOf(Marshaller.FromManaged(new Holder(), options), "Holder");
        Assert.Equal(["Inner", "Label"], holder.Keys.ToArray());
        Assert.Equal(["k"], FieldsOf(holder["Inner"], "Object").Keys.ToArray());
        var plain = FieldsOf(Marshaller.FromManaged(new Holder()), "Holder");
        Assert.Contains("Count", FieldsOf(plain["Inner"], "Dictionary`2").Keys);
    }

    [Fact]
    public async Task ScriptsEnumerateAHostDictionaryLikeAnObject()
    {
        var dir = Directory.CreateTempSubdirectory("host-dict-");
        try
        {
            File.WriteAllText(Path.Combine(dir.FullName, "app.ts"), """
                export function viaCustom(): string {
                    const o: any = customDict();
                    const parts: any[] = [Object.keys(o), Object.entries(o), o.a === "x", o.b, Object.values(o), Object.hasOwn(o, "a"), "Count" in o];
                    return JSON.stringify(parts);
                }
                export function numeric(): string {
                    const o: any = numericDict();
                    return JSON.stringify(Object.keys(o)) + "|" + JSON.stringify(Object.entries(o));
                }
                export function viaService(): string {
                    const o: any = makeDict();
                    return JSON.stringify(Object.keys(o)) + "|" + o.a;
                }
                export function pocoBag(): string {
                    const o: any = makeItem();
                    return JSON.stringify(Object.keys(o)) + "|" + o.Name;
                }
                """);
            var enabled = new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName).HostDictionariesAsObjects();
            enabled.RegisterHostFunction("h", "customDict", _ =>
                Marshaller.FromManaged(new Dictionary<string, object?> { ["b"] = 1, ["a"] = "x" }, enabled.MarshalOptions));
            enabled.RegisterHostFunction("h", "numericDict", _ =>
                Marshaller.FromManaged(new Dictionary<string, object?> { ["b"] = 1, ["2"] = "two", ["1"] = "one" }, enabled.MarshalOptions));
            enabled.AddHostService("svc", new Service());
            await using var on = await enabled.BuildAsync();
            Assert.Equal("""[["b","a"],[["b",1],["a","x"]],true,1,[1,"x"],true,false]""", await on.InvokeAsync<string>("app", "viaCustom"));
            Assert.Equal("""["1","2","b"]|[["1","one"],["2","two"],["b",1]]""", await on.InvokeAsync<string>("app", "numeric"));
            Assert.Equal("""["b","a"]|x""", await on.InvokeAsync<string>("app", "viaService"));
            Assert.Equal("""["Id","Name"]|n""", await on.InvokeAsync<string>("app", "pocoBag"));

            var disabled = new TypeSharpRuntimeBuilder().AddSourceDirectory(dir.FullName).HostDictionariesAsObjects(false);
            disabled.RegisterHostFunction("h", "customDict", _ =>
                Marshaller.FromManaged(new Dictionary<string, object?> { ["b"] = 1 }, disabled.MarshalOptions));
            disabled.RegisterHostFunction("h", "numericDict", _ => TsValue.Null);
            disabled.AddHostService("svc", new Service());
            await using var off = await disabled.BuildAsync();
            Assert.Contains("Count", await off.InvokeAsync<string>("app", "viaService")); // today's CLR property bag
            Assert.Equal("""["Id","Name"]|n""", await off.InvokeAsync<string>("app", "pocoBag"));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
