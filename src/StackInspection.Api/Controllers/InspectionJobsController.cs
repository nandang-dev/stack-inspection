using Microsoft.AspNetCore.Mvc;
using StackInspection.Api.Swagger;
using StackInspection.Application.CollectSku;
using StackInspection.Application.Contracts;
using StackInspection.Application.Jobs;
using Swashbuckle.AspNetCore.Filters;

namespace StackInspection.Api.Controllers;

/// <summary>Antrean inspeksi foto: kirim foto, lalu ambil hasilnya dengan <c>jobId</c>.</summary>
[ApiController]
[Route("api/v1/stack-inspections/jobs")]
[Produces("application/json")]
public sealed class InspectionJobsController : ControllerBase
{
    private readonly SubmitInspectionJobHandler _submit;
    private readonly GetInspectionJobHandler _get;

    /// <summary>Membuat controller.</summary>
    public InspectionJobsController(SubmitInspectionJobHandler submit, GetInspectionJobHandler get)
    {
        _submit = submit;
        _get = get;
    }

    /// <summary>Kirim foto ke antrean Collect SKU.</summary>
    /// <remarks>
    /// Input sama dengan <c>POST collect-sku</c>, tetapi response langsung kembali tanpa menunggu proses. Foto diproses
    /// berurutan; ambil hasilnya dengan <c>GET jobs/{jobId}</c> setiap 3–5 detik sampai status <c>succeeded</c> atau
    /// <c>failed</c>. Resolusi dan kelayakan foto diperiksa saat diproses: foto yang tidak layak menjadi <c>failed</c>
    /// dengan <c>error.code</c> <c>PHOTO_NOT_INSPECTABLE</c>. Foto dihapus dari server setelah job selesai.
    /// </remarks>
    /// <param name="image">Foto JPG/PNG, maksimal <c>Upload:MaxFileSizeMb</c>.</param>
    /// <param name="candidateSkus">Daftar kode SKU (opsional, boleh dipisah koma), sama seperti di <c>collect-sku</c>.</param>
    /// <param name="model">Model deteksi (opsional). Kosong = model default. Lihat <c>GET /api/v1/models</c>.</param>
    /// <param name="cancellationToken">Token pembatalan.</param>
    /// <response code="202">Foto diterima dan masuk antrean; header <c>Location</c> berisi alamat status job.</response>
    /// <response code="400">File kosong, format tidak didukung, terlalu besar, atau model tidak dikenal.</response>
    /// <response code="503">
    /// <c>QUEUE_FULL</c> (antrean atau disk penuh), <c>QUEUE_UNAVAILABLE</c> (database antrean mati): ulangi setelah header
    /// <c>Retry-After</c>. <c>QUEUE_DISABLED</c>: antrean tidak diaktifkan di server ini.
    /// </response>
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(100 * 1024 * 1024)]
    [ProducesResponseType(typeof(InspectionJobResponse), StatusCodes.Status202Accepted)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    [SwaggerResponseExample(StatusCodes.Status202Accepted, typeof(InspectionJobAcceptedExample))]
    public async Task<ActionResult<InspectionJobResponse>> Submit(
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

        InspectionJobResponse job = await _submit
            .HandleAsync(new CollectSkuCommand(data, candidateSkus ?? [], model), cancellationToken)
            .ConfigureAwait(false);
        // relatif terhadap URL request, supaya tetap benar di balik reverse proxy ber-prefix (/stack-inspection)
        return Accepted($"jobs/{job.JobId}", job);
    }

    /// <summary>Status dan hasil satu job.</summary>
    /// <param name="jobId">ID dari response <c>POST jobs</c>.</param>
    /// <param name="cancellationToken">Token pembatalan.</param>
    /// <response code="200">
    /// Status job. <c>queued</c>: <c>position</c> dan <c>estimatedWaitSeconds</c> terisi. <c>succeeded</c>: <c>result</c>
    /// berisi response Collect SKU lengkap (bisa langsung dikirim ke <c>POST analyze</c>). <c>failed</c>: <c>error</c> terisi;
    /// response tetap 200 karena permintaan statusnya berhasil.
    /// </response>
    /// <response code="404">Job tidak ada atau sudah melewati masa simpan (<c>JOB_NOT_FOUND</c>).</response>
    /// <response code="503"><c>QUEUE_DISABLED</c> atau <c>QUEUE_UNAVAILABLE</c>.</response>
    [HttpGet("{jobId:guid}")]
    [ProducesResponseType(typeof(InspectionJobResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(InspectionJobExamples))]
    public async Task<ActionResult<InspectionJobResponse>> Get(Guid jobId, CancellationToken cancellationToken) =>
        Ok(await _get.HandleAsync(jobId, cancellationToken).ConfigureAwait(false));

    /// <summary>Status banyak job sekaligus, tanpa <c>result</c>.</summary>
    /// <remarks>Untuk memantau beberapa foto dengan satu request. Hasil lengkap diambil lewat <c>GET jobs/{jobId}</c>.</remarks>
    /// <param name="ids">1–50 <c>jobId</c>, dipisah koma.</param>
    /// <param name="cancellationToken">Token pembatalan.</param>
    /// <response code="200">Status job sesuai urutan <c>ids</c>. Job yang tidak ada dilewati; <c>result</c> selalu <c>null</c>.</response>
    /// <response code="400"><c>ids</c> kosong, lebih dari 50, atau bukan <c>jobId</c> yang valid.</response>
    /// <response code="503"><c>QUEUE_DISABLED</c> atau <c>QUEUE_UNAVAILABLE</c>.</response>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<InspectionJobResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ValidationProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable)]
    [SwaggerResponseExample(StatusCodes.Status200OK, typeof(InspectionJobListExample))]
    public async Task<ActionResult<IReadOnlyList<InspectionJobResponse>>> List([FromQuery] string? ids, CancellationToken cancellationToken) =>
        Ok(await _get.HandleManyAsync(ids, cancellationToken).ConfigureAwait(false));
}
