using System.Globalization;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace GraphIntake;

public sealed record PriceNotice(string ProductCode, decimal Amount, DateOnly EffectiveDate, int Page);

public static class NoticeParser
{
    public static PriceNotice Parse(byte[] pdf)
    {
        if (!pdf.AsSpan().StartsWith("%PDF-"u8))
            throw new InvalidDataException("The attachment is not a PDF.");

        string text;
        try
        {
            using var document = PdfDocument.Open(pdf);
            if (document.NumberOfPages != 1)
                throw new InvalidDataException("The price notice must have one page.");
            text = ContentOrderTextExtractor.GetText(document.GetPage(1));
        }
        catch (Exception error) when (error is not InvalidDataException && error is not OutOfMemoryException)
        {
            throw new InvalidDataException("The PDF could not be read.", error);
        }

        var code = ReadField(text, "Product code", @"[A-Z]{2}-[0-9]{4}");
        var price = ReadField(text, "Price", @"AUD [0-9]{1,9}\.[0-9]{2}");
        var date = ReadField(text, "Effective date", @"[0-9]{4}-[0-9]{2}-[0-9]{2}");
        var amount = decimal.Parse(price.AsSpan(4), CultureInfo.InvariantCulture);
        if (amount <= 0)
            throw new InvalidDataException("The price must be positive.");

        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var effectiveDate))
            throw new InvalidDataException("The effective date is not a valid calendar date.");

        return new PriceNotice(code, amount, effectiveDate, 1);
    }

    private static string ReadField(string text, string field, string pattern)
    {
        var fields = Regex.Matches(text, $@"^{field}:[ \t]*([^\r\n]*)", RegexOptions.Multiline);
        if (fields.Count != 1 || !Regex.IsMatch(fields[0].Groups[1].Value.Trim(), $@"\A{pattern}\z"))
            throw new InvalidDataException($"Missing or invalid {field.ToLowerInvariant()}.");
        return fields[0].Groups[1].Value.Trim();
    }
}
