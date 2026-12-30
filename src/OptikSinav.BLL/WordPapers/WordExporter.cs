using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using OptikSinav.Omr;
using SkiaSharp;
using A = DocumentFormat.OpenXml.Drawing;
using DW = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using PIC = DocumentFormat.OpenXml.Drawing.Pictures;

namespace OptikSinav.BLL.WordPapers;

/// <summary>
/// Sınav kâğıdını Word belgesine (.docx) çevirir. Sorular düzenlenebilir yazıdır. Optik bölüm ve köşe işaretleri ilk sayfanın
/// üst bilgisinde, sayfaya sabit tek resimdir: yazı değiştikçe yerinden oynamaz, belge Word'den basılınca da okunur.
/// Doğru cevaplar belgeye yazılmaz.
/// </summary>
public static class WordExporter
{
    public const string ContentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
    private const int HeaderDpi = 300;
    private const double HeaderDistance = 7.5; // daha azında Word, basarken "yazdırılabilir alanın dışında" uyarısı verir

    public static byte[] Build(ParsedPaper paper, QuestionSheetHeader header, PaperComposer layout, Func<string, byte[]?> loadImage)
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            document.PackageProperties.Title = header.Exam;
            var main = document.AddMainDocumentPart();
            main.AddNewPart<StyleDefinitionsPart>().Styles = DefaultStyles();
            main.AddNewPart<DocumentSettingsPart>().Settings = new Settings(new Compatibility(
                new CompatibilitySetting { Name = CompatSettingNameValues.CompatibilityMode, Uri = "http://schemas.microsoft.com/office/word", Val = "15" }));

            var body = new Body();
            var writer = new Writer(main, loadImage, PaperComposer.ColumnWidth(layout.Columns));
            for (var i = 0; i < paper.Questions.Count; i++) writer.Add(body, paper.Questions[i], i + 1, layout.OptionColumns[i]);

