using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CsvHelper;
using CsvHelper.Configuration;

namespace Recon.Core;

public sealed record FileNotice(string BlobName, string Hash)
{
    public const int MaxBytes = 8 * 1024 * 1024;
    public const string Container = "inbox";
    public const string Queue = "ingestion";

    public (Side Side, FileFormat Format) Route()
    {
        if (string.IsNullOrWhiteSpace(BlobName) || BlobName.Length > 512 ||
            BlobName.Contains('/') || BlobName.Contains('\\'))
            throw new InputException("Expected a flat inbox blob name.");
        var side = BlobName.Split('-', 2)[0] switch
        {
            "internal" => Side.Internal,
            "external" => Side.External,
            _ => throw new InputException("File name must start with internal- or external-.")
        };
        if (!BlobName.Contains('-'))
            throw new InputException("File name must include a source prefix.");
        var format = Path.GetExtension(BlobName).ToLowerInvariant() switch
        {
            ".csv" => FileFormat.Csv,
            ".fw" => FileFormat.Fixed,
            ".json" => FileFormat.Json,
            ".fix" => FileFormat.Fix,
            _ => throw new InputException("Supported extensions are .csv, .fw, .json and .fix.")
        };
        return (side, format);
    }

    public static async Task<byte[]> ReadAsync(Stream stream, CancellationToken ct)
    {
        using var buffer = new MemoryStream();
        var block = new byte[65536];
        int count;
        while ((count = await stream.ReadAsync(block, ct)) != 0)
        {
            if (buffer.Length + count > MaxBytes)
                throw new InputException("File exceeds the 8 MiB inbox limit.");
            buffer.Write(block, 0, count);
        }
        return buffer.ToArray();
    }

    public static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
}

public sealed record FeedRow(int Line, string Raw, string[]? Values, string? Error = null);

public static class Feed
{
    private static readonly string[] Fields =
        ["kind", "id", "account", "security", "date", "quantity", "price", "settlement"];
    private static readonly int[] Widths = [1, 16, 12, 16, 10, 16, 16, 10];
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static IEnumerable<FeedRow> Parse(FileFormat format, byte[] bytes)
    {
        IReadOnlyList<FeedRow> AtFileLevel(string reason) => [new(0, "", null, reason)];
        string text;
        try
        {
            text = Utf8.GetString(bytes).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException)
        {
            return AtFileLevel("Invalid UTF-8.");
        }

        if (string.IsNullOrWhiteSpace(text))
            return AtFileLevel("File contains no records.");
        return format == FileFormat.Json ? ParseJson(text) : ParseLines(format, text);
    }

    private static IEnumerable<FeedRow> ParseLines(FileFormat format, string text)
    {
        using var reader = new StringReader(text);
        var line = 0;
        var hasRecord = false;
        if (format == FileFormat.Csv)
        {
            var header = reader.ReadLine()!;
            line++;
            if (!header.Split(',').Select(x => x.Trim()).SequenceEqual(Fields, StringComparer.OrdinalIgnoreCase))
            {
                yield return new(line, header, null, $"Expected CSV header {string.Join(',', Fields)}.");
                yield break;
            }
        }
        while (reader.ReadLine() is { } raw)
        {
            line++;
            if (string.IsNullOrWhiteSpace(raw))
                continue;
            hasRecord = true;
            yield return ParseLine(format, line, raw);
        }
        if (!hasRecord)
            yield return new(0, "", null, "File contains no records.");
    }

    private static FeedRow ParseLine(FileFormat format, int line, string raw)
    {
        try
        {
            var values = format switch
            {
                FileFormat.Csv => Csv(raw),
                FileFormat.Fixed => Fixed(raw),
                FileFormat.Fix => Fix(raw),
                _ => throw new InputException("Unknown line format.")
            };
            return new(line, raw, values);
        }
        catch (InputException ex)
        {
            return new(line, raw, null, ex.Message);
        }
        catch (CsvHelperException)
        {
            return new(line, raw, null, "Malformed CSV record.");
        }
    }

    private static string[] Csv(string raw)
    {
        using var parser = new CsvParser(new StringReader(raw), new CsvConfiguration(CultureInfo.InvariantCulture));
        if (!parser.Read() || parser.Record is not { Length: 8 } record)
            throw new InputException("CSV records must contain eight fields.");
        return record;
    }

    private static string[] Fixed(string raw)
    {
        if (raw.Length != Widths.Sum())
            throw new InputException("Fixed-width records must contain 97 characters.");
        var position = 0;
        return Widths.Select(width =>
        {
            var value = raw.Substring(position, width);
            position += width;
            return value;
        }).ToArray();
    }

