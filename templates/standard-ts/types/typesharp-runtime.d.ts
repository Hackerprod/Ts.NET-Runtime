// TypeSharp runtime declarations.
//
// This file is intentionally self-contained and is used with `noLib: true`.
// Do not add `lib: ["ES2020"]`: every declared API here must correspond to
// the runtime capability manifest and a VM/binder implementation.

interface Object {}
interface Function {}
interface CallableFunction extends Function {}
interface NewableFunction extends Function {}
interface IArguments extends ArrayLike<unknown> {}
interface String {}
interface Boolean {}
interface Number {}
interface RegExp {
    lastIndex: number;
    test(input?: unknown): boolean;
    exec(input?: string): RegExpExecArray | null;
}

interface RegExpExecArray {
    readonly [n: number]: string | undefined;
    readonly length: number;
    readonly index: number;
    readonly input: string;
    readonly groups: undefined;
}

interface ArrayLike<T> {
    readonly length: number;
    readonly [n: number]: T;
}

type Record<K extends string | number | symbol, T> = {
    [P in K]: T;
};

interface Array<T> {
    length: number;
    [n: number]: T;
    push(...items: T[]): number;
    pop(): T | undefined;
    shift(): T | undefined;
    unshift(...items: T[]): number;
    slice(start?: number, end?: number): T[];
    indexOf(searchElement: T, fromIndex?: number): number;
    includes(searchElement: T, fromIndex?: number): boolean;
    join(separator?: string): string;
    reverse(): T[];
    concat(...items: T[][]): T[];
    map<U>(callback: (value: T, index: number, array: T[]) => U): U[];
    filter(callback: (value: T, index: number, array: T[]) => boolean): T[];
    forEach(callback: (value: T, index: number, array: T[]) => void): void;
    reduce<U>(callback: (accumulator: U, value: T, index: number, array: T[]) => U, initialValue: U): U;
    some(callback: (value: T, index: number, array: T[]) => boolean): boolean;
    every(callback: (value: T, index: number, array: T[]) => boolean): boolean;
    find(callback: (value: T, index: number, array: T[]) => boolean): T | undefined;
    findIndex(callback: (value: T, index: number, array: T[]) => boolean): number;
    sort(compareFn?: (a: T, b: T) => number): T[];
    flatMap<U>(callback: (value: T, index: number, array: T[]) => U | U[]): U[];
}

interface ReadonlyArray<T> extends ArrayLike<T> {
    readonly [n: number]: T;
    slice(start?: number, end?: number): T[];
    indexOf(searchElement: T, fromIndex?: number): number;
    includes(searchElement: T, fromIndex?: number): boolean;
    join(separator?: string): string;
    map<U>(callback: (value: T, index: number, array: readonly T[]) => U): U[];
    filter(callback: (value: T, index: number, array: readonly T[]) => boolean): T[];
    forEach(callback: (value: T, index: number, array: readonly T[]) => void): void;
    some(callback: (value: T, index: number, array: readonly T[]) => boolean): boolean;
    every(callback: (value: T, index: number, array: readonly T[]) => boolean): boolean;
    find(callback: (value: T, index: number, array: readonly T[]) => boolean): T | undefined;
    findIndex(callback: (value: T, index: number, array: readonly T[]) => boolean): number;
}

interface ArrayConstructor {
    new <T = unknown>(...items: T[]): T[];
    from<T>(source: ArrayLike<T> | readonly T[]): T[];
    from<T, U>(source: ArrayLike<T> | readonly T[], mapFn: (value: T, index: number) => U): U[];
}
declare const Array: ArrayConstructor;

interface String {
    readonly length: number;
    charAt(index: number): string;
    codePointAt(position: number): number | undefined;
    at(index: number): string | undefined;
    includes(searchString: string, position?: number): boolean;
    startsWith(searchString: string, position?: number): boolean;
    endsWith(searchString: string, endPosition?: number): boolean;
    slice(start?: number, end?: number): string;
    substring(start: number, end?: number): string;
    toLowerCase(): string;
    toUpperCase(): string;
    trim(): string;
    trimStart(): string;
    trimEnd(): string;
    split(separator: string): string[];
    replace(searchValue: string, replaceValue: string): string;
}

