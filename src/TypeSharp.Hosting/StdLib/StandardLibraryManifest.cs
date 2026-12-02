namespace TypeSharp.Hosting.StdLib;

public enum StandardCapabilityStatus
{
    Supported,
    Partial,
    Unsupported
}

public sealed record StandardLibraryCapability(
    string Name,
    string Signature,
    StandardCapabilityStatus Status,
    string Semantics,
    string Limits,
    IReadOnlyList<string> Tests);

public static class StandardLibraryManifest
{
    public const string Version = "tsnet-stdlib-2026.07";

    public static IReadOnlyList<StandardLibraryCapability> Capabilities { get; } =
    [
        new(
            "IterableProtocol",
            "for...of, spread, Array.from",
            StandardCapabilityStatus.Supported,
            "Arrays, strings, Uint8Array, Set, Map and array-like objects are materialized through one shared iterable policy. Map iteration yields [key, value] pairs; Set iteration yields values.",
            "Symbol.iterator objects are not exposed as first-class user values yet; the VM consumes the declared protocol internally.",
            ["ForOf_ConsumesArrayLikeRuntimeObjectsThroughSharedIterablePolicy", "ArrayFrom_UsesSharedIterablePolicyAndMapper", "Spread_UsesSharedIterablePolicy"]),
        new(
            "Map",
            "Map<K,V>: size, set, get, has, delete, clear, keys, values, entries, forEach",
            StandardCapabilityStatus.Supported,
            "Keys use SameValueZero equality; insertion order is stable; updating an existing key does not move it. forEach uses the live ordered collection, so deletions before visitation are skipped and additions before completion can be visited.",
            "WeakMap, Symbol.iterator as a user-visible method and custom iterator closing are outside this capability.",
            ["Map_SupportsTypedLookupMutationAndSameValueZeroKeys", "Map_PreservesInsertionOrderAndUsesSameValueZero", "Map_ForEach_UsesLiveOrderedCollection"]),
        new(
            "UriFunctions",
            "encodeURIComponent, encodeURI, decodeURIComponent, decodeURI, URIError",
            StandardCapabilityStatus.Supported,
            "ECMA-262 semantics: UTF-8 percent encoding with uppercase hex, lone surrogates and malformed or invalid UTF-8 sequences throw URIError (name URIError, message URI malformed); decodeURI keeps escapes of reserved characters. Arguments are converted with ToString. A user function with the same name shadows the builtin.",
            "escape and unescape are not provided; instanceof URIError works like for the other builtin errors (RT-12).",
            ["EncodeComponent", "DecodeMalformedIsUriError", "UserDeclarationsShadowBuiltins"]),
        new(
            "URLSearchParams",
            "URLSearchParams: constructor(string|record|pairs|URLSearchParams), size, append, delete, get, getAll, has, set, sort, toString, forEach, keys, values, entries, for-of and spread",
            StandardCapabilityStatus.Supported,
            "WHATWG application/x-www-form-urlencoded parsing (plus as space, lossy UTF-8 percent decoding, no throw) and serialization (lone surrogates become U+FFFD). sort is stable by UTF-16 code unit. forEach is live; keys, values and entries return snapshot arrays; for-of and spread yield [name, value] arrays. Arguments are converted with ToString. A user class with the same name shadows the builtin.",
            "Live iterator objects, Symbol.iterator as a user-visible method and URL are outside this capability.",
            ["ParseAndAccessors", "ForOfAndSpread", "UserClassNamedUrlSearchParamsWins"]),
        new(
            "Set",
            "Set<T>: size, add, has, delete, clear, keys, values, entries, forEach",
            StandardCapabilityStatus.Supported,
            "Values use SameValueZero equality; insertion order is stable; duplicates are ignored. keys and values are equivalent; entries yields [value, value]. forEach uses the live ordered collection.",
            "WeakSet, Symbol.iterator as a user-visible method and custom iterator closing are outside this capability.",
            ["Set_SupportsTypedMembershipMutationAndSize", "Set_PreservesInsertionOrderAndUsesSameValueZero", "Set_ForEach_UsesLiveOrderedCollection"]),
        new(
            "Date",
            "Date: constructor(), constructor(timestamp|string|utc components), Date.now, Date.parse, Date.UTC, getTime, valueOf, toISOString, getUTCFullYear, getUTCMonth(), getUTCDate(), getUTCDay(), getUTCHours(), getUTCMinutes(), getUTCSeconds(), getUTCMilliseconds(), getFullYear(), getMonth(), getDate(), getDay(), getHours(), getMinutes(), getSeconds(), getMilliseconds(), getTimezoneOffset(), setTime, setUTCFullYear, setUTCMonth, setUTCDate, setUTCHours, setUTCMinutes, setUTCSeconds, setUTCMilliseconds, setFullYear, setMonth, setDate, setHours, setMinutes, setSeconds, setMilliseconds",
            StandardCapabilityStatus.Supported,
            "Timestamps are integral UTC milliseconds in the inclusive range ±8,640,000,000,000,000. Component constructors and zone-less constructor ISO times use UTC. Date.now samples the UTC wall clock on every call. Date.UTC converts up to seven components, normalizes with proleptic Gregorian arithmetic in binary64, and clips once. Date.parse converts the first argument to text and accepts canonical ISO date/time; date-only is UTC, explicit offsets are applied before clipping, and zone-less date-times use the host timezone with earlier-instants for overlaps and pre-transition offsets for gaps. Invalid timestamps produce NaN in numeric methods and a catchable RangeError (Invalid Date) in toISOString. Valid ISO output uses signed six-digit years outside 0000–9999. getUTCFullYear returns the UTC year or NaN if invalid. getUTCMonth returns the zero-based UTC month (January 0 through December 11), or NaN if invalid. getUTCDate returns the UTC day of the month (1 through 31), or NaN if invalid. getUTCDay returns the UTC weekday (Sunday 0 through Saturday 6), or NaN if invalid. getUTCHours returns the UTC hour (0 through 23), or NaN if invalid. getUTCMinutes returns the UTC minute (0 through 59), or NaN if invalid. getUTCSeconds returns the UTC second (0 through 59), or NaN if invalid. getUTCMilliseconds returns the millisecond within the UTC second (0 through 999), or NaN if invalid. The nine local readers observe the stored UTC instant with the host's forward timezone offset; getTimezoneOffset returns UTC minus local in minutes (positive zero for UTC). Historical offsets follow host data. Beyond CLR's UTC range, only zones with no adjustment rules project their fixed offset; ruleful zones return NaN for all nine without invalidating the Date. Local projection does not clip again. Annex B getYear and setYear are not supported. The fifteen setters require a genuine Date receiver originating from a proven builtin construction and return clipped UTC milliseconds or NaN. Values allocated by older cached constructor sites retain the existing slot and read behavior; copy them with the current builtin new Date(value) to obtain a mutation-eligible independent Date. The UTC setters sample the timestamp after argument expressions but before numeric coercion. Missing optional parts reuse that sample; explicit undefined becomes NaN. setUTCFullYear can repair an invalid Date using the UTC epoch as its seed; the other UTC setters never write from an invalid sample. The seven local setters use host local fields, choose the earlier overlap instant and use the pre-transition offset in gaps. Invalid setFullYear uses a civil epoch seed. Outside an equivalent UTC zone, local setter projected seed, normalized civil value, and UTC inverse require CLR years 0001–9999; a domain miss returns NaN. Host rule resolution is bounded, not broad timezone database conformance. The lower boundary month (April -271821) alone admits its first day as a civil calculation seed outside the clip range; the stored range is unchanged.",
            "Static selection requires bare lexical builtin Date; the selected functions can be detached and called without a receiver. No constructor aliases, computed or optional-receiver selection, static mutation, method metadata, legacy Date.parse heuristics or prototype reflection. Date.UTC limits normalized civil seed years to -271821 through 275760. Zone-less Date.parse in non-UTC hosts requires local civil years 0001–9999; UTC, explicit offsets and date-only retain the full clip range. Scalar setter conversion supports ordinary represented primitives and numeric-hint object/Date hooks (scalar BigInt throws); represented arrays and Uint8Array use the existing metered Date join. Symbols, custom array primitive hooks and host-specific numeric conversion are outside this capability.",
            ["Date_GetTime_ReturnsUnixMilliseconds", "Date_SupportsUtcTimestampIsoAndInvalidSemantics", "GetUtcFullYear_ReturnsNativeUtcYearAndInvalidNaN", "GetUtcMonth_ReturnsZeroBasedUtcMonth", "GetUtcDate_ReturnsOneBasedUtcDayAndInvalidNaN", "GetUtcDay_ReturnsZeroBasedUtcWeekdayAndInvalidNaN", "GetUtcHours_ReturnsHourOfStoredUtcInstant", "GetUtcMinutes_ReturnsMinuteOfStoredUtcInstant", "GetUtcSeconds_ReturnsSecondOfStoredUtcInstant", "GetUtcMilliseconds_ReturnsMillisecondOfStoredUtcInstant", "DateMutators_MatchRepresentedScriptSemantics", "DateMutators_ColdWarmAndReloadKeepReceiverAndLiveSlot", "DateMutators_LoadHistoricalProducersWithoutGuessingOrigin", "DateStatics_MatchSupportedSource", "DateStatics_LinkRoundTripAndSampleSavedClock", "DateStatics_PreserveLexicalScopes", "DateLocalReaders_KeepSelectedReceiverIdentityMaskingAndLiveSlot", "DateLocalReaders_MixedImagesKeepManagedCompetitionInBothSiteOrders", "DateLocalReaders_ReadGenuineHistoricalSlotWithoutMakingItMutable"]),
        new(
            "ArrayStringMathNumberUint8ArrayRegExp",
            "Existing declared methods, plus literal-backed RegExp metadata, test, lastIndex and ordinary exec",
            StandardCapabilityStatus.Partial,
            "The runtime exposes the existing declared members for these types. RegExp literals support metadata, test, and ordinary exec with unnamed positional and optional captures. Global and sticky operations share a per-value lastIndex. Exec accepts string or undefined input and scalar cursor conversion. Host Regex and Test remain stateless.",
            "This is not a full lib.es2020 implementation. RegExp construction, named exec captures, general RegExp reflection and full Unicode flag semantics are not supported.",
            ["Existing conformance tests", "RegExpNativeSurfaceTests"]),
        new(
            "ObjectJsonErrorPromiseProxyReflectWeakIntl",
            "Not declared as a supported standard surface",
            StandardCapabilityStatus.Unsupported,
            "These APIs must not be treated as generally available until semantics, limits and tests are designed.",
            "Promise microtasks, JSON host-object isolation, RegExp beyond supported literal operations, Proxy/Reflect/Weak collections and Intl remain outside the supported template.",
            [])
    ];

    public static StandardLibraryCapability? Find(string name) =>
        Capabilities.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));
}
