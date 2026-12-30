using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Net.Http.Headers;
using StackInspection.Api.Contracts;
using StackInspection.Api.Errors;
using StackInspection.Api.Rendering;
using StackInspection.Api.Swagger;
using StackInspection.Application.Abstractions;
using StackInspection.Application.Analyze;
using StackInspection.Application.CollectSku;
using StackInspection.Application.Configuration;
using StackInspection.Application.Contracts;
using StackInspection.Application.Exceptions;
using Swashbuckle.AspNetCore.Filters;

namespace StackInspection.Api.Controllers;

/// <summary>Penilaian kualitas tumpukan kardus dari foto truk/kontainer.</summary>
[ApiController]
[Route("api/v1/stack-inspections")]
[Produces("application/json")]
public sealed class StackInspectionsController : ControllerBase
{
    private static readonly JsonSerializerOptions MasterJson = new(JsonSerializerDefaults.Web);

    private readonly CollectSkuHandler _collect;
    private readonly AnalyzeStackHandler _analyze;
    private readonly IPreviewPhotoEncoder _photo;
    private readonly UploadOptions _upload;
    private readonly JsonSerializerOptions _json;

    /// <summary>Membuat controller.</summary>
    public StackInspectionsController(
        CollectSkuHandler collect,
        AnalyzeStackHandler analyze,
        IPreviewPhotoEncoder photo,
        IOptions<UploadOptions> upload,
        IOptions<JsonOptions> json)
    {
        ArgumentNullException.ThrowIfNull(upload);
        ArgumentNullException.ThrowIfNull(json);
        _collect = collect;
        _analyze = analyze;
        _photo = photo;
        _upload = upload.Value;
        _json = json.Value.JsonSerializerOptions;
    }