interface Math {
    abs(x: number): number;
    floor(x: number): number;
    ceil(x: number): number;
    round(x: number): number;
    trunc(x: number): number;
    sqrt(x: number): number;
    cbrt(x: number): number;
    pow(x: number, y: number): number;
    log(x: number): number;
    log2(x: number): number;
    log10(x: number): number;
    exp(x: number): number;
    sign(x: number): number;
    sin(x: number): number;
    cos(x: number): number;
    fround(x: number): number;
    clz32(x: number): number;
    imul(x: number, y: number): number;
    acos(x: number): number;
    acosh(x: number): number;
    asin(x: number): number;
    asinh(x: number): number;
    sinh(x: number): number;
    cosh(x: number): number;
    tan(x: number): number;
    atan(x: number): number;
    atan2(y: number, x: number): number;
    atanh(x: number): number;
    tanh(x: number): number;
    random(): number;
    min(...values: number[]): number;
    max(...values: number[]): number;
}
declare const Math: Math;

interface NumberConstructor {
    (value?: unknown, ...ignored: unknown[]): number;
    readonly MAX_SAFE_INTEGER: number;
    readonly MIN_SAFE_INTEGER: number;
    readonly MAX_VALUE: number;
    readonly MIN_VALUE: number;
    readonly EPSILON: number;
    readonly POSITIVE_INFINITY: number;
    readonly NEGATIVE_INFINITY: number;
    isFinite(value?: unknown, ...ignored: unknown[]): boolean;
    isNaN(value?: unknown, ...ignored: unknown[]): boolean;
    isInteger(value?: unknown, ...ignored: unknown[]): boolean;
    isSafeInteger(value?: unknown, ...ignored: unknown[]): boolean;
    parseInt(value?: unknown, radix?: unknown, ...ignored: unknown[]): number;
    parseFloat(value?: unknown, ...ignored: unknown[]): number;
}
declare const Number: NumberConstructor;

interface Console {
    log(...values: unknown[]): void;
    warn(...values: unknown[]): void;
    error(...values: unknown[]): void;
}
declare const console: Console;

interface Uint8Array extends ArrayLike<number> {
    readonly length: number;
    readonly byteLength: number;
    slice(start?: number, end?: number): Uint8Array;
    subarray(start?: number, end?: number): Uint8Array;
    set(source: Uint8Array | number[], offset?: number): void;
    reverse(): Uint8Array;
    toReversed(): Uint8Array;
    at(index: number): number | undefined;
    includes(searchElement: number, fromIndex?: number): boolean;
    indexOf(searchElement: number, fromIndex?: number): number;
    lastIndexOf(searchElement: number, fromIndex?: number): number;
    fill(value: number, start?: number, end?: number): Uint8Array;
    copyWithin(target: number, start: number, end?: number): Uint8Array;
    with(index: number, value: number): Uint8Array;
}
interface Uint8ArrayConstructor {
    new (length: number): Uint8Array;
    new (source: Uint8Array | number[]): Uint8Array;
}
declare const Uint8Array: Uint8ArrayConstructor;

interface Map<K, V> {
    readonly size: number;
    set(key: K, value: V): this;
    get(key: K): V | undefined;
    has(key: K): boolean;
    delete(key: K): boolean;
    clear(): void;
    keys(): K[];
    values(): V[];
    entries(): [K, V][];
    forEach(callback: (value: V, key: K, map: Map<K, V>) => void): void;
}
interface MapConstructor {
    new <K, V>(entries?: readonly (readonly [K, V])[] | null): Map<K, V>;
}
declare const Map: MapConstructor;

interface Set<T> {
    readonly size: number;
    add(value: T): this;
    has(value: T): boolean;
    delete(value: T): boolean;
    clear(): void;
    keys(): T[];
    values(): T[];
    entries(): [T, T][];
    forEach(callback: (value: T, key: T, set: Set<T>) => void, thisArg?: any): void;
}
/** Native Set also accepts the runtime's own generator values. */
interface SetConstructor {
    new (values: string): Set<string>;
    new (values: Uint8Array): Set<number>;
    new <K, V>(values: Map<K, V>): Set<[K, V]>;
    new <T>(values?: readonly T[] | Set<T> | null): Set<T>;
}
declare const Set: SetConstructor;

