using System.Text;

namespace GraphDouble;

public static class FixturePdf
{
    public static byte[] Valid { get; } = Create("2027-01-01");
    public static byte[] Invalid { get; } = Create("2027-02-30");

    private static byte[] Create(string effectiveDate)
    {
        var text = """
            BT /F1 15 Tf 60 740 Td
            (Synthetic price notice) Tj
            0 -28 Td (Product code: PX-1042) Tj
            0 -22 Td (Price: AUD 12.40) Tj
            0 -22 Td (Effective date: DATE) Tj
            ET
            """.Replace("DATE", effectiveDate, StringComparison.Ordinal);
        string[] objects = [
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
            $"<< /Length {Encoding.ASCII.GetByteCount(text)} >>\nstream\n{text}\nendstream",
        ];

        var pdf = new StringBuilder("%PDF-1.4\n");
        var positions = new List<int>();
        for (var index = 0; index < objects.Length; index++)
        {
            positions.Add(pdf.Length);
            pdf.Append($"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        var xref = pdf.Length;
        pdf.Append($"xref\n0 {positions.Count + 1}\n0000000000 65535 f \n");
        foreach (var position in positions)
            pdf.Append($"{position:0000000000} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {positions.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
