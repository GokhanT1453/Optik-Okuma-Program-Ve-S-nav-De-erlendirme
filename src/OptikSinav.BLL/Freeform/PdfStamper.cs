using OptikSinav.Omr;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace OptikSinav.BLL.Freeform;

/// <summary>Basılacak bir kopya: kopya numarası ve (öğrenci listesiyle basılıyorsa) öğrenci.</summary>
public sealed record StampCopy(int CopyNo, FrameIdentity? Identity);

/// <summary>
/// Öğretmenin PDF'ine okuma çerçevesini basar (PDFsharp). Sayfa içeriği değiştirilmez; köşe işaretleri, yön işareti,
/// QR kod ve kimlik satırı kenar boşluklarına eklenir. Ölçüler <see cref="FreeformLayout"/> ile birebir aynıdır.
/// Metin PDFsharp yazı tipleriyle değil, SkiaSharp'ta çizilmiş görüntü olarak eklenir (sunucuda yazı tipi gerektirmez).
/// </summary>
public static class PdfStamper
{
    private const double MmToPt = 72.0 / 25.4;

    /// <summary>Kopya 0 = öğretmen kopyası (boş kâğıt ve cevap anahtarı okutmak için).</summary>
    public const int TeacherCopy = 0;

    public static byte[] Stamp(byte[] sourcePdf, int examId, IReadOnlyList<StampCopy> copies)
    {
        using var input = PdfReader.Open(new MemoryStream(sourcePdf), PdfDocumentOpenMode.Import);
        using var output = new PdfDocument();
        output.Info.Title = "Okumaya hazır sınav kâğıdı";
        output.Info.Creator = "Sınav Sonuç ve Analiz Portalı";

        var pageCount = input.PageCount;
        foreach (var copy in copies)
        {
            for (var p = 0; p < pageCount; p++)
            {
                var page = output.AddPage(input.Pages[p]);
                var qr = new SheetQr(SheetQr.FreeformPage, examId, copy.CopyNo, p + 1, pageCount);
                using var gfx = XGraphics.FromPdfPage(page, XGraphicsPdfPageOptions.Append);
                DrawFrame(gfx, qr, copy.CopyNo == TeacherCopy
                    ? new FrameIdentity(null, "ÖĞRETMEN KOPYASI — boş kâğıt / cevap anahtarı")
                    : copy.Identity);
            }
        }

        using var ms = new MemoryStream();
        output.Save(ms, false);
        return ms.ToArray();
    }

    private static void DrawFrame(XGraphics gfx, SheetQr qr, FrameIdentity? identity)
    {
        foreach (var c in FreeformLayout.MarkerCenters)
            Square(gfx, c, FreeformLayout.MarkerSize);
        Square(gfx, FreeformLayout.OrientationMark, FreeformLayout.OrientationMarkSize);

        // QR: modül başına bir dikdörtgen (vektörel, her yazıcıda keskin)
        var modules = QrCodes.Encode(qr.Encode());
        var n = modules.GetLength(0);
        var r = FreeformLayout.QrRect;
        var size = Math.Min(r.Width, r.Height) / n;
        for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
                if (modules[x, y])
                    gfx.DrawRectangle(XBrushes.Black, (r.X + x * size) * MmToPt, (r.Y + y * size) * MmToPt, (size + 0.01) * MmToPt, (size + 0.01) * MmToPt);

        // Kimlik satırı (ad/numara alanı veya öğrencinin adı) — görüntü olarak
        var png = FrameRenderer.RenderIdentityStripPng(qr, identity);
        using var stream = new MemoryStream(png);
        using var image = XImage.FromStream(stream);
        var s = FreeformLayout.IdentityStrip;
        gfx.DrawImage(image, s.X * MmToPt, s.Y * MmToPt, s.Width * MmToPt, s.Height * MmToPt);
    }

    private static void Square(XGraphics gfx, PointMm center, double sizeMm)
    {
        var half = sizeMm / 2;
        gfx.DrawRectangle(XBrushes.Black, (center.X - half) * MmToPt, (center.Y - half) * MmToPt, sizeMm * MmToPt, sizeMm * MmToPt);
    }
}
