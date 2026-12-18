using System.Globalization;
using System.Text;

namespace Pms.Infrastructure.Billing;

/// <summary>
/// A minimal PDF 1.4 writer for text documents: A4 pages, the standard Helvetica fonts (no embedding), text and rules. Enough for invoices and
/// folio print-outs without a third-party package (PDFsharp moved to AGPL-3.0, which global rule 13 does not allow). Characters outside
/// Windows-1252 print as '?'.
/// </summary>
public sealed class SimplePdf
{
    public const float PageWidth = 595f;
    public const float PageHeight = 842f;

    public enum Align { Left, Right, Center }

    /// <summary>Portrait A4 by default; landscape swaps the sides (Phase 8 reports).</summary>
    public SimplePdf(bool landscape = false)
    {
        Width = landscape ? PageHeight : PageWidth;
        Height = landscape ? PageWidth : PageHeight;
    }

    public float Width { get; }
    public float Height { get; }

    private readonly List<StringBuilder> _pages = [];
    private StringBuilder? _page;

    // Helvetica advance widths (1/1000 em) for characters 32..126, from the standard AFM.
    private static readonly int[] Widths =
    [
        278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278, 556, 556, 556, 556, 556, 556, 556, 556, 556, 556,
        278, 278, 584, 584, 584, 556, 1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778, 722, 667,
        611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556, 333, 556, 556, 500, 556, 556, 278, 556, 556, 222, 222, 500, 222, 833,
        556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584,
    ];

    private static readonly Encoding Ansi = CreateAnsi();

    public int PageCount => _pages.Count;

    public void NewPage()
    {
        _page = new StringBuilder();
        _pages.Add(_page);
    }

    /// <summary>Width of <paramref name="text"/> in points (bold is approximated as 5% wider).</summary>
    public static float Measure(string text, float size, bool bold = false)
    {
        var units = 0;
        foreach (var c in text) units += c is >= ' ' and <= '~' ? Widths[c - 32] : 556;
        return units * size / 1000f * (bold ? 1.05f : 1f);
    }

    /// <summary>Cuts <paramref name="text"/> to fit <paramref name="width"/> points, ending with "...".</summary>
    public static string Fit(string text, float width, float size, bool bold = false)
    {
        if (Measure(text, size, bold) <= width) return text;
        var s = text;
        while (s.Length > 0 && Measure(s + "...", size, bold) > width) s = s[..^1];
        return s + "...";
    }

    /// <summary>Draws text with its baseline at <paramref name="y"/> points from the top of the page.</summary>
    public void Text(float x, float y, string text, float size = 9f, bool bold = false, Align align = Align.Left)
    {
        var page = _page ?? throw new InvalidOperationException("Call NewPage first.");
        if (string.IsNullOrEmpty(text)) return;
        var w = Measure(text, size, bold);
        var left = align switch { Align.Right => x - w, Align.Center => x - w / 2f, _ => x };
        page.Append("BT /").Append(bold ? "F2" : "F1").Append(' ').Append(N(size)).Append(" Tf ")
            .Append(N(left)).Append(' ').Append(N(Height - y)).Append(" Td (").Append(Escape(text)).Append(") Tj ET\n");
    }

    public void Line(float x1, float y1, float x2, float y2, float width = 0.5f)
    {
        var page = _page ?? throw new InvalidOperationException("Call NewPage first.");
        page.Append(N(width)).Append(" w ").Append(N(x1)).Append(' ').Append(N(Height - y1)).Append(" m ")
            .Append(N(x2)).Append(' ').Append(N(Height - y2)).Append(" l S\n");
    }


    /// <summary>Draws a footer on every page (e.g. "Page 2 of 5", which needs the final page count), then saves.</summary>
    public byte[] SaveWithFooter(Func<int, int, string> footer, float margin)
    {
        if (_pages.Count == 0) NewPage();
        var current = _page;
        for (var i = 0; i < _pages.Count; i++)
        {
            _page = _pages[i];
            Text(Width - margin, Height - margin + 8f, footer(i + 1, _pages.Count), 7f, align: Align.Right);
        }
        _page = current;
        return Save();
    }
    public byte[] Save()
    {
        if (_pages.Count == 0) NewPage();
        using var ms = new MemoryStream();
        var offsets = new List<long>();
        void Write(string s) { var b = Ansi.GetBytes(s); ms.Write(b, 0, b.Length); }
        void Obj(string body) { offsets.Add(ms.Position); Write($"{offsets.Count} 0 obj\n{body}\nendobj\n"); }

        Write("%PDF-1.4\n%âãÏÓ\n");
        var firstPage = 5;
        var kids = string.Join(' ', Enumerable.Range(0, _pages.Count).Select(i => $"{firstPage + i * 2} 0 R"));
        Obj("<< /Type /Catalog /Pages 2 0 R >>");
        Obj($"<< /Type /Pages /Kids [{kids}] /Count {_pages.Count} >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Obj("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        for (var i = 0; i < _pages.Count; i++)
        {
            var content = _pages[i].ToString();
            Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {N(Width)} {N(Height)}] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {firstPage + i * 2 + 1} 0 R >>");
            Obj($"<< /Length {Ansi.GetByteCount(content)} >>\nstream\n{content}endstream");
        }
        var xref = ms.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Write($"{o:0000000000} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return ms.ToArray();
    }

    private static string N(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    private static string Escape(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is '(' or ')' or '\\') sb.Append('\\').Append(c);
            else if (c < ' ') sb.Append(' ');
            else sb.Append(c);
        }
        return sb.ToString();
    }

    private static Encoding CreateAnsi()
    {
        // Latin-1 keeps the file byte-exact for offsets; characters above U+00FF become '?'.
        return Encoding.GetEncoding("ISO-8859-1", new EncoderReplacementFallback("?"), DecoderFallback.ReplacementFallback);
    }
}