    private static string[] Fix(string raw)
    {
        var tags = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var part in raw.Split(['|', '\u0001'], StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2 || !tags.TryAdd(pair[0], pair[1]))
                throw new InputException("FIX field is malformed or repeated.");
        }
        if (tags.GetValueOrDefault("35") != "8" || tags.GetValueOrDefault("150") != "F")
            throw new InputException("Expected FIX execution report 35=8 with 150=F.");
        return ["trade", .. new[] { "17", "1", "48", "75", "32", "31", "64" }
            .Select(tag => tags.GetValueOrDefault(tag) ?? throw new InputException($"Missing FIX tag {tag}."))];
    }

    private static IReadOnlyList<FeedRow> ParseJson(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return [new(0, text, null, "Expected a JSON array.")];
            var rows = new List<FeedRow>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                var line = rows.Count + 1;
                var raw = item.GetRawText();
                if (item.ValueKind != JsonValueKind.Object)
                {
                    rows.Add(new(line, raw, null, "Expected a JSON object."));
                    continue;
                }
                try
                {
                    var values = Fields.Select(field => JsonField(item, field)).ToArray();
                    rows.Add(new(line, raw, values));
                }
                catch (InvalidOperationException)
                {
                    // JsonDocument can defer validation of escaped Unicode until it decodes a property.
                    rows.Add(new(line, raw, null, "Invalid Unicode escape in JSON record."));
                }
            }
            return rows.Count == 0 ? [new(0, "", null, "File contains no records.")] : rows;
        }
        catch (JsonException)
        {
            return [new(0, text, null, "Invalid JSON document.")];
        }
    }

    private static string JsonField(JsonElement item, string field)
    {
        if (!item.TryGetProperty(field, out var value))
            return "";
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()!,
            JsonValueKind.Number => value.GetRawText(),
            _ => ""
        };
    }
}

public static class Mapping
{
    public const int CurrentVersion = 1;

    public static string Code(string? code, string field)
    {
        var value = code?.Trim().ToUpperInvariant();
        if (string.IsNullOrEmpty(value) || value.Length > 64 ||
            value.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-' or ':')))
            throw new InputException($"{field} must be a 1–64 character code (A–Z, 0–9, period, underscore, hyphen or colon).");
        return value;
    }

    public static BookRecord Normalize(int version, FeedRow row, Receipt receipt,
        Func<ReferenceKind, string, DateOnly, string> resolve) => version switch
        {
            1 => NormalizeV1(row, receipt, resolve),
            _ => throw new InputException("Unsupported mapping version.")
        };

    private static BookRecord NormalizeV1(FeedRow row, Receipt receipt,
        Func<ReferenceKind, string, DateOnly, string> resolve)
    {
        var v = row.Values!;
        var kind = v[0].Trim().ToUpperInvariant() switch
        {
            "T" or "TRADE" => RecordKind.Trade,
            "P" or "POSITION" => RecordKind.Position,
            _ => throw new InputException("kind must be trade or position.")
        };
        var date = Date(v[4], "date");
        return new()
        {
            ReceiptId = receipt.Id,
            Side = receipt.Side,
            Line = row.Line,
            Kind = kind,
            ExternalId = kind == RecordKind.Position ? "" : Code(v[1], "id"),
            BusinessDate = date,
            Account = resolve(ReferenceKind.Account, Code(v[2], "account"), date),
            Security = resolve(ReferenceKind.Security, Code(v[3], "security"), date),
            Quantity = Number(v[5], "quantity"),
            Price = Number(v[6], "price"),
            Settlement = Date(v[7], "settlement")
        };
    }

    private static DateOnly Date(string value, string field) =>
        DateOnly.TryParseExact(value.Trim(), ["yyyy-MM-dd", "yyyyMMdd"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date)
        ? date : throw new InputException($"{field} must be yyyy-MM-dd or yyyyMMdd.");

    private static decimal Number(string value, string field)
    {
        var text = value.AsSpan().Trim();
        var point = text.IndexOf('.');
        // TryParse can round excess significant digits before we inspect the decimal.
        var hasExcessPrecision = point >= 0 && text.Length > point + 7 &&
            text[(point + 7)..].ContainsAnyExcept('0');
        if (hasExcessPrecision ||
            !decimal.TryParse(text, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var number) ||
            decimal.Abs(number) >= 10_000_000_000_000m)
            throw new InputException($"{field} must fit decimal(19,6).");
        return number;
    }
}
