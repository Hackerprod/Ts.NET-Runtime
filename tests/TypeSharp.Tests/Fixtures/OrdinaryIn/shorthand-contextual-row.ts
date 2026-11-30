export function main(): any {
    const type = 1, from = 2, as = 3, of = 4, match = 5, get = 6, set = 7, abstract = 8;
    const bool = 9, int8 = 10, uint8 = 11, int16 = 12, uint16 = 13, int32 = 14, uint32 = 15;
    const int64 = 16, uint64 = 17, float32 = 18, float64 = 19, decimal = 20, bigint = 21;
    const boolean = 22, string = 23, bytes = 24, datetime = 25, guid = 26, number = 27, any = 28;
    const keys = ["type", "from", "as", "of", "match", "get", "set", "abstract",
        "bool", "int8", "uint8", "int16", "uint16", "int32", "uint32", "int64", "uint64",
        "float32", "float64", "decimal", "bigint", "boolean", "string", "bytes", "datetime", "guid", "number", "any", "From"];
    let count = 0;
    for (const k of keys) {
        if (k in {type, from, as, of, match, get, set, abstract, bool, int8, uint8, int16, uint16,
            int32, uint32, int64, uint64, float32, float64, decimal, bigint, boolean, string, bytes,
            datetime, guid, number, any}) count += 1;
    }
    return count;
}
