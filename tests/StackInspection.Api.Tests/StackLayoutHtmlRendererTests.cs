using System.Net;
using StackInspection.Api.Rendering;
using StackInspection.Application.Contracts;
using StackInspection.Domain;

namespace StackInspection.Api.Tests;

public class StackLayoutHtmlRendererTests
{
    private static CollectSkuResponse Collect(long detectMs, long sackDetectMs, bool withSack)
    {
        List<CellDto> cells =
        [
            new()
            {
                Id = 0, Row = 1, Column = 0, Level = 0, RestsOn = [], Sku = "68140913", ReadStatus = ReadStatus.Matched,
                BoundingBox = new BoundingBoxDto { X1 = 0, Y1 = 100, X2 = 100, Y2 = 200 },
            },
        ];
        if (withSack)
        {
            cells.Add(new CellDto
            {
                Id = 1, ObjectType = ObjectType.Sack, Row = 0, Column = 0, Level = 1, RestsOn = [0], Sku = string.Empty,
                ReadStatus = ReadStatus.NotApplicable, BoundingBox = new BoundingBoxDto { X1 = 0, Y1 = 0, X2 = 100, Y2 = 95 },
            });
        }

        return new CollectSkuResponse
        {
            InspectionId = Guid.NewGuid(), ImageWidth = 200, ImageHeight = 200, RowCount = withSack ? 2 : 1, ColumnCount = 1,
            Cells = cells, ProcessingTimeMs = 1000,
            Timings = new CollectSkuTimingsDto { DetectMs = detectMs, SackDetectMs = sackDetectMs },
        };
    }

    private static string Stat(string label, string value) => $"<dt>{label}</dt><dd>{WebUtility.HtmlEncode(value)}</dd>";

    [Fact]
    public void Timings_ShowSackDetectionSeparately()
    {
        string html = StackLayoutHtmlRenderer.Render(Collect(detectMs: 400, sackDetectMs: 150, withSack: true), analyze: null);

        // deteksi kardus = detectMs - sackDetectMs
        Assert.Contains(Stat("Deteksi kardus", "250 ms · 25%"), html, StringComparison.Ordinal);
        Assert.Contains(Stat("Deteksi karung", "150 ms · 15%"), html, StringComparison.Ordinal);
        Assert.Contains("Blok karung", html, StringComparison.Ordinal);
    }

    [Fact]
    public void Timings_HideSackDetection_WhenSackModelInactive()
    {
        string html = StackLayoutHtmlRenderer.Render(Collect(detectMs: 400, sackDetectMs: 0, withSack: false), analyze: null);

        Assert.Contains("<dt>Deteksi kardus</dt><dd>400 ms", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Deteksi karung", html, StringComparison.Ordinal);
    }
}
