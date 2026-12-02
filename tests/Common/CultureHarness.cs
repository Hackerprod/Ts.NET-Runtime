using System.Globalization;
using System.Runtime.CompilerServices;

namespace TypeSharp.TestHarness;

// Opt-in regression net for culture leaks: RT33_CULTURE=sv-SE dotnet test tests/TypeSharp.VM.Tests
// With the variable unset this does nothing.
internal static class ForcedCulture
{
    [ModuleInitializer]
    internal static void Apply()
    {
        var name = Environment.GetEnvironmentVariable("RT33_CULTURE");
        if (string.IsNullOrEmpty(name)) return;
        var culture = CultureInfo.GetCultureInfo(name);
        CultureInfo.DefaultThreadCurrentCulture = culture;
        CultureInfo.DefaultThreadCurrentUICulture = culture;
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;
    }
}
