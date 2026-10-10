namespace Koukei.Data.Services;

internal static class FileFactPrecision
{
    // DateTimeOffsetToBinaryConverter stores UTC timestamps in 100-microsecond units.
    // Compare file facts at the same precision before deciding that content changed.
    public static DateTimeOffset Normalize(DateTimeOffset value) =>
        new(value.UtcTicks / 1000 * 1000, TimeSpan.Zero);
}
