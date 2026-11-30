export function main() {
    return [
        Date.parse("1970"), Date.parse("1970-01"), Date.parse("1970T00:00Z"), Date.parse("1970-01T00:00Z"),
        Date.parse("2000-02-31"), Date.parse("2024-01-01T24:00:00.000Z"),
        Date.parse("2024-01-01T24:00:00.001Z"), Date.parse("2024-01-01T00:00:60Z"),
        Date.parse("-000000"), Date.parse("1970-01-01t00:00z"), Date.parse("1970-01-01T00:00:00.1Z"),
        Date.parse("1970-01-01T00:00+0000"), Date.parse("1970-01-01T00:00+24:00"),
        Date.parse(" 1970-01-01"), Date.parse(0), Date.parse(1970), Date.parse(1970n), Date.parse(-271821n),
        Date.parse(new Date(0).toISOString()), Date.parse("2024-01-01T12:00"), Date.parse("2024-07-01T12:00"),
        Date.parse("2024-03-10T02:30"), Date.parse("2024-11-03T01:30"),
        Date.parse("2024-04-07T01:45"), Date.parse("2024-10-06T02:15"),
        Date.parse("0000-01-01T00:00"), Date.parse("+010000-01-01T00:00"),
        Date.parse("0000-01-01"), Date.parse("+010000-01-01T00:00Z"),
        Date.parse("-271821-04-19T23:59:59.999-00:01"), Date.parse("+275760-09-13T00:00:00.001+00:01"),
        Date.parse("-271821-04-19T23:59:59.999Z"), Date.parse("+275760-09-13T00:00:00.001Z"),
        new Date("2024-03-10T02:30").getTime()
    ];
}
