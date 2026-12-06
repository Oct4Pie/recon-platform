using System.Text;
using Recon.Core;
using Xunit;

namespace Recon.Tests;

public sealed class FeedBoundaryTests
{
    private const string Header = "kind,id,account,security,date,quantity,price,settlement";

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task FileSizeLimitAppliesToBytesRead(int excessBytes)
    {
        var bytes = new byte[FileNotice.MaxBytes + excessBytes];
        bytes[FileNotice.MaxBytes - 1] = 0xff;
        using var stream = new MemoryStream(bytes);
        if (excessBytes == 0)
            Assert.Equal(bytes, await FileNotice.ReadAsync(stream, CancellationToken.None));
        else
            await Assert.ThrowsAsync<InputException>(() => FileNotice.ReadAsync(stream, CancellationToken.None));
    }

    [Fact]
    public void AFileWithInvalidUtf8CannotProduceAcceptedRows()
    {
        var bytes = Encoding.UTF8.GetBytes(Header + "\ntrade,T1,AC,SEC,20240229,1,2,20240301\n");
        var row = Assert.Single(Feed.Parse(FileFormat.Csv, [.. bytes, 0xc3, 0x28]));
        Assert.Equal(0, row.Line);
        Assert.Equal("Invalid UTF-8.", row.Error);
        Assert.Null(row.Values);
    }

    [Fact]
    public void CsvRecoversAfterBadRowWithoutShiftingPhysicalLineNumbers()
    {
        const string malformed = "trade,bad";
        var bytes = Encoding.UTF8.GetBytes($"\uFEFF{Header}\r\n{malformed}\r\n\r\ntrade,T1,AC,SEC,20240229,1,2,20240301");
        Assert.Collection(Feed.Parse(FileFormat.Csv, bytes),
            failure =>
            {
                Assert.Equal((2, malformed), (failure.Line, failure.Raw));
                Assert.NotNull(failure.Error);
            },
            success =>
            {
                Assert.Equal(4, success.Line);
                Assert.Equal("T1", Normalize(success).ExternalId);
            });
    }

    [Fact]
    public void JsonQuarantinesInvalidUnicodeAndKeepsOtherRows()
    {
        const string invalid = """{"id":"\uD800"}""";
        const string valid = """
            {"kind":"trade","id":"T1","account":"AC","security":"SEC","date":"20240301",
             "quantity":"1","price":"2","settlement":"20240301"}
            """;
        var bytes = Encoding.UTF8.GetBytes($"[{invalid},{valid}]");
        Assert.Collection(Feed.Parse(FileFormat.Json, bytes),
            failure => Assert.Equal((1, invalid, "Invalid Unicode escape in JSON record."),
                (failure.Line, failure.Raw, failure.Error)),
            success => Assert.Equal((2, "T1"), (success.Line, Normalize(success).ExternalId)));
    }

    [Fact]
    public void MappingPreservesSignedSqlEndpointsAndLeapDay()
    {
        var row = new FeedRow(7, "", [" position ", "", "ac", "sec", "2024-02-29",
            "-9999999999999.999999", "+9999999999999.999999000", "20240301"]);
        var result = Normalize(row);
        Assert.Equal((-9999999999999.999999m, 9999999999999.999999m), (result.Quantity, result.Price));
        Assert.Equal((new DateOnly(2024, 2, 29), new DateOnly(2024, 3, 1)), (result.BusinessDate, result.Settlement));
        Assert.Equal(("AC", "SEC", "", RecordKind.Position), (result.Account, result.Security, result.ExternalId, result.Kind));
    }

    [Theory]
    [InlineData("2023-02-29", "1", "date")]
    [InlineData("2024-02-29", "10000000000000", "quantity")]
    [InlineData("2024-02-29", "0.0000001", "quantity")]
    [InlineData("2024-02-29", "1,25", "quantity")]
    [InlineData("2024-02-29", "1e2", "quantity")]
    public void MappingRejectsInvalidBusinessDatesAndAmounts(string date, string quantity, string field)
    {
        var row = new FeedRow(1, "", ["trade", "T1", "AC", "SEC", date, quantity, "1", "20240301"]);
        Assert.StartsWith(field, Assert.Throws<InputException>(() => Normalize(row)).Message);
    }

    private static BookRecord Normalize(FeedRow row) =>
        Mapping.Normalize(Mapping.CurrentVersion, row, new Receipt { BlobName = "", Hash = "" }, (_, code, _) => code);
}
