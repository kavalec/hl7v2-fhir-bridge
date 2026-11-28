using System.Globalization;
using System.Text.RegularExpressions;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>
/// Converts v2 timestamps, <c>YYYY[MM[DD[HH[MM[SS[.S+]]]]]][+/-ZZZZ]</c>, to FHIR date and dateTime
/// strings, keeping the precision that was sent.
/// </summary>
public static partial class V2DateTime
{
    [GeneratedRegex(@"^(?<y>\d{4})(?<mo>\d{2})?(?<d>\d{2})?(?<h>\d{2})?(?<mi>\d{2})?(?<s>\d{2})?(?<f>\.\d+)?(?<z>[+-]\d{4})?$")]
    private static partial Regex Pattern();

    /// <summary>
    /// A FHIR dateTime string. A date-only value stays a date (YYYY, YYYY-MM or YYYY-MM-DD). A value with a
    /// time always gets seconds and an offset, because FHIR requires both: missing minutes and seconds
    /// become 00, and a missing offset comes from <paramref name="defaultZone"/> for that date, so DST is
    /// applied correctly. Returns null for empty or malformed input.
    /// </summary>
    public static string? ToFhirDateTime(string v2, TimeZoneInfo defaultZone)
    {
        if (!TryParse(v2, out var p)) return null;
        if (p.Hour is null) return FormatDate(p);

        var offset = p.Offset ?? defaultZone.GetUtcOffset(p.LocalDateTime);
        var fraction = p.Fraction ?? string.Empty;
        return string.Create(CultureInfo.InvariantCulture,
            $"{p.LocalDateTime:yyyy-MM-ddTHH:mm:ss}{fraction}{FormatOffset(offset)}");
    }

    /// <summary>
    /// A FHIR date string (for birthDate). Any time part is dropped. Returns null for empty or malformed input.
    /// </summary>
    public static string? ToFhirDate(string v2) =>
        TryParse(v2, out var p) ? FormatDate(p) : null;

    /// <summary>
    /// A FHIR instant, which needs a full time. Returns null when the value has no time part or is malformed.
    /// </summary>
    public static DateTimeOffset? ToInstant(string v2, TimeZoneInfo defaultZone)
    {
        if (!TryParse(v2, out var p) || p.Hour is null) return null;

        var local = p.LocalDateTime;
        if (p.Fraction is { } f)
        {
            // Ticks are 100ns, so keep up to 7 fractional digits.
            var digits = f[1..].PadRight(7, '0')[..7];
            local = local.AddTicks(long.Parse(digits, CultureInfo.InvariantCulture));
        }
        return new DateTimeOffset(local, p.Offset ?? defaultZone.GetUtcOffset(local));
    }

    private static string FormatDate(Parsed p) =>
        (p.Month, p.Day) switch
        {
            (null, _) => p.Year.ToString("D4", CultureInfo.InvariantCulture),
            (_, null) => string.Create(CultureInfo.InvariantCulture, $"{p.Year:D4}-{p.Month:D2}"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{p.Year:D4}-{p.Month:D2}-{p.Day:D2}"),
        };

    private static string FormatOffset(TimeSpan offset)
    {
        var sign = offset < TimeSpan.Zero ? '-' : '+';
        var abs = offset.Duration();
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{abs.Hours:D2}:{abs.Minutes:D2}");
    }

    private static bool TryParse(string v2, out Parsed parsed)
    {
        parsed = default;
        var m = Pattern().Match(v2.Trim());
        if (!m.Success) return false;

        static int? Num(Group g) => g.Success ? int.Parse(g.Value, CultureInfo.InvariantCulture) : null;

        var year = Num(m.Groups["y"])!.Value;
        var month = Num(m.Groups["mo"]);
        var day = Num(m.Groups["d"]);
        var hour = Num(m.Groups["h"]);
        var minute = Num(m.Groups["mi"]) ?? 0;
        var second = Num(m.Groups["s"]) ?? 0;

        // A time is only meaningful on a full date, and fractions only after seconds.
        if (hour is not null && day is null) return false;
        if (m.Groups["f"].Success && !m.Groups["s"].Success) return false;

        TimeSpan? offset = null;
        if (m.Groups["z"].Success)
        {
            var z = m.Groups["z"].Value;
            var hh = int.Parse(z.AsSpan(1, 2), CultureInfo.InvariantCulture);
            var mm = int.Parse(z.AsSpan(3, 2), CultureInfo.InvariantCulture);
            if (hh > 14 || mm > 59) return false;
            offset = new TimeSpan(hh, mm, 0) * (z[0] == '-' ? -1 : 1);
        }

        try
        {
            var local = new DateTime(year, month ?? 1, day ?? 1, hour ?? 0, minute, second, DateTimeKind.Unspecified);
            parsed = new Parsed(year, month, day, hour, local, m.Groups["f"].Success ? m.Groups["f"].Value : null, offset);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false; // e.g. month 13, Feb 30, hour 25
        }
    }

    private readonly record struct Parsed(
        int Year, int? Month, int? Day, int? Hour, DateTime LocalDateTime, string? Fraction, TimeSpan? Offset);
}
