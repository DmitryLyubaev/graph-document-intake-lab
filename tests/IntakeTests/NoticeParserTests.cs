using GraphDouble;
using GraphIntake;
using Xunit;

namespace IntakeTests;

public sealed class NoticeParserTests
{
    [Fact]
    public void ReadsTheActualSyntheticPdf()
    {
        var notice = NoticeParser.Parse(FixturePdf.Valid);

        Assert.Equal(new PriceNotice("PX-1042", 12.40m, new DateOnly(2027, 1, 1), 1), notice);
    }

    [Fact]
    public void RejectsInvalidEffectiveDate()
    {
        var error = Assert.Throws<InvalidDataException>(() => NoticeParser.Parse(FixturePdf.Invalid));

        Assert.Contains("effective date", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RejectsInvalidPdf()
    {
        var error = Assert.Throws<InvalidDataException>(() => NoticeParser.Parse("not a PDF"u8.ToArray()));

        Assert.Contains("PDF", error.Message);
    }
}
