using OptikSinav.Omr;
using SkiaSharp;

namespace OptikSinav.BLL.WordPapers;

/// <summary>
/// Soruları optik bölümün altına, bir veya iki sütuna yerleştirir. Ekrandaki ön izleme ile basılan PDF aynı çizimdir. Bir soru
/// sütun sonunda bölünmez; yalnızca bir sütundan uzun olan soru bölünür.
/// </summary>
public sealed class PaperComposer : IDisposable
{
    public const double Left = 13, Width = 184, Gap = 8, Bottom = 282, NextTop = 14;
    private const float FontSize = 10 * 25.4f / 72; // 10 punto: Word belgesiyle aynı
    private const float Indent = 1.5f * FontSize, OptionGap = 1.6f, Tolerance = 0.05f;

    private readonly List<(int Page, float X, float Y, FlowRow Row)> _rows = [];
    private readonly Dictionary<string, SKImage?> _images = [];
    private readonly Func<string, byte[]?> _load;
    private readonly ParsedPaper _paper;
    private readonly QuestionSheetHeader _header;
    private readonly int[] _optionCounts;

    /// <param name="loadImage">Resim dosyasının içeriği; dosya yoksa null.</param>
    public PaperComposer(ParsedPaper paper, QuestionSheetHeader header, int columns, Func<string, byte[]?> loadImage)
    {
        (_paper, _header, _load) = (paper, header, loadImage);
        Columns = columns == 1 ? 1 : 2;
        _optionCounts = [.. paper.Questions.Select(q => q.Options.Count)];
        if (_optionCounts.Length > 0) Place();
    }

    public int Columns { get; }
    public int PageCount { get; private set; }

    /// <summary>Soru başına, şıkların yan yana kaç sütuna dizildiği (Word belgesi de aynı düzeni kullanır).</summary>
    public List<int> OptionColumns { get; } = [];

    public static double ColumnWidth(int columns) => (Width - (columns - 1) * Gap) / columns;

    // ------------------------------------------------------------------ Yerleşim

    private void Place()
    {
        var flow = new TextFlow(FontSize, Image);
        var width = (float)ColumnWidth(Columns);
        var firstTop = (float)new QuestionSheetLayout(_optionCounts.Length).ContentTop;
        var (page, column, y) = (1, 0, firstTop);
        PageCount = 1;

        float Top(int p) => p == 1 ? firstTop : (float)NextTop;
        void NextColumn()
        {
            if (++column == Columns) (page, column, PageCount) = (page + 1, 0, page + 1);
            y = Top(page);
        }

        for (var i = 0; i < _paper.Questions.Count; i++)
        {
            var rows = Rows(flow, _paper.Questions[i], i + 1, width);
            var height = rows.Sum(r => r.Height);
            var nextTop = column + 1 < Columns ? Top(page) : (float)NextTop;
            if (y + height > Bottom + Tolerance && y > Top(page) && height <= Bottom - nextTop + Tolerance) NextColumn();
            foreach (var row in rows)
            {
                if (y + row.Height > Bottom + Tolerance && y > Top(page)) NextColumn();
                _rows.Add((page, (float)Left + column * (width + (float)Gap), y, row));
                y += row.Height;
            }
            y += 0.55f * FontSize;
        }
    }