            var first = main.AddNewPart<HeaderPart>();
            first.Header = OpticHeader(first, paper, header);
            body.Append(new SectionProperties(
                new HeaderReference { Type = HeaderFooterValues.First, Id = main.GetIdOfPart(first) },
                new PageSize { Width = 11906, Height = 16838 },
                new PageMargin
                {
                    Top = Twips(PaperComposer.NextTop), Bottom = Twips(FreeformLayout.PageHeight - PaperComposer.Bottom),
                    Left = (uint)Twips(PaperComposer.Left), Right = (uint)Twips(PaperComposer.Left),
                    Header = (uint)Twips(HeaderDistance), Footer = (uint)Twips(HeaderDistance), Gutter = 0
                },
                new Columns { ColumnCount = (short)layout.Columns, Space = Twips(PaperComposer.Gap).ToString() },
                new TitlePage()));
            main.Document = new Document(body);
        }
        return stream.ToArray();
    }

    private static Styles DefaultStyles() => new(
        new DocDefaults(
            new RunPropertiesDefault(new RunPropertiesBaseStyle(
                new RunFonts { Ascii = "Arial", HighAnsi = "Arial", ComplexScript = "Arial", EastAsia = "Arial" },
                new FontSize { Val = "20" }, new FontSizeComplexScript { Val = "20" }, new Languages { Val = "tr-TR" })),
            new ParagraphPropertiesDefault(new ParagraphPropertiesBaseStyle(
                new SpacingBetweenLines { Before = "0", After = "0", Line = "271", LineRule = LineSpacingRuleValues.Auto }))),
        new Style(new StyleName { Val = "Normal" }, new PrimaryStyle()) { Type = StyleValues.Paragraph, StyleId = "Normal", Default = true });

    /// <summary>Üst bilgi: sayfaya sabit resim ve soruları resmin altından başlatan boşluk.</summary>
    private static Header OpticHeader(HeaderPart part, ParsedPaper paper, QuestionSheetHeader header)
    {
        int[] options = [.. paper.Questions.Select(q => q.Options.Count)];
        using (var bitmap = QuestionSheetRenderer.RenderBitmap(header, options, dpi: HeaderDpi))
        using (var image = SKImage.FromBitmap(bitmap))
        using (var png = image.Encode(SKEncodedImageFormat.Png, 100))
        using (var data = png.AsStream())
        {
            var picture = part.AddImagePart(ImagePartType.Png);
            picture.FeedData(data);
            long width = Emu(FreeformLayout.PageWidth), height = Emu(FreeformLayout.PageHeight);
            var anchor = new DW.Anchor(
                new DW.SimplePosition { X = 0, Y = 0 },
                new DW.HorizontalPosition(new DW.PositionOffset("0")) { RelativeFrom = DW.HorizontalRelativePositionValues.Page },
                new DW.VerticalPosition(new DW.PositionOffset("0")) { RelativeFrom = DW.VerticalRelativePositionValues.Page },
                new DW.Extent { Cx = width, Cy = height },
                new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
                new DW.WrapNone(),
                new DW.DocProperties { Id = 1, Name = "Optik bölüm", Description = "Öğrenci numarası ve cevap yuvarlakları" },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                Picture(part.GetIdOfPart(picture), 1, width, height))
            {
                DistanceFromTop = 0, DistanceFromBottom = 0, DistanceFromLeft = 0, DistanceFromRight = 0,
                SimplePos = false, RelativeHeight = 1, BehindDoc = true, Locked = true, LayoutInCell = false, AllowOverlap = true
            };
            var space = Twips(new QuestionSheetLayout(options.Length).ContentTop - HeaderDistance);
            return new Header(new Paragraph(
                new ParagraphProperties { SpacingBetweenLines = new SpacingBetweenLines { Before = "0", After = "0", Line = space.ToString(), LineRule = LineSpacingRuleValues.Exact } },
                new Run(new Drawing(anchor))));
        }
    }

    private static A.Graphic Picture(string relation, uint id, long width, long height) => new(new A.GraphicData(new PIC.Picture(
        new PIC.NonVisualPictureProperties(new PIC.NonVisualDrawingProperties { Id = id, Name = $"Resim {id}" }, new PIC.NonVisualPictureDrawingProperties()),
        new PIC.BlipFill(new A.Blip { Embed = relation }, new A.Stretch(new A.FillRectangle())),
        new PIC.ShapeProperties(
            new A.Transform2D(new A.Offset { X = 0, Y = 0 }, new A.Extents { Cx = width, Cy = height }),
            new A.PresetGeometry(new A.AdjustValueList()) { Preset = A.ShapeTypeValues.Rectangle })))
    { Uri = "http://schemas.openxmlformats.org/drawingml/2006/picture" });

    private static int Twips(double mm) => (int)Math.Round(mm * 1440 / 25.4);
    private static long Emu(double mm) => (long)Math.Round(mm * 36000);

    private sealed class Writer(MainDocumentPart main, Func<string, byte[]?> loadImage, double columnWidth)
    {
        private const double Indent = 1.5 * 25.4 * 10 / 72, OptionGap = 1.6, MaxImageHeight = 110;
        private readonly Dictionary<string, string?> _images = [];
        private uint _pictureId = 1;

        public void Add(Body body, PaperQuestion q, int number, int across)
        {
            var label = new PaperRun { Text = $"{number}. ", Bold = true };
            foreach (var piece in q.Intro) Piece(piece, null);
            for (var i = 0; i < q.Body.Count; i++)
            {
                if (i == 0 && q.Body[0].Table is not null) body.Append(Line([label]));
                Piece(q.Body[i], i == 0 ? label : null);
            }
            if (q.Body.Count == 0) body.Append(Line([label]));

            for (var i = 0; i < q.Options.Count; i += across)
            {
                var line = new List<PaperRun>();
                for (var o = i; o < Math.Min(i + across, q.Options.Count); o++)
                {
                    if (o > i) line.Add(new PaperRun { Text = "\t" });
                    line.Add(new PaperRun { Text = $"{(char)('A' + o)}) " });
                    line.AddRange(q.Options[o].Runs.Select(r => r with { Text = r.Text.Replace('\t', ' ') }));
                }
                var paragraph = Line(line, options: true);
                var cell = (columnWidth - Indent - (across - 1) * OptionGap) / across;
                if (across > 1)
                    paragraph.ParagraphProperties!.Tabs = new Tabs(Enumerable.Range(1, across - 1).Select(c => new TabStop { Val = TabStopValues.Left, Position = Twips(Indent + c * (cell + OptionGap)) }));
                if (i + across >= q.Options.Count) // sorunun son satırı: sonraki soruyla arasında boşluk
                {
                    paragraph.ParagraphProperties!.KeepNext = null;
                    paragraph.ParagraphProperties.SpacingBetweenLines = new SpacingBetweenLines { After = "110" };
                }
                body.Append(paragraph);
            }

            void Piece(PaperPiece piece, PaperRun? before)
            {
                if (piece.Table is not null) body.Append(TableOf(piece.Table));
                else body.Append(Line(before is null ? piece.Text.Runs : [before, .. piece.Text.Runs]));
            }
        }

        /// <summary>Soru sütun sonunda bölünmesin diye satırlar birbirine bağlıdır.</summary>
        private Paragraph Line(IEnumerable<PaperRun> runs, bool options = false)
        {
            var properties = new ParagraphProperties { KeepNext = new KeepNext(), KeepLines = new KeepLines() };
            if (options) properties.Indentation = new Indentation { Left = Twips(Indent).ToString() };
            return new Paragraph([properties, .. Runs(runs, columnWidth)]);
        }

        private IEnumerable<Run> Runs(IEnumerable<PaperRun> runs, double width)
        {
            foreach (var run in runs)
            {
                if (run.Image is { } file)
                {
                    if (ImageOf(file, run, width) is { } drawing) yield return new Run(drawing);
                    continue;
                }
                var properties = new RunProperties();
                if (run.Bold) properties.Bold = new Bold();
                if (run.Italic) properties.Italic = new Italic();
                if (run.Underline) properties.Underline = new Underline { Val = UnderlineValues.Single };
                if (run.Script is not null) properties.VerticalTextAlignment = new VerticalTextAlignment { Val = run.Script == "sup" ? VerticalPositionValues.Superscript : VerticalPositionValues.Subscript };
                var result = properties.HasChildren ? new Run(properties) : new Run();
                var parts = run.Text.Split('\t');
                for (var i = 0; i < parts.Length; i++)
                {
                    if (i > 0) result.Append(new TabChar());
                    if (parts[i].Length > 0) result.Append(new Text(parts[i]) { Space = SpaceProcessingModeValues.Preserve });
                }
                yield return result;
            }
        }

        private Drawing? ImageOf(string file, PaperRun run, double width)
        {
            if (!_images.TryGetValue(file, out var relation))
            {
                if (loadImage(file) is { } bytes)
                {
                    var part = main.AddImagePart(file.EndsWith(".png", StringComparison.Ordinal) ? ImagePartType.Png : ImagePartType.Jpeg);
                    using var data = new MemoryStream(bytes);
                    part.FeedData(data);
                    relation = main.GetIdOfPart(part);
                }
                _images[file] = relation;
            }
            if (relation is null) return null;
            var scale = Math.Min(1, Math.Min((width - 0.4) / run.W, MaxImageHeight / run.H));
            long w = Emu(run.W * scale), h = Emu(run.H * scale);
            var id = ++_pictureId;
            return new Drawing(new DW.Inline(
                new DW.Extent { Cx = w, Cy = h },
                new DW.EffectExtent { LeftEdge = 0, TopEdge = 0, RightEdge = 0, BottomEdge = 0 },
                new DW.DocProperties { Id = id, Name = $"Resim {id}" },
                new DW.NonVisualGraphicFrameDrawingProperties(new A.GraphicFrameLocks { NoChangeAspect = true }),
                Picture(relation, id, w, h)) { DistanceFromTop = 0, DistanceFromBottom = 0, DistanceFromLeft = 0, DistanceFromRight = 0 });
        }

        private Table TableOf(List<List<List<RichText>>> rows)
        {
            var columns = rows.Max(r => r.Count);
            var cell = columnWidth / columns;
            var table = new Table(new TableProperties(
                new TableWidth { Width = "0", Type = TableWidthUnitValues.Auto },
                new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 4 }, new LeftBorder { Val = BorderValues.Single, Size = 4 },
                    new BottomBorder { Val = BorderValues.Single, Size = 4 }, new RightBorder { Val = BorderValues.Single, Size = 4 },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4 }, new InsideVerticalBorder { Val = BorderValues.Single, Size = 4 }),
                new TableCellMarginDefault(new TableCellLeftMargin { Width = (short)Twips(1), Type = TableWidthValues.Dxa }, new TableCellRightMargin { Width = (short)Twips(1), Type = TableWidthValues.Dxa })),
                new TableGrid(Enumerable.Range(0, columns).Select(_ => new GridColumn { Width = Twips(cell).ToString() })));
            foreach (var row in rows)
                table.Append(new TableRow(Enumerable.Range(0, columns).Select(c =>
                {
                    var lines = c < row.Count && row[c].Count > 0 ? row[c] : [RichText.Empty];
                    return new TableCell([
                        new TableCellProperties(new TableCellWidth { Width = "0", Type = TableWidthUnitValues.Auto }),
                        .. lines.Select(l => new Paragraph([new ParagraphProperties { KeepNext = new KeepNext() }, .. Runs(l.Runs, cell - 2)]))]);
                })));
            return table;
        }
    }
}
