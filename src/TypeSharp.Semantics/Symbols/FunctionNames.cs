namespace TypeSharp.Semantics.Symbols;

// Naming of emitted functions. Local functions (arrows and nested declarations
// outside the global scope) are emitted as
// "$local_<file>@<line>_<col>@<name>" so equal source names in different scopes
// do not collide; the multi-module linker may add a "$module_<module>_" prefix.
public static class FunctionNames
{
    public const string LocalPrefix = "$local_";

    // The name as written in source for diagnostics and "[function X]" text.
    // Names that are not local-function names are returned unchanged.
    public static string DisplayName(string emittedName)
    {
        int start = emittedName.LastIndexOf(LocalPrefix, StringComparison.Ordinal);
        if (start < 0) return emittedName;
        int first = emittedName.IndexOf('@', start + LocalPrefix.Length);
        if (first < 0) return emittedName;
        int second = emittedName.IndexOf('@', first + 1);
        if (second < 0 || second == emittedName.Length - 1) return emittedName;
        return emittedName.Substring(second + 1);
    }
}