    /// <summary>Collect SKU: deteksi kardus lapisan depan, baca SKU, dan susun baris/kolom.</summary>
    /// <remarks>
    /// Foto ditolak dengan 422 <c>PHOTO_NOT_INSPECTABLE</c> jika resolusi sisi terpanjang di bawah
    /// <c>Photo:MinLongSide</c> atau jumlah piksel di bawah <c>Photo:MinMegapixels</c>, ada stempel aplikasi
    /// kamera, atau tidak ada kardus terdeteksi.
    /// </remarks>
    /// <param name="image">Foto JPG/PNG, maksimal <c>Upload:MaxFileSizeMb</c>.</param>
    /// <param name="candidateSkus">
    /// Daftar kode SKU untuk fuzzy match, disarankan <b>seluruh master SKU</b> (opsional, boleh dipisah koma).
    /// Hasil OCR dikoreksi ke SKU terdekat di daftar ini. Jika kosong, salah baca dikoreksi ke SKU mayoritas
    /// di foto yang sama dan response memuat warning <c>SKU_CORRECTED_BY_MAJORITY</c>.
    /// </param>
    /// <param name="model">Model deteksi (opsional). Kosong = model default. Lihat <c>GET /api/v1/models</c>.</param>
    /// <param name="cancellationToken">Token pembatalan.</param>
    /// <response code="200">Hasil deteksi dan pembacaan SKU.</response>
    /// <response code="400">File kosong, format tidak didukung, terlalu besar, tidak bisa dibaca, atau model tidak dikenal.</response>
    /// <response code="422">Foto tidak layak dinilai (<c>PHOTO_NOT_INSPECTABLE</c>).</response>
    /// <response code="429">Server sedang memproses foto lain (<c>SERVER_BUSY</c>, batas <c>Vision:MaxConcurrentInspections</c>); ulangi setelah header <c>Retry-After</c>.</response>
    [HttpPost("collect-sku")]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(100 * 1024 * 1024)]
    [EnableRateLimiting(InspectionConcurrency.PolicyName)]
    [ProducesResponseType(typeof(CollectSkuResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests)]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(CollectSkuResponseExample))]
    [SwaggerResponseExample(StatusCodes.Status422UnprocessableEntity, typeof(PhotoNotInspectableExample))]
    public async Task<ActionResult<CollectSkuResponse>> CollectSku(
        IFormFile? image,
        [FromForm] List<string>? candidateSkus,
        [FromForm] string? model,
        CancellationToken cancellationToken)
    {
        byte[] data = [];
        if (image is not null)
        {
            using MemoryStream buffer = new();
            await image.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            data = buffer.ToArray();
        }

        CollectSkuResponse response = await _collect
            .HandleAsync(new CollectSkuCommand(data, candidateSkus ?? [], model), cancellationToken)
            .ConfigureAwait(false);
        return Ok(response);
    }

    /// <summary>Analyze: hitung pelanggaran aturan tumpukan dan skor.</summary>
    /// <remarks>
    /// Aturan: <c>UNKNOWN_SKU</c> dan <c>LABEL_NOT_VISIBLE</c> dihitung gagal; <c>MAX_STACK_EXCEEDED</c>
    /// (jumlah SKU sama per jalur tumpukan &gt; maxStack); <c>CLASS_POSITION_INVALID</c> (kelas A &lt; B &lt; C,
    /// kelas berat harus di bawah, dibandingkan dengan semua dus di bawahnya). Tumpukan dibentuk ulang dari
    /// <c>id</c>/<c>restsOn</c>; hasil Collect SKU versi lama (tanpa keduanya) ditolak 400.
    /// </remarks>
    /// <param name="request">Hasil Collect SKU dan master SKU.</param>
    /// <response code="200">Skor dan daftar pelanggaran.</response>
    /// <response code="400">Request tidak valid (master kosong, SKU duplikat, kelas tidak valid, sel duplikat, hasil Collect versi lama).</response>
    [HttpPost("analyze")]
    [Consumes("application/json")]
    [ProducesResponseType(typeof(AnalyzeStackResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [SwaggerRequestExample(typeof(AnalyzeStackRequest), typeof(AnalyzeStackRequestExample))]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(AnalyzeStackResponseExample))]
    public ActionResult<AnalyzeStackResponse> Analyze([FromBody] AnalyzeStackRequest request) =>
        Ok(_analyze.Handle(request));

    /// <summary>Preview: Collect SKU + Analyze sekaligus, hasilnya halaman HTML simulasi render susunan dus.</summary>
    /// <remarks>
    /// Untuk melihat hasil deteksi dan penilaian secara visual (QA, demo, pengecekan tim UI) tanpa membangun UI.
    /// Halaman berisi: ringkasan (skor, jumlah dus, grid, waktu proses, warning), <b>render grid</b> persis seperti
    /// yang akan digambar UI dari <c>cells</c> (sel ber-<c>id</c> sama digabung, dus melanggar diberi tanda merah),
    /// <b>posisi dus di foto</b> (SVG koordinat asli + garis <c>restsOn</c>, di atas foto asli jika <c>includePhoto</c>
    /// tidak <c>false</c>: diputar sesuai EXIF, diperkecil ke <c>Preview:PhotoMaxSide</c> px, JPEG, dengan tombol
    /// sembunyikan foto dan slider transparansi kotak), legenda SKU, tabel pelanggaran, dan
    /// jalur tumpukan. Arahkan kursor ke dus/baris tabel/jalur untuk menyorot dus yang sama di semua panel.
    /// <br/>Response dikirim sebagai lampiran (<c>Content-Disposition: attachment</c>): di Swagger klik
    /// <b>Download file</b> pada hasil Execute lalu buka file <c>.html</c>-nya di browser.
    /// <br/>Error tetap JSON seperti Collect SKU: 400 (file/model/masterSkus tidak valid) dan 422
    /// (<c>PHOTO_NOT_INSPECTABLE</c>).
    /// </remarks>
    /// <param name="request">Foto, candidateSkus, model, masterSkus (JSON array, opsional), dan includePhoto (default true).</param>
    /// <param name="cancellationToken">Token pembatalan.</param>
    /// <response code="200">
    /// Halaman HTML mandiri (<c>text/html; charset=utf-8</c>, lampiran <c>stack-preview-{inspectionId}.html</c>,
    /// tanpa file/library eksternal, responsive, mode
    /// terang/gelap). Jika <c>masterSkus</c> diisi, halaman menampilkan skor dan pelanggaran Analyze; jika kosong,
    /// hanya susunan dus dari Collect SKU.
    /// </response>
    /// <response code="400">File kosong/format tidak didukung/terlalu besar, model tidak dikenal, atau masterSkus bukan JSON/tidak valid.</response>
    /// <response code="422">Foto tidak layak dinilai (<c>PHOTO_NOT_INSPECTABLE</c>).</response>
    /// <response code="429">Server sedang memproses foto lain (<c>SERVER_BUSY</c>); ulangi setelah header <c>Retry-After</c>.</response>
    [HttpPost("preview")]
    [Consumes("multipart/form-data")]
    [Produces("text/html", "application/json")]
    [RequestSizeLimit(100 * 1024 * 1024)]
    [EnableRateLimiting(InspectionConcurrency.PolicyName)]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "text/html")]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status422UnprocessableEntity, "application/json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status429TooManyRequests, "application/json")]
    [SwaggerResponseExample(StatusCodes.Status422UnprocessableEntity, typeof(PhotoNotInspectableExample))]
    public async Task<ContentResult> Preview([FromForm] StackPreviewRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        // masterSkus divalidasi dulu agar kesalahan input tidak menunggu proses vision
        List<MasterSkuDto> masters = ParseMasterSkus(request.MasterSkus);
        byte[] data = [];
        if (request.Image is not null)
        {
            using MemoryStream buffer = new();
            await request.Image.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            data = buffer.ToArray();
        }

        CollectSkuResponse collect = await _collect
            .HandleAsync(new CollectSkuCommand(data, request.CandidateSkus ?? [], request.Model), cancellationToken)
            .ConfigureAwait(false);
        AnalyzeStackResponse? analyze = masters.Count == 0
            ? null
            : _analyze.Handle(new AnalyzeStackRequest { CollectResult = collect, MasterSkus = masters });
        // foto sudah lolos decode di Collect SKU; dipanggil setelahnya agar error foto tetap dari Collect SKU
        string? photo = request.IncludePhoto ? _photo.Encode(data).DataUri : null;
        return HtmlAttachment(collect, analyze, photo: photo);
    }

    /// <summary>Preview dari hasil: render response Collect SKU yang sudah ada (mis. output LLM) tanpa foto.</summary>
    /// <remarks>
    /// Untuk memvalidasi hasil dari sumber lain dengan skema <c>CollectSkuResponse</c> yang sama, misalnya output
    /// LLM pada benchmark (<c>brief/PROMPT-benchmark-llm-vs-api.md</c>). <b>Body = response Collect SKU apa
    /// adanya</b> (langsung tempel, tanpa dibungkus). Query opsional: <c>masterSkus</c> (JSON array, sama seperti
    /// Preview) serta <c>inputTokens</c>/<c>outputTokens</c> (token LLM; halaman menampilkan keduanya beserta
    /// totalnya). Tidak ada proses vision, sehingga cepat dan tidak dibatasi antrean inspeksi.
    /// <br/>Validasi lebih ketat dari Analyze karena hasilnya bukan dari Collect SKU: <c>imageWidth</c>/
    /// <c>imageHeight</c>/<c>rowCount</c>/<c>columnCount</c> &gt; 0, setiap sel di dalam grid (satu sel boleh
    /// berisi lebih dari satu dus, seperti output Collect SKU), entri ber-<c>id</c> sama berisi data sama, <c>restsOn</c> merujuk dus yang ada di bawahnya,
    /// <c>level</c> = 0 jika <c>restsOn</c> kosong atau 1 + level tertinggi di <c>restsOn</c>, dan
    /// <c>boundingBox</c> valid di dalam foto. Semua kesalahan dilaporkan sekaligus di 400.
    /// <br/>Response dikirim sebagai lampiran (<c>Content-Disposition: attachment</c>): di Swagger klik
    /// <b>Download file</b> pada hasil Execute lalu buka file <c>.html</c>-nya di browser. Panel foto hanya
    /// menampilkan kotak dus (foto asli tidak dikirim); untuk menyertakan foto pakai
    /// <c>POST preview-from-result-with-photo</c>.
    /// </remarks>
    /// <param name="collectResult">Response Collect SKU (atau output LLM berskema sama) apa adanya.</param>
    /// <param name="request">Master SKU (opsional) dan pemakaian token LLM (opsional).</param>
    /// <response code="200">
    /// Halaman HTML mandiri (<c>text/html; charset=utf-8</c>, lampiran <c>stack-preview-{inspectionId}.html</c>),
    /// sama seperti endpoint Preview. Jika <c>masterSkus</c> diisi, halaman menampilkan skor dan pelanggaran
    /// Analyze; jika kosong, hanya susunan dus. Jika <c>inputTokens</c>/<c>outputTokens</c> diisi, ringkasan
    /// menampilkan Token input, Token output, dan Total token (input + output).
    /// </response>
    /// <response code="400">
    /// Body bukan JSON valid atau tidak sesuai skema (mis. <c>readStatus</c> tidak dikenal), hasil Collect SKU
    /// kosong/tidak konsisten (lihat aturan di atas), <c>masterSkus</c> bukan JSON/tidak valid, atau token bernilai negatif.
    /// </response>
    [HttpPost("preview-from-result")]
    [Consumes("application/json")]
    [Produces("text/html", "application/json")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "text/html")]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/json")]
    [SwaggerRequestExample(typeof(CollectSkuResponse), typeof(PreviewFromResultBodyExample))]
    public ContentResult PreviewFromResult(
        [FromBody] CollectSkuResponse collectResult,
        [FromQuery] StackPreviewFromResultRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        List<MasterSkuDto> masters = ParseMasterSkus(request.MasterSkus);
        AnalyzeStackHandler.ValidateCollectResult(collectResult);
        AnalyzeStackResponse? analyze = masters.Count == 0
            ? null
            : _analyze.Handle(new AnalyzeStackRequest { CollectResult = collectResult, MasterSkus = masters });
        return HtmlAttachment(collectResult, analyze, request.ToTokenUsage());
    }

    /// <summary>Preview dari hasil + foto asli: sama seperti Preview dari hasil, dengan foto di bawah kotak.</summary>
    /// <remarks>
    /// Versi <c>multipart/form-data</c> dari <c>POST preview-from-result</c> (endpoint itu menerima body JSON sehingga
    /// tidak bisa membawa file). Field form: <c>collectResult</c> (response Collect SKU / output LLM apa adanya,
    /// sebagai JSON string), <c>image</c> (foto asli), dan opsional <c>masterSkus</c>, <c>inputTokens</c>,
    /// <c>outputTokens</c>. Validasi <c>collectResult</c> sama persis dengan Preview dari hasil, ditambah: foto wajib,
    /// maksimal <c>Upload:MaxFileSizeMb</c>, bisa dibaca, dan ukurannya setelah orientasi EXIF sama dengan
    /// <c>imageWidth</c> x <c>imageHeight</c> (supaya kotak pas di foto). Tidak ada proses deteksi: foto hanya
    /// diperkecil ke <c>Preview:PhotoMaxSide</c> px dan disisipkan ke halaman.
    /// </remarks>
    /// <param name="request">collectResult (JSON string), image, dan opsional masterSkus/inputTokens/outputTokens.</param>
    /// <param name="cancellationToken">Token pembatalan.</param>
    /// <response code="200">
    /// Halaman HTML mandiri (<c>text/html; charset=utf-8</c>, lampiran <c>stack-preview-{inspectionId}.html</c>), sama
    /// seperti Preview dari hasil, dengan foto asli sebagai latar panel posisi di foto (tombol sembunyikan foto dan
    /// slider transparansi kotak).
    /// </response>
    /// <response code="400">
    /// <c>collectResult</c> kosong/bukan JSON/tidak konsisten, foto kosong/terlalu besar/tidak bisa dibaca/ukurannya
    /// berbeda dengan <c>imageWidth</c> x <c>imageHeight</c>, <c>masterSkus</c> tidak valid, atau token negatif.
    /// </response>
    [HttpPost("preview-from-result-with-photo")]
    [Consumes("multipart/form-data")]
    [Produces("text/html", "application/json")]
    [RequestSizeLimit(100 * 1024 * 1024)]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK, "text/html")]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest, "application/json")]
    public async Task<ContentResult> PreviewFromResultWithPhoto(
        [FromForm] StackPreviewFromResultWithPhotoRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        List<MasterSkuDto> masters = ParseMasterSkus(request.MasterSkus);
        CollectSkuResponse collect = ParseCollectResult(request.CollectResult);
        AnalyzeStackHandler.ValidateCollectResult(collect);
        if (request.Image is null || request.Image.Length == 0)
        {
            throw new RequestValidationException("image", "Foto asli wajib diisi.");
        }

        if (request.Image.Length > _upload.MaxFileSizeBytes)
        {
            throw new RequestValidationException("image", $"Ukuran foto melebihi {_upload.MaxFileSizeMb} MB.");
        }

        using MemoryStream buffer = new();
        await request.Image.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        PreviewPhoto photo;
        try
        {
            photo = _photo.Encode(buffer.ToArray());
        }
        catch (InvalidImageException e)
        {
            throw new RequestValidationException("image", e.Message);
        }

        if (photo.Width != collect.ImageWidth || photo.Height != collect.ImageHeight)
        {
            throw new RequestValidationException(
                "image",
                $"Ukuran foto {photo.Width} x {photo.Height} tidak sama dengan imageWidth x imageHeight di collectResult ({collect.ImageWidth} x {collect.ImageHeight}).");
        }

        AnalyzeStackResponse? analyze = masters.Count == 0
            ? null
            : _analyze.Handle(new AnalyzeStackRequest { CollectResult = collect, MasterSkus = masters });
        return HtmlAttachment(collect, analyze, request.ToTokenUsage(), photo.DataUri);
    }

    private CollectSkuResponse ParseCollectResult(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            throw new RequestValidationException("collectResult", "collectResult wajib diisi (response Collect SKU sebagai JSON).");
        }

        try
        {
            return JsonSerializer.Deserialize<CollectSkuResponse>(json, _json)
                ?? throw new RequestValidationException("collectResult", "collectResult wajib diisi (response Collect SKU sebagai JSON).");
        }
        catch (JsonException e)
        {
            throw new RequestValidationException("collectResult", $"collectResult bukan JSON response Collect SKU yang valid: {e.Message}");
        }
    }

    private ContentResult HtmlAttachment(
        CollectSkuResponse collect, AnalyzeStackResponse? analyze, TokenUsageDto? tokenUsage = null, string? photo = null)
    {
        // attachment: Swagger UI menampilkan tombol "Download file" (HTML tidak dirender di Swagger)
        Response.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment")
        {
            FileName = $"stack-preview-{collect.InspectionId:N}.html",
        }.ToString();
        return Content(StackLayoutHtmlRenderer.Render(collect, analyze, tokenUsage, photo), "text/html; charset=utf-8");
    }

    private static List<MasterSkuDto> ParseMasterSkus(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<MasterSkuDto>>(json, MasterJson) ?? [];
        }
        catch (JsonException)
        {
            throw new RequestValidationException(
                "masterSkus",
                "masterSkus harus JSON array, contoh: [{\"sku\":\"68140913\",\"name\":\"SariWangi\",\"maxStack\":7,\"weight\":3.1,\"class\":\"A\"}].");
        }
    }
}
