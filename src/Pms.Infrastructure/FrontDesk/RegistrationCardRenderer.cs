using Pms.Application.Features.FrontDesk;
using Pms.Infrastructure.Billing;

namespace Pms.Infrastructure.FrontDesk;

/// <summary>The registration card (doc 1(a)): stay, guests, terms and a signature line, on one A4 page with the in-house PDF writer.</summary>
internal sealed class RegistrationCardRenderer : IFrontDeskPdfRenderer
{
    private const float Left = 40f, Right = 555f;

    public byte[] RenderRegistrationCard(RegistrationCard c)
    {
        var pdf = new SimplePdf();
        pdf.NewPage();
        float y = 50;
        pdf.Text(Left, y, SimplePdf.Fit(c.PropertyName, 330, 15, true), 15, bold: true);
        pdf.Text(Right, y, "REGISTRATION CARD", 13, bold: true, align: SimplePdf.Align.Right);
        y += 16;
        if (c.PropertyAddress is { } a) pdf.Text(Left, y, SimplePdf.Fit(a, 330, 8), 8);
        pdf.Text(Right, y, c.ConfirmationNumber, 10, bold: true, align: SimplePdf.Align.Right);
        y += 12;
        if (c.PropertyPhone is { } p) pdf.Text(Left, y, p, 8);
        y += 8;
        pdf.Line(Left, y, Right, y, 1f);
        y += 20;

        void Row(string label, string? value)
        {
            pdf.Text(Left, y, label, 9, bold: true);
            pdf.Text(150, y, SimplePdf.Fit(value ?? "", Right - 150, 9), 9);
            y += 14;
        }
        Row("Arrival", $"{c.Arrival:ddd dd MMM yyyy}");
        Row("Departure", $"{c.Departure:ddd dd MMM yyyy}");
        Row("Nights", c.Nights.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Row("Room", c.Rooms);
        Row("Rate", c.Rate);
        if (c.Company is { } company) Row("Company", company);
        y += 10;

        pdf.Text(Left, y, "Guests", 11, bold: true);
        y += 6;
        pdf.Line(Left, y, Right, y);
        y += 14;
        pdf.Text(Left, y, "Name", 8, bold: true);
        pdf.Text(210, y, "Address", 8, bold: true);
        pdf.Text(390, y, "Nationality", 8, bold: true);
        pdf.Text(450, y, "Document", 8, bold: true);
        y += 12;
        foreach (var g in c.Guests.Take(12))
        {
            pdf.Text(Left, y, SimplePdf.Fit(g.Name, 165, 9), 9);
            pdf.Text(210, y, SimplePdf.Fit(g.Address ?? "", 175, 8), 8);
            pdf.Text(390, y, g.Nationality ?? "", 8);
            pdf.Text(450, y, SimplePdf.Fit(g.Document ?? "", Right - 450, 8), 8);
            y += 13;
        }
        y += 14;

        if (!string.IsNullOrWhiteSpace(c.Terms))
        {
            pdf.Text(Left, y, "Terms", 11, bold: true);
            y += 14;
            foreach (var line in Wrap(c.Terms, Right - Left, 8).Take(40))
            {
                pdf.Text(Left, y, line, 8);
                y += 10;
            }
            y += 10;
        }

        y = Math.Max(y + 30, 700);
        pdf.Line(Left, y, 260, y);
        pdf.Line(330, y, Right, y);
        y += 12;
        pdf.Text(Left, y, "Guest signature", 8);
        pdf.Text(330, y, $"Printed {c.PrintedAtLocal:dd MMM yyyy HH:mm}", 8);
        return pdf.Save();
    }

    private static IEnumerable<string> Wrap(string text, float width, float size)
    {
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = line.Length == 0 ? word : line + " " + word;
                if (SimplePdf.Measure(next, size) > width && line.Length > 0)
                {
                    yield return line;
                    line = word;
                }
                else line = next;
            }
            yield return line;
        }
    }
}
