namespace StackInspection.Domain;

/// <summary>
/// Membuang kotak kardus yang sebagian besar luasnya berada di dalam blok karung: model kardus kadang mendeteksi
/// tumpukan karung sebagai kardus. Panduan labeling karung menjamin kotak karung berisi sebagian besar karung,
/// sehingga kardus asli di tepi blok hanya tertutup sebagian kecil.
/// </summary>
public static class SackOverlapFilter
{
    /// <param name="cartons">Kardus hasil deteksi.</param>
    /// <param name="sacks">Blok karung hasil deteksi.</param>
    /// <param name="maxInsideRatio">
    /// Kardus dibuang jika luas bagiannya di dalam satu blok karung ≥ rasio ini × luas kardus. 0 = nonaktif.
    /// </param>
    public static IReadOnlyList<CartonBox> Apply(IReadOnlyList<CartonBox> cartons, IReadOnlyList<CartonBox> sacks, double maxInsideRatio)
    {
        ArgumentNullException.ThrowIfNull(cartons);
        ArgumentNullException.ThrowIfNull(sacks);
        if (maxInsideRatio <= 0 || sacks.Count == 0)
        {
            return cartons;
        }

        return [.. cartons.Where(c => !sacks.Any(s => InsideRatio(c.Box, s.Box) >= maxInsideRatio))];
    }

    /// <summary>Luas irisan <paramref name="inner"/> dengan <paramref name="outer"/> ÷ luas <paramref name="inner"/>.</summary>
    public static double InsideRatio(BoundingBox inner, BoundingBox outer)
    {
        double width = Math.Min(inner.X2, outer.X2) - Math.Max(inner.X1, outer.X1);
        double height = Math.Min(inner.Y2, outer.Y2) - Math.Max(inner.Y1, outer.Y1);
        double area = inner.Width * inner.Height;
        return width <= 0 || height <= 0 || area <= 0 ? 0 : width * height / area;
    }
}