    private List<FlowRow> Rows(TextFlow flow, PaperQuestion q, int number, float width)
    {
        var rows = new List<FlowRow>();
        foreach (var piece in q.Intro) Add(piece, null);
        if (q.Intro.Count > 0) rows.Add(Space(0.35f));

        var label = new PaperRun { Text = $"{number}. ", Bold = true };
        var first = true;
        foreach (var piece in q.Body)
        {
            // Tabloyla başlayan soruda numara tablonun üstünde kalır.
            if (first && piece.Table is not null) rows.AddRange(flow.Flow(new RichText([label]), width));
            Add(piece, first ? label : null);
            first = false;
        }
        if (first) rows.AddRange(flow.Flow(new RichText([label]), width));

        var options = q.Options.Select((o, i) => new RichText([new PaperRun { Text = $"{(char)('A' + i)}) " }, .. o.Runs])).ToList();
        var space = width - Indent;
        var widest = options.Max(flow.Measure);
        var across = new[] { Columns == 1 ? 5 : 3, 2, 1 }.First(n => n == 1 || widest <= Cell(n) + Tolerance);
        OptionColumns.Add(across);
        for (var i = 0; i < options.Count; i += across)
        {
            var line = options.Skip(i).Take(across).Select(o => flow.Flow(o, Cell(across))).ToList();
            if (across == 1) rows.AddRange(line[0].Select(r => r with { Draw = (canvas, x, y) => r.Draw(canvas, x + Indent, y) }));
            else rows.Add(new FlowRow(line.Max(c => c.Sum(r => r.Height)), (canvas, x, y) =>
            {
                for (var c = 0; c < line.Count; c++)
                {
                    var at = y;
                    foreach (var r in line[c]) { r.Draw(canvas, x + Indent + c * (Cell(across) + OptionGap), at); at += r.Height; }
                }
            }));
        }
        return rows;

        float Cell(int n) => (space - (n - 1) * OptionGap) / n;

        void Add(PaperPiece piece, PaperRun? before)
        {
            if (piece.Table is { } table)
            {
                rows.Add(Space(0.3f));
                rows.AddRange(flow.Table(table, width));
                rows.Add(Space(0.3f));
            }
            else rows.AddRange(flow.Flow(before is null ? piece.Text : new RichText([before, .. piece.Text.Runs]), width));
        }

        static FlowRow Space(float em) => new(em * FontSize, (_, _, _) => { });
    }

    private SKImage? Image(string file)
    {
        if (_images.TryGetValue(file, out var known)) return known;
        return _images[file] = _load(file) is { } bytes ? SKImage.FromEncodedData(bytes) : null;
    }

    // ------------------------------------------------------------------ Çizim

    private void Draw(SKCanvas canvas, int page, QuestionSheetFill? fill)
    {
        if (page == 1) QuestionSheetRenderer.Draw(canvas, _header, _optionCounts, fill);
        foreach (var (_, x, y, row) in _rows.Where(r => r.Page == page)) row.Draw(canvas, x, y);
    }

    public byte[] Pdf()
    {
        const float points = 72f / 25.4f;
        using var stream = new MemoryStream();
        using (var document = SKDocument.CreatePdf(stream, new SKDocumentPdfMetadata { Title = _header.Exam, Creator = "Sınav Sonuç ve Analiz Portalı" }))
        {
            for (var page = 1; page <= PageCount; page++)
            {
                var canvas = document.BeginPage((float)FreeformLayout.PageWidth * points, (float)FreeformLayout.PageHeight * points);
                canvas.Scale(points);
                Draw(canvas, page, null);
                document.EndPage();
            }
            document.Close();
        }
        return stream.ToArray();
    }

    /// <param name="fill">Doldurulmuş örnek; boş kâğıtta null.</param>
    public byte[] Png(int page, int dpi, QuestionSheetFill? fill = null)
    {
        using var bitmap = Bitmap(page, dpi, fill);
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Png, 100).ToArray();
    }

    public SKBitmap Bitmap(int page, int dpi, QuestionSheetFill? fill = null)
    {
        var scale = dpi / 25.4f;
        var bitmap = new SKBitmap((int)Math.Round(FreeformLayout.PageWidth * scale), (int)Math.Round(FreeformLayout.PageHeight * scale));
        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.White);
        canvas.Scale(scale);
        Draw(canvas, page, fill);
        return bitmap;
    }

    public void Dispose()
    {
        foreach (var image in _images.Values) image?.Dispose();
    }
}
