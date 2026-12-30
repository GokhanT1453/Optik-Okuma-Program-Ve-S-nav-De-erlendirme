namespace OptikSinav.Omr;

/// <summary>
/// İki düzlem arasındaki perspektif dönüşümü (3×3 homografi). Form koordinatlarını (mm) fotoğraf piksellerine eşler;
/// böylece kâğıt eğik, döndürülmüş veya uzaktan çekilmiş olsa da her baloncuğun fotoğraftaki yeri hesaplanır.
/// </summary>
public sealed class Homography
{
    private readonly double[] _h; // h0..h7, h8 = 1

    private Homography(double[] h) => _h = h;

    /// <summary>4 nokta çiftinden doğrudan doğrusal dönüşüm (DLT) ile homografiyi çözer.</summary>
    public static Homography FromPoints(IReadOnlyList<PointMm> source, IReadOnlyList<(double X, double Y)> target)
    {
        if (source.Count != 4 || target.Count != 4) throw new ArgumentException("Tam 4 nokta gerekir.");

        var a = new double[8, 9];
        for (var i = 0; i < 4; i++)
        {
            double x = source[i].X, y = source[i].Y, u = target[i].X, v = target[i].Y;
            int r = i * 2;
            a[r, 0] = x; a[r, 1] = y; a[r, 2] = 1; a[r, 6] = -u * x; a[r, 7] = -u * y; a[r, 8] = u;
            a[r + 1, 3] = x; a[r + 1, 4] = y; a[r + 1, 5] = 1; a[r + 1, 6] = -v * x; a[r + 1, 7] = -v * y; a[r + 1, 8] = v;
        }

        return new Homography(Solve(a));
    }

    /// <summary>8 bilinmeyenli doğrusal sistem: kısmi pivotlamalı Gauss eliminasyonu.</summary>
    private static double[] Solve(double[,] a)
    {
        for (var col = 0; col < 8; col++)
        {
            var pivot = col;
            for (var r = col + 1; r < 8; r++)
                if (Math.Abs(a[r, col]) > Math.Abs(a[pivot, col])) pivot = r;
            if (Math.Abs(a[pivot, col]) < 1e-12) throw new OmrException("Köşe işaretleri geçerli bir dörtgen oluşturmuyor.");

            if (pivot != col)
                for (var c = 0; c < 9; c++) (a[col, c], a[pivot, c]) = (a[pivot, c], a[col, c]);

            for (var r = 0; r < 8; r++)
            {
                if (r == col) continue;
                var f = a[r, col] / a[col, col];
                if (f == 0) continue;
                for (var c = col; c < 9; c++) a[r, c] -= f * a[col, c];
            }
        }

        var h = new double[8];
        for (var i = 0; i < 8; i++) h[i] = a[i, 8] / a[i, i];
        return h;
    }

    /// <summary>
    /// İkiden çok nokta çiftinden (en az 4) en küçük karelerle homografi: tek tek noktaların ölçüm hatası ortalanır.
    /// Sayısal kararlılık için noktalar önce ağırlık merkezine taşınıp ölçeklenir.
    /// </summary>
    public static Homography Fit(IReadOnlyList<(PointMm Source, (double X, double Y) Target)> pairs)
    {
        if (pairs.Count < 4) throw new ArgumentException("En az 4 nokta gerekir.");
        double sx = pairs.Average(p => p.Source.X), sy = pairs.Average(p => p.Source.Y), tx = pairs.Average(p => p.Target.X), ty = pairs.Average(p => p.Target.Y);
        double sk = pairs.Average(p => Math.Abs(p.Source.X - sx) + Math.Abs(p.Source.Y - sy)), tk = pairs.Average(p => Math.Abs(p.Target.X - tx) + Math.Abs(p.Target.Y - ty));
        if (sk < 1e-9 || tk < 1e-9) throw new OmrException("Eşleşen noktalar tek bir yerde toplanmış.");

        var a = new double[8, 9]; // normal denklemler (AᵀA | Aᵀb)
        Span<double> row = stackalloc double[9];
        foreach (var ((x0, y0), (u0, v0)) in pairs)
        {
            double x = (x0 - sx) / sk, y = (y0 - sy) / sk, u = (u0 - tx) / tk, v = (v0 - ty) / tk;
            for (var half = 0; half < 2; half++)
            {
                row.Clear();
                var t = half == 0 ? u : v;
                var o = half * 3;
                row[o] = x; row[o + 1] = y; row[o + 2] = 1; row[6] = -t * x; row[7] = -t * y; row[8] = t;
                for (var i = 0; i < 8; i++)
                    for (var j = 0; j < 9; j++) a[i, j] += row[i] * row[j];
            }
        }
        var n = Solve(a);

        // Ölçeklemeyi geri al: H = T⁻¹ · N · S
        double[] s = [1 / sk, 0, -sx / sk, 0, 1 / sk, -sy / sk, 0, 0, 1];
        double[] t1 = [tk, 0, tx, 0, tk, ty, 0, 0, 1];
        var h = Multiply(t1, Multiply([.. n, 1], s));
        if (Math.Abs(h[8]) < 1e-12) throw new OmrException("Eşleşen noktalardan geçerli bir dönüşüm bulunamadı.");
        return new Homography(h[..8].Select(v => v / h[8]).ToArray());
    }

    private static double[] Multiply(double[] a, double[] b)
    {
        var r = new double[9];
        for (var i = 0; i < 3; i++)
            for (var j = 0; j < 3; j++)
                for (var k = 0; k < 3; k++) r[i * 3 + j] += a[i * 3 + k] * b[k * 3 + j];
        return r;
    }

    public (double X, double Y) Map(double x, double y)
    {
        var w = _h[6] * x + _h[7] * y + 1;
        return ((_h[0] * x + _h[1] * y + _h[2]) / w, (_h[3] * x + _h[4] * y + _h[5]) / w);
    }

    public (double X, double Y) Map(PointMm p) => Map(p.X, p.Y);
}
