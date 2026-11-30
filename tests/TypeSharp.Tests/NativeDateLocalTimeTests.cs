using System.Globalization;
using TypeSharp.VM.Interpreter;
using Xunit;

namespace TypeSharp.Tests;

public sealed class NativeDateLocalTimeTests
{
    [Theory]
    [InlineData("Pacific/Apia", "2011-12-29T23:59:59.999Z", 1325239199999)]
    [InlineData("Pacific/Apia", "2011-12-30T00:00Z", 1325239200000)]
    [InlineData("Pacific/Apia", "2011-12-30T12:30Z", 1325284200000)]
    [InlineData("Pacific/Apia", "2011-12-30T23:59:59.999Z", 1325325599999)]
    [InlineData("Pacific/Apia", "2011-12-31T00:00Z", 1325239200000)]
    [InlineData("America/Los_Angeles", "2024-03-10T02:30Z", 1710066600000)]
    [InlineData("America/Los_Angeles", "2024-11-03T01:30Z", 1730622600000)]
    [InlineData("Australia/Lord_Howe", "2024-04-07T01:45Z", 1712414700000)]
    [InlineData("Australia/Lord_Howe", "2024-10-06T02:15Z", 1728143100000)]
    [InlineData("Australia/Lord_Howe", "2037-10-04T02:15Z", 2138197500000)]
    [InlineData("Etc/GMT-14", "0001-01-01T00:00Z", -62135647200000)]
    [InlineData("Etc/GMT+12", "9999-12-31T23:59:59.999Z", 253402343999999)]
    public void DateStatics_ResolveActualUtcTimeline(string zoneId, string encodedCivil, long expected)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        long civil = DateTimeOffset.Parse(encodedCivil, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();
        Assert.Equal(expected, DateLocalTime.Resolve(zone, civil, () => { }));
    }
}
