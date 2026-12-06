using Recon.Core;
using Xunit;

namespace Recon.Tests;

public sealed class DecimalPrecisionTests
{
    [Theory]
    [InlineData("1.00000000000000000000000000001")]
    [InlineData("-0.00000000000000000000000000001")]
    [InlineData("9999999999999.99999900000000000001")]
    public void AmountsBelowSqlScaleCannotBeSilentlyRounded(string quantity)
    {
        var row = new FeedRow(1, "", ["trade", "T1", "A", "S", "2024-02-29", quantity, "1", "2024-03-01"]);
        var receipt = new Receipt { BlobName = "", Hash = "" };

        var error = Assert.Throws<InputException>(() =>
            Mapping.Normalize(Mapping.CurrentVersion, row, receipt, (_, code, _) => code));
        Assert.Contains("quantity", error.Message);
    }
}
