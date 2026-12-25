using System.Globalization;
using System.Xml;

namespace ExusiAI.FileViewer.Core;

// Keep only compact, recognized formats. Never interpret a workbook's format code as a .NET format string.
internal sealed class XlsxNumberFormats
{
    private const int MaximumEntries = 65_536;
    private enum Kind
    {
        Raw, Fixed, Grouped, Percent, Padded, Date, DateMinute, DateSecond,
        HourMinute, HourSecond, MinuteSecond, Elapsed
    }

    private readonly record struct Format(Kind Kind, int Digits = 0);
    private readonly List<Format> styles = [];
    private readonly bool date1904;

    private XlsxNumberFormats(bool date1904) => this.date1904 = date1904;

    public static async Task<XlsxNumberFormats> ReadAsync(OpenXmlPackageGuard package, string? part,
        bool date1904, CancellationToken token)
    {
        var result = new XlsxNumberFormats(date1904);
        if (part is null) return result;
        using var reader = package.OpenOptionalXml(part);
        if (reader is null) return result;

        var custom = new Dictionary<uint, Format>();
        string? section = null;
        while (await reader.ReadAsync().ConfigureAwait(false))
        {
            token.ThrowIfCancellationRequested();
            if (reader.NodeType != XmlNodeType.Element) continue;
            if (reader.Depth == 1)
                section = reader.NamespaceURI == XlsxPackageReader.SpreadsheetNamespace ? reader.LocalName : null;
            if (reader.Depth != 2 || reader.NamespaceURI != XlsxPackageReader.SpreadsheetNamespace) continue;
            if (section == "numFmts" && reader.LocalName == "numFmt" &&
                uint.TryParse(reader.GetAttribute("numFmtId"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                if (custom.Count >= MaximumEntries)
                    throw new FileRejectedException("XLSX 自定义格式数量超过限制。");
                custom[id] = Parse(reader.GetAttribute("formatCode"));
            }
            else if (section == "cellXfs" && reader.LocalName == "xf")
            {
                if (result.styles.Count >= MaximumEntries)
                    throw new FileRejectedException("XLSX 单元格样式数量超过限制。");
                // Even an unsupported entry occupies a slot. Skipping it changes all subsequent indices.
                var format = default(Format);
                if (reader.GetAttribute("applyNumberFormat") is not ("false" or "0") &&
                    uint.TryParse(reader.GetAttribute("numFmtId"), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
                    format = custom.TryGetValue(index, out var defined) ? defined : BuiltIn(index);
                result.styles.Add(format);
            }
        }
        return result;
    }

    private static Format BuiltIn(uint id) => id switch
    {
        1 => new(Kind.Fixed),
        2 => new(Kind.Fixed, 2),
        3 => new(Kind.Grouped),
        4 => new(Kind.Grouped, 2),
        9 => new(Kind.Percent),
        10 => new(Kind.Percent, 2),
        14 or 15 => new(Kind.Date),
        18 or 20 => new(Kind.HourMinute),
        19 or 21 => new(Kind.HourSecond),
        22 => new(Kind.DateMinute),
        45 => new(Kind.MinuteSecond),
        46 => new(Kind.Elapsed),
        _ => default
    };

    private static Format Parse(string? code)
    {
        if (code is not { Length: > 0 and <= 64 }) return default;
        var normalized = code.ToLowerInvariant().Replace(@"\/", "/").Replace(@"\-", "-");
        switch (normalized)
        {
            case "h:mm": case "hh:mm": case "h:mm am/pm": return new(Kind.HourMinute);
            case "h:mm:ss": case "hh:mm:ss": case "h:mm:ss am/pm": return new(Kind.HourSecond);
            case "mm:ss": return new(Kind.MinuteSecond);
            case "[h]:mm:ss": case "[hh]:mm:ss": return new(Kind.Elapsed);
        }
        var split = normalized.IndexOf(' ');
        var date = split < 0 ? normalized : normalized[..split];
        if (date is "yyyy-mm-dd" or "yyyy-m-d" or "yyyy/mm/dd" or "yyyy/m/d" or "mm/dd/yyyy" or
            "m/d/yyyy" or "m/d/yy" or "dd/mm/yyyy" or "dd-mm-yyyy" or "yyyy年m月d日" or "yyyy年mm月dd日" or
            "yyyy\"年\"m\"月\"d\"日\"" or "yyyy\"年\"mm\"月\"dd\"日\"")
        {
            if (split < 0) return new(Kind.Date);
            return normalized[(split + 1)..] switch
            {
                "h:mm" or "hh:mm" => new(Kind.DateMinute),
                "h:mm:ss" or "hh:mm:ss" => new(Kind.DateSecond),
                _ => default
            };
        }

        var pattern = code.AsSpan();
        if (pattern.Length is > 1 and <= 20 && !pattern.ContainsAnyExcept('0'))
            return new(Kind.Padded, pattern.Length);
        var kind = Kind.Fixed;
        if (pattern[^1] == '%') { kind = Kind.Percent; pattern = pattern[..^1]; }
        else if (pattern.StartsWith("#,##", StringComparison.Ordinal)) { kind = Kind.Grouped; pattern = pattern[4..]; }
        if (pattern.SequenceEqual("0")) return new(kind);
        if (pattern.Length is >= 3 and <= 12 && pattern.StartsWith("0.", StringComparison.Ordinal)
            && !pattern[2..].ContainsAnyExcept('0'))
            return new(kind, pattern.Length - 2);
        return default;
    }

    public string Display(string raw, string? style)
    {
        if (styles.Count == 0 || raw.Length is 0 or > 64) return raw;
        var index = 0;
        if (style is not null && (!int.TryParse(style, NumberStyles.None, CultureInfo.InvariantCulture, out index)
            || (uint)index >= (uint)styles.Count)) return raw;
        var (kind, digits) = styles[index];
        if (kind == Kind.Raw ||
            !decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)) return raw;
        if (kind is Kind.Fixed or Kind.Grouped or Kind.Percent or Kind.Padded)
        {
            if (kind == Kind.Percent)
            {
                if (Math.Abs(number) > decimal.MaxValue / 100m) return raw;
                number *= 100m;
            }
            number = decimal.Round(number, kind == Kind.Padded ? 0 : digits, MidpointRounding.AwayFromZero);
            var format = kind switch
            {
                Kind.Grouped => $"N{digits}",
                Kind.Padded => new string('0', digits),
                _ => $"F{digits}"
            };
            return number.ToString(format, CultureInfo.InvariantCulture) + (kind == Kind.Percent ? "%" : "");
        }

        if (number is < 0 or >= 3_000_000) return raw;
        if (kind == Kind.Date) return Date((int)number) ?? raw;
        var minutePrecision = kind is Kind.HourMinute or Kind.DateMinute;
        // Hide seconds at minute precision. Normalize sub-millisecond serial noise first
        // so a stored 0.3333333333333333 still reads as 08:00, not 07:59.
        var seconds = minutePrecision
            ? (long)decimal.Round(number * 86_400_000m, 0, MidpointRounding.AwayFromZero) / 1000
            : (long)decimal.Round(number * 86_400m, 0, MidpointRounding.AwayFromZero);
        var hours = kind == Kind.Elapsed ? seconds / 3600 : seconds / 3600 % 24;
        var minutes = seconds / 60 % 60;
        var time = kind switch
        {
            Kind.MinuteSecond => FormattableString.Invariant($"{minutes:00}:{seconds % 60:00}"),
            Kind.HourMinute or Kind.DateMinute => FormattableString.Invariant($"{hours:00}:{minutes:00}"),
            _ => FormattableString.Invariant($"{hours:00}:{minutes:00}:{seconds % 60:00}")
        };
        if (kind is not (Kind.DateMinute or Kind.DateSecond)) return time;
        return Date((int)(seconds / 86_400)) is { } day ? $"{day} {time}" : raw;
    }

    private string? Date(int serial)
    {
        // The 1900 workbook calendar includes a compatibility-only leap day at serial 60.
        if (!date1904 && serial == 60) return "1900-02-29";
        if (!date1904 && serial == 0) return null;
        var epoch = date1904 ? new DateOnly(1904, 1, 1) : new DateOnly(1899, 12, 31);
        var days = !date1904 && serial > 60 ? serial - 1 : serial;
        return days > DateOnly.MaxValue.DayNumber - epoch.DayNumber
            ? null : epoch.AddDays(days).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}