interface Date {
    getTime(): number;
    valueOf(): number;
    toISOString(): string;
    getUTCFullYear(): number;
    getUTCMonth(): number;
    getUTCDate(): number;
    getUTCDay(): number;
    getUTCHours(): number;
    getUTCMinutes(): number;
    getUTCSeconds(): number;
    getUTCMilliseconds(): number;
    getFullYear(): number;
    getMonth(): number;
    getDate(): number;
    getDay(): number;
    getHours(): number;
    getMinutes(): number;
    getSeconds(): number;
    getMilliseconds(): number;
    getTimezoneOffset(): number;
    setTime(time: number): number;
    setUTCFullYear(year: number, month?: number, date?: number): number;
    setUTCMonth(month: number, date?: number): number;
    setUTCDate(date: number): number;
    setUTCHours(hour: number, min?: number, sec?: number, ms?: number): number;
    setUTCMinutes(min: number, sec?: number, ms?: number): number;
    setUTCSeconds(sec: number, ms?: number): number;
    setUTCMilliseconds(ms: number): number;
}
interface DateConstructor {
    new (): Date;
    new (timestamp: number): Date;
    new (value: string): Date;
    new (year: number, month: number, date?: number, hours?: number, minutes?: number, seconds?: number, ms?: number): Date;
}
declare const Date: DateConstructor;

declare function parseInt(value: string, radix?: number): number;
declare function parseFloat(value: string): number;
declare function isNaN(value: unknown): boolean;
declare function isFinite(value: unknown): boolean;
declare function String(value?: unknown): string;
declare function Boolean(value?: unknown): boolean;
declare function BigInt(value: string | number | bigint | boolean): bigint;

declare type RuntimeJsonPrimitive = string | number | boolean | bigint | null;
declare type RuntimeJsonValue =
    | RuntimeJsonPrimitive
    | Uint8Array
    | readonly RuntimeJsonValue[]
    | { readonly [key: string]: RuntimeJsonValue };

declare module "@runtime/host" {
    export type HostPrimitive = string | number | boolean | bigint | null;
    export type HostValue =
        HostPrimitive | Uint8Array | readonly HostValue[] | { readonly [key: string]: HostValue };

    export interface HostCallOptions {
        readonly timeoutMs?: number;
    }

    export interface Capabilities {}

    export type CapabilityName = keyof Capabilities & string;

    export function has(name: string): boolean;
    export function capability<TName extends CapabilityName>(name: TName): Capabilities[TName];
    export function capability<TApi extends object = Record<string, unknown>>(name: string): TApi;
    export function call<TResult = unknown>(
        capabilityName: string,
        operationName: string,
        args?: readonly HostValue[],
        options?: HostCallOptions
    ): TResult;
}

// Ordinary construction and direct primitive-string UTF-8 encoding only.
interface TextEncoder {
    encode(): Uint8Array;
    encode(input: string): Uint8Array;
}
declare const TextEncoder: { new (): TextEncoder };

// URI component functions (ECMA-262). Malformed input throws URIError.
declare function encodeURIComponent(value: string | number | boolean): string;
declare function encodeURI(value: string | number | boolean): string;
declare function decodeURIComponent(value: string | number | boolean): string;
declare function decodeURI(value: string | number | boolean): string;
interface URIError {
    name: string;
    message: string;
}
declare const URIError: { new (message?: string): URIError };

// WHATWG URLSearchParams. keys/values/entries return snapshot arrays, not live iterators;
// forEach is live. for-of and spread over a URLSearchParams yield [name, value] pairs.
// Iterate with `for (const e of params)` and e[0] / e[1].
interface URLSearchParams {
    readonly size: number;
    append(name: string, value: string): void;
    delete(name: string, value?: string): void;
    get(name: string): string | null;
    getAll(name: string): string[];
    has(name: string, value?: string): boolean;
    set(name: string, value: string): void;
    sort(): void;
    toString(): string;
    forEach(callback: (value: string, key: string, parent: URLSearchParams) => void): void;
    keys(): string[];
    values(): string[];
    entries(): [string, string][];
}
declare const URLSearchParams: {
    new (init?: string | Record<string, string> | readonly (readonly [string, string])[] | URLSearchParams): URLSearchParams;
};
