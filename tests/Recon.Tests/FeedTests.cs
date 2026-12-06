using System.Text;
using Recon.Core;
using Xunit;

namespace Recon.Tests;

public sealed class FeedTests
{
    [Theory]
    [InlineData(FileFormat.Csv, "kind,id,account,security,date,quantity,price,settlement\ntrade,\"T1\",AC,SEC,2026-12-04,12.5,7,2026-12-06")]
    [InlineData(FileFormat.Json, """[{"kind":"trade","id":"T1","account":"AC","security":"SEC","date":"2026-12-04","quantity":12.5,"price":7,"settlement":"2026-12-06"}]""")]
    [InlineData(FileFormat.Fix, "35=8|150=F|17=T1|1=AC|48=SEC|75=20261204|32=12.5|31=7|64=20261206|")]
    [InlineData(FileFormat.Fixed, null)]
    public void AllFormatsNormalizeToSameTrade(FileFormat format, string? contents)
    {
        contents ??= $"{"T",1}{"T1",-16}{"AC",-12}{"SEC",-16}{"2026-12-04",10}{"12.5",16}{"7",16}{"2026-12-06",10}";
        var row = Assert.Single(Feed.Parse(format, Encoding.UTF8.GetBytes(contents)));
        Assert.Null(row.Error);
        var record = Mapping.Normalize(1, row, new Receipt { BlobName = "", Hash = "", MappingVersion = 1 },
            (kind, code, _) => $"{kind}:{code}");
        Assert.Equal(RecordKind.Trade, record.Kind);
        Assert.Equal("T1", record.ExternalId);
        Assert.Equal("Account:AC", record.Account);
        Assert.Equal("Security:SEC", record.Security);
        Assert.Equal(new DateOnly(2026, 12, 4), record.BusinessDate);
        Assert.Equal(new DateOnly(2026, 12, 6), record.Settlement);
        Assert.Equal(12.5m, record.Quantity);
        Assert.Equal(7m, record.Price);
    }

    [Theory]
    [InlineData(FileFormat.Csv, "invalid header", 1)]
    [InlineData(FileFormat.Fixed, "short", 1)]
    [InlineData(FileFormat.Json, "{", 0)]
    [InlineData(FileFormat.Json, "[null]", 1)]
    [InlineData(FileFormat.Fix, "35=8|35=8", 1)]
    public void BadRowsRetainLineAndReason(FileFormat format, string source, int line)
    {
        var row = Assert.Single(Feed.Parse(format, Encoding.UTF8.GetBytes(source)));
        Assert.Equal(line, row.Line);
        Assert.False(string.IsNullOrWhiteSpace(row.Error));
        Assert.Null(row.Values);
    }
}
