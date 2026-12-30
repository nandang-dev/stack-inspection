# Stack Inspection API

API untuk menilai kualitas tumpukan kardus di truk/kontainer dari sebuah foto (brief:
`../brief/BRIEF-stack-inspection-api-v2.md`).

1. `POST /api/v1/stack-inspections/collect-sku` — cek kelayakan foto, deteksi kardus lapisan depan (YOLOX
   ONNX dari Carton Trainer), baca SKU (PaddleOCR PP-OCRv5), susun grid tampilan + relasi tumpuan.
   Field opsional `model` memilih model deteksi (dropdown di Swagger); kosong = model default.
2. `GET /api/v1/models` — daftar model deteksi yang tersedia (nama, input size, threshold, status, metrik).
3. `POST /api/v1/stack-inspections/analyze` — hitung pelanggaran (`UNKNOWN_SKU`, `LABEL_NOT_VISIBLE`,
   `MAX_STACK_EXCEEDED`, `CLASS_POSITION_INVALID`) dan skor.
4. `POST /api/v1/stack-inspections/preview` — Collect SKU + Analyze sekaligus, hasilnya **halaman HTML** simulasi
   render susunan dus (grid seperti UI, posisi dus di foto + garis tumpuan, skor, pelanggaran, jalur tumpukan).
   Form sama dengan Collect SKU ditambah `masterSkus` (JSON array, opsional; kosong = tanpa skor) dan `includePhoto`
   (default `true`: foto asli jadi latar panel **Posisi di foto**, dengan tombol sembunyikan foto dan slider
   transparansi kotak). Untuk QA/demo; error tetap JSON (400/422).
5. `POST /api/v1/stack-inspections/preview-from-result` (body JSON = response Collect SKU / output LLM, tanpa foto) dan
   `POST /api/v1/stack-inspections/preview-from-result-with-photo` (multipart: `collectResult` JSON string + `image`,
   opsional `masterSkus`/`inputTokens`/`outputTokens`; ukuran foto setelah orientasi EXIF harus sama dengan
   `imageWidth` x `imageHeight`).

Foto di halaman Preview diputar sesuai EXIF (sama seperti deteksi), diperkecil ke `Preview:PhotoMaxSide` (1600 px)
dan disimpan sebagai JPEG `Preview:PhotoJpegQuality` (80) di dalam file HTML (±200–400 KB): file tetap mandiri,
tetapi siapa pun yang menerima file preview juga melihat fotonya.

Swagger UI: `/swagger` (aktif jika `Swagger:Enabled = true`). Health check: `/health`.

Diagnosis: response Collect SKU berisi `logs` (log server selama memproses foto itu: OCR per tahap, recognizer,
fast reject, inferensi tampilan, peringatan model tidak ditemukan, ringkasan status akhir), dan halaman Preview
menampilkannya di bagian **Log proses** beserta rincian `timings`. Log server tetap ditulis seperti biasa.
Response juga berisi `labelBoxes` (kotak label hasil label locator + teks yang dibaca OCR dari kotak itu); Preview
menggambarnya sebagai kotak merah di panel **Posisi di foto** (arahkan kursor untuk melihat bacaan OCR dan skor locator),
sehingga terlihat apakah salah baca berasal dari posisi label atau dari OCR.

### API key

Semua endpoint `/api/...` wajib header `X-Api-Key`; tanpa key yang terdaftar → 401 `API_KEY_INVALID`.
`/health` dan Swagger UI tetap terbuka (isi key lewat tombol **Authorize** sebelum "Try it out").

- Key diisi lewat **satu** environment variable, dipisah koma (satu key per pemakai):
  `AUTH_APIKeys=<key-planogram>,<key-ai>`. Jangan tulis key di `appsettings.json`.
- Buat key acak: `openssl rand -hex 32`. Mencabut akses = hapus key itu dari daftar lalu redeploy.
- `AUTH_APIKeys` kosong = semua request `/api` ditolak. `Auth__Enabled=false` mematikan pengecekan (hanya untuk lokal).
- Development: taruh key di `appsettings.Development.json` (tidak di-commit), misalnya
  `"Auth": { "ApiKeys": "dev-key" }`.

## Layout tumpukan (`cells`, `stacks`)

Setiap kardus punya dua lapis informasi (rencana: `../brief/PLAN-stack-layout-engine.md`):

| Lapis | Field | Untuk |
|---|---|---|
| Tampilan | `row`, `column` | Sel grid untuk menggambar ulang layout foto di UI |
| Fisik | `id`, `restsOn`, `level` | Aturan bisnis: kardus ini menumpu di atas kardus mana |

- `cells` berisi **satu entri per sel grid**. Kardus besar/lebar menempati beberapa sel dan muncul beberapa
  kali dengan isi dan `id` yang sama; UI menggabungkan sel ber-id sama menjadi satu kotak.
  Jumlah kardus = jumlah `id` unik, bukan `cells.length`.
- `restsOn` = `id` kardus yang langsung ditumpu (kosong = di lantai; lebih dari satu = kardus menjembatani
  beberapa tumpukan). `level` = 0 di lantai, selain itu 1 + level tertinggi kardus di `restsOn`.
- `stacks` = jalur dari lantai sampai kardus teratas mengikuti `restsOn` (maks. 200, lebih dari itu muncul
  warning `STACK_PATHS_TRUNCATED`). Kardus yang dipakai bersama muncul di setiap jalur yang melewatinya.
- Analyze menilai per jalur: `maxStack` = jumlah kardus SKU sama di satu jalur; kelas dibandingkan dengan semua
  kardus di bawahnya mengikuti `restsOn`. Pelanggaran menunjuk `cartonId`. `collectResult` versi lama (tanpa
  `id`/`restsOn`) ditolak 400.

## Struktur

```
src/StackInspection.Domain          aturan & skor (tanpa dependency vision)
src/StackInspection.Application     use case, photo gate, DTO, interface vision
src/StackInspection.Infrastructure  ONNX Runtime + OpenCvSharp + PaddleOCR, fake vision
src/StackInspection.Api             controller, ProblemDetails, Swagger
tests/*                             xUnit (Domain, Application, Infrastructure, Api integration)
fixtures/reference-grid.json        fixture fake vision (grid 8×6 dari brief, skor 41.67)
contracts/stackInspection.types.ts  kontrak TypeScript (identik dengan DTO C#)
```

## Development (Mac / Linux / Windows)

```bash
dotnet build          # tanpa warning (TreatWarningsAsErrors)
dotnet test           # 66 test, memakai fake vision; tidak butuh model/library native
```

Di Mac, library native OpenCvSharp ≥ 4.11 untuk Apple Silicon tidak tersedia di NuGet, jadi vision asli
**tidak dijalankan di Mac**. Unit test dan `Vision:UseFake = true` (lihat `appsettings.Development.json`,
tidak di-commit) cukup untuk development. Vision asli diuji di Linux (Docker) dan Windows.

## Konfigurasi utama (`appsettings.json`)

| Key | Default | Keterangan |
|---|---|---|
| `Vision:UseFake` | `false` | `true` = fake vision dari `Vision:FakeFixturePath` |
| `Vision:ModelsDirectory` | `models` (Docker: `/app/models`) | Folder model **di luar repo**, satu subfolder per model |
| `Vision:DefaultModel` | `carton-v1` | Model jika request tidak memilih `model` |
| `Vision:InputSize` / `ConfidenceThreshold` / `IouThreshold` | 960 / 0.5 / 0.5 | Default jika `model-card.json` tidak mencantumkannya |
| `Vision:Threads` | 4 | Thread ONNX Runtime dan PaddleOCR (maksimal jumlah vCPU; sisakan untuk aplikasi lain di server yang sama) |
| `Vision:MaxConcurrentInspections` | 1 | Collect SKU/Preview yang diproses bersamaan; selebihnya langsung 429 `SERVER_BUSY` (+ `Retry-After`) |
| `Vision:OcrFullCartonFallback` | `false` | OCR tahap 2: kardus yang SKU-nya tidak terbaca dari area label di-OCR ulang seluruh kardusnya. `false` = hanya area label (jauh lebih cepat; label di luar area kiri-atas tidak terbaca) |
| `Vision:OcrTileOverlap` | `320` | Tumpang tindih tile OCR (px) untuk area yang lebih besar dari satu halaman deteksi 960 px |
| `Vision:OcrRetryScans` | 0,6×0,3 @320 px; 1,0×0,4 @480 px | OCR tahap 1b, baca ulang berbagai ukuran: setiap scan (`WidthRatio` × `HeightRatio` area label kiri-atas, diperbesar sampai minimal `MinAreaWidth` px) hanya untuk kardus yang masih belum terbaca. Kardus yang sudah terbaca tidak disentuh. Kosong = mati. Env: `Vision__OcrRetryScans__0__MinAreaWidth=400` |
| `Vision:OcrMaxUpscale` | `3.0` | Batas perbesaran area label |
| `Vision:OcrBoxScoreThreshold` | `0.5` | Skor minimal kotak teks hasil deteksi pada tahap 1b (tahap 1 tetap default PaddleOCR 0,7); lebih rendah = lebih sensitif |
| `Vision:ContainmentThreshold` | 0.8 | Kotak yang ≥80% luasnya berada di dalam kotak lain dibuang sebagai duplikat (0 = nonaktif) |
| `Vision:SackModel` | `""` | Folder model detektor blok karung di `ModelsDirectory` (mis. `sack-v2`). Kosong = deteksi karung nonaktif, semua cell `objectType` `Box` |
| `Vision:SackConfidence` / `SackIouThreshold` | 0.3 / 0.5 | Ambang skor dan NMS detektor karung (ambang model card diabaikan; 0.3 = ambang gate evaluasi sack-v2) |
| `Vision:SackCartonOverlapRatio` | 0.7 | Kotak kardus yang ≥70% luasnya di dalam blok karung dibuang (motif karung terbaca sebagai kardus); 0 = nonaktif |
| `Vision:MajorityMinCount` / `MajorityDominance` / `MajorityMaxDistance` | 3 / 3 / 2 | Hanya jika `candidateSkus` kosong: hasil baca yang selisih ≤2 digit dari SKU yang muncul ≥3× dan ≥3× lebih sering dikoreksi ke SKU itu (`Corrected`, warning `SKU_CORRECTED_BY_MAJORITY`). Risiko diterima: varian produk asli yang beda ≤2 digit dan kalah jumlah ikut dikoreksi. `MajorityMinCount` 0 = nonaktif |
| `Vision:MajorityMaxConfidence` | 0.97 | Hasil baca langsung (`Matched`) dengan keyakinan OCR ≥ nilai ini tidak dikoreksi mayoritas (varian produk asli berlabel jelas dipertahankan). Kalibrasi dari persen keyakinan di Preview. 1 = semua boleh dikoreksi |
| `Vision:MajorityAppearanceMaxDistance` | 3 | Salah baca sampai beda 3 digit tetap dikoreksi ke SKU mayoritas jika tampilan kardusnya mirip ≥ `AppearanceMinSimilarity` dengan kardus SKU mayoritas. 0 = nonaktif |
| `Photo:MinLongSide` / `MinMegapixels` | 2048 / 2.0 | Gate resolusi: sisi terpanjang (px) **dan** jumlah piksel (MP) minimal. `MinMegapixels` 0 = tidak dicek |
| `Photo:CameraOverlayEnabled` | false | Gate stempel kamera berbasis OCR. Default mati karena memakan ±100 detik per foto (OCR penuh di strip atas & bawah); akan digantikan classifier kelayakan foto |
| `Photo:OverlayKeywords` | GPS Map Camera, Timemark, Lat, Long, Kode Foto | Kata kunci gate stempel kamera (hanya jika `CameraOverlayEnabled`) |
| `Vision:PartialReadMinDigits` | 5 | Nomor SKU yang hanya terbaca sebagian (label terpotong/tertutup plastik, stiker, body kendaraan) dilengkapi dari SKU yang terbaca utuh di foto yang sama atau dari `candidateSkus`, jika potongannya ≥ 5 digit, berurutan, dan cocok ke tepat satu SKU (potongan ≥ 7 digit boleh beda 1 digit, mis. `1972453` → `64972453`; bacaan sepanjang SKU − 1 yang kehilangan satu digit di tengah juga diterima, mis. `6471156` → `64871156`). Status `Corrected`, warning `SKU_CORRECTED_BY_PARTIAL_READ`. 0 = nonaktif. Jika potongan cocok ke beberapa SKU, dipakai SKU yang terbaca di ≥ `MajorityMinCount` kardus dan ≥ `MajorityDominance`× lebih sering dari pesaingnya (salah baca satu kardus tidak lagi membuat potongan lain gagal dilengkapi) |
| `Vision:AppearanceModel` | `carton-embed-v1` | Kardus yang labelnya tetap tidak terbaca diberi SKU kardus lain di foto yang sama yang tampilannya sangat mirip (embedder MobileNetV3 ImageNet, ±15 ms per 64 kardus). Status `InferredByAppearance`, warning `SKU_INFERRED_BY_APPEARANCE`. Kosong = nonaktif |
| `Vision:LabelLocatorModel` | `label-loc-v1` | Label locator (YOLOX-nano 1 kelas, Carton Trainer) mencari kotak label nomor SKU di setiap kardus, di mana pun letaknya. OCR tahap 0 membaca kotak itu (+ margin, diperbesar sampai `LabelLocatorMinAreaWidth` px); kardus yang belum terbaca lanjut ke area label tetap dan `OcrRetryScans` seperti sebelumnya. Waktunya di `timings.labelLocateMs` (±4 ms/kardus di Mac). Folder model tidak ada → warning di log, OCR seperti sebelum ada locator. Kosong = nonaktif |
| `Vision:LabelLocatorConfidence` / `LabelLocatorMargin` / `LabelLocatorMinAreaWidth` | 0.5 / 0.3 / 320 | Skor minimal kotak label; margin area OCR × sisi pendek kotak (kotak kadang memotong digit terakhir); lebar minimal area OCR setelah diperbesar |
| `Vision:LabelLocatorRotatedMinConfidence` | 0.9 | Kotak label tegak (tinggi > lebar, label diputar 90°) dipotong, diputar 90° ke dua arah, lalu di-OCR. Hasil putaran hanya dipakai jika berupa tepat 8 angka asli dalam satu kata (tanda baca di tepi dibuang, mis. `[65067525]`) dengan keyakinan ≥ 0.9, karena putaran yang salah menghasilkan angka acak. Tuning case 01: putaran benar `[65067525]` 0.924, putaran salah `(869099)` 0.52. 0 = label tegak tidak dibaca |
| `Vision:LabelRecognizerModel` / `LabelRecognizerMinConfidence` | `sku-digits-v4` / 0.98 | Recognizer teks pada kotak label locator (tanpa deteksi teks, label tegak dicoba 2 putaran). `sku-digits-vN` = OCR angka buatan kita (carton-trainer `scripts/sku_digits.py`); `ppocr-rec-v4` = PP-OCRv4 (Baidu). Ambang hanya berlaku jika `PaddleOcrFallback` = true: bacaan di bawahnya dibaca ulang Paddle. Folder model tidak ada → warning, tanpa Paddle semua kardus jadi `LABEL_NOT_VISIBLE` |
| (label terpotong kotak kardus) | — | Kotak label yang menempel di tepi atas/bawah kardus dan lebih pipih dari 4 : 1 dibaca dari area yang diperluas keluar kardus sampai rasio ±3 : 1 (tuning case 01 #25: kotak kardus mulai di tengah label, label tinggal 62 × 11 px). Posisi teks tetap kotak label asli, jadi tetap milik kardus itu |
| `Vision:PaddleOcrFallback` | `false` | `false` = OCR hanya label locator + recognizer: semua bacaan recognizer dipakai lalu disaring koreksi mayoritas / pelengkapan potongan / inferensi tampilan; model Paddle tidak dimuat (hemat RAM). Kardus tanpa kotak label → `LABEL_NOT_VISIBLE` atau diisi inferensi tampilan. `true` = kardus yang belum terbaca dibaca ulang PaddleOCR (kotak label, label tegak, area tetap, `OcrRetryScans`): ±90% waktu proses (tuning case 01: OCR 94 dari 104 s) |
| `Vision:AppearanceMinSimilarity` / `AppearanceMinReferences` / `AppearanceMinMargin` | 0.80 / 1 / 0.05 | Syarat inferensi tampilan: minimal 1 kardus terbaca dengan kemiripan ≥ 0.80, dan SKU lain kalah ≥ 0.05. Tuning case 01 (container biru): kardus SKU & desain sama 0.84–0.95, SKU lain ≤ 0.75 (pada 0.95 hampir tidak ada yang terisi). Risiko diketahui: foto 4519909695 punya kardus Lux di balik plastik yang mirip teh Sariwangi ±0.93 → akan diberi SKU teh (salah); naikkan nilai ini jika kasus seperti itu sering terjadi |
| `Vision:AppearanceMergeMinSimilarity` | 0.85 | SKU kembar: dua SKU terbaca di foto yang sama yang berselisih ≤ `MajorityMaxDistance` digit dan kardusnya berkemiripan tampilan ≥ 0.85 dianggap salah baca produk yang sama, disatukan ke SKU terdekat angkanya yang lebih kuat (lebih sering terbaca; sama banyak: keyakinan lebih tinggi), status `Corrected`, dicatat di Log proses. SKU yang lemah hanya dipindah jika terbaca di 1 kardus atau SKU kuat ≥ `MajorityDominance`× lebih banyak: varian satu keluarga produk bernomor berurutan bisa ada di satu muatan (data lapangan: 65730554 ×8 dan 65730557 ×11 di satu foto). Berjalan sebelum potongan nomor dan inferensi tampilan. Tuning case 01: Sunsilk `65632152` (88%) → `65632159` (97%). SKU di `candidateSkus` tidak pernah dipindah; Rinso 65081657/65081663 (kemiripan 0,66–0,75) tetap terpisah. 0 = nonaktif |
| (rekonstruksi SKU) | memakai `AppearanceMergeMinSimilarity` | Bacaan yang kehilangan satu digit di dua kardus atau lebih yang terlihat sama direkonstruksi menjadi SKU utuh: SKU yang jika dihapus satu digitnya menghasilkan masing-masing bacaan (tuning case 01: Molto `6871156` + `6487156` → 64871156; Pepsodent `6495562` + `6495546` → 64955462). Pemilihan kandidat: jumlah kardus pendukung, lalu rata-rata keyakinan OCR bacaan pendukung, lalu kedekatan (≤ 1 digit) dengan bacaan utuh di kelompok yang sama; tetap seri = tidak dipakai. Hanya tanpa `candidateSkus`. Dicatat di Log proses. Inferensi tampilan juga tidak lagi memberi SKU yang bertentangan dengan angka yang terbaca di kardus itu sendiri: SKU yang bertentangan disisihkan dulu, lalu dipilih SKU termirip dari yang tersisa (tuning case 01 #22: `5457156` paling mirip tetangga 64924088 → diberi Molto 64871156). Potongan 5–6 digit dianggap cocok jika digitnya muncul berurutan di SKU walau ada digit terlewat (`655959`, `65900` ↔ 65590059), dan potongan 6 digit boleh beda 1 digit (#46: label tertutup lakban `649558` ↔ 64955462) |
| `Photo:ClassifierModel` / `ClassifierRejectThreshold` | `fast-reject-v3` / 0.7565 | Fast reject classifier (MobileNetV3, ±3 ms/foto) dijalankan setelah gate resolusi, sebelum deteksi: foto ditolak (`FAST_REJECTED`) jika p(tolak) ≥ ambang; di bawahnya (ragu) lolos. Model = subfolder di `Vision:ModelsDirectory` (model card `task` berisi "classifier", tidak muncul di daftar model deteksi). Skor setiap foto dicatat di log `Fast reject classifier ...`. Kosong = nonaktif. Validasi silang fast-reject-v3 di ambang 0.7565: 1/65 foto layak tertolak, 72% foto tidak layak tertangkap |
| `Photo:MinCartonCount` / `MinCartonCoverage` | 5 / 0.08 | Fast reject sebelum OCR: foto ditolak (`FAST_REJECTED`) jika kardus terdeteksi < 5 atau total luas kotak kardus < 8% luas foto (bukan muatan, kontainer kosong, terlalu jauh). Gate yang menolak dicatat di log `Fast reject: gate ...`. 0 = nonaktif |
| `FrontLayer:MinWidthRatio` / `MaxGapRatio` | 0.6 / 0.35 | Filter lapisan belakang |
| `FrontLayer:MinTopHeightRatio` | 0.55 | Kotak teratas tumpukan yang tingginya < rasio ini × kardus di bawahnya dianggap lapisan belakang (0 = nonaktif) |
| `Upload:MaxFileSizeMb` | 10 | Batas upload |
| `Cors:AllowedOrigins` | `["*"]` | Origin yang boleh akses API. `"*"` = semua origin; untuk production isi daftar origin frontend, mis. `["https://planogram.example.com"]` |

| `Queue:Enabled` | `false` | Antrean job (lihat bagian Antrean). `true` membutuhkan `ConnectionStrings:StackInspection` dan tabel `inspection_job` |
| `Queue:MaxQueuedJobs` | 50 | Jumlah job antre maksimal, selebihnya 503 `QUEUE_FULL`. Env: `Queue__MaxQueuedJobs` |
| `Queue:ResultRetentionDays` | 3 | Lama job selesai dan hasilnya disimpan. Env: `Queue__ResultRetentionDays` |
| `Queue:MaxAttempts` / `StuckAfterMinutes` | 2 / 5 | Percobaan maksimal untuk error tak terduga; job `processing` lebih lama dari ini dianggap macet dan dipulihkan |
| `Queue:StoragePath` / `MinFreeDiskMb` | `jobs` (Docker: `/app/jobs`) / 2048 | Folder foto yang menunggu; upload ditolak `QUEUE_FULL` jika sisa disk di bawah batas (0 = tidak dicek) |
| `Queue:DefaultJobSeconds` | 12 | Perkiraan durasi per foto sebelum ada job sukses (setelah itu rata-rata 20 job terakhir) |

## Antrean (job)

Untuk foto yang datang bersamaan. `collect-sku` memproses satu foto pada satu waktu dan menolak sisanya (429);
endpoint job menerima semuanya dan memprosesnya berurutan.

| Endpoint | Fungsi |
|---|---|
| `POST /api/v1/stack-inspections/jobs` | Input sama dengan `collect-sku` → 202 + `jobId` |
| `GET /api/v1/stack-inspections/jobs/{jobId}` | Status; `result` (= response `collect-sku`) atau `error` |
| `GET /api/v1/stack-inspections/jobs?ids=a,b` | Status maksimal 50 job, tanpa `result` |

Klien: simpan `jobId`, lalu polling setiap 3–5 detik sampai `succeeded` atau `failed`. `error.code`
`PHOTO_NOT_INSPECTABLE` = minta foto ulang; `JOB_PROCESSING_FAILED` / `JOB_PHOTO_MISSING` = kirim ulang foto yang sama.
Untuk 503 `QUEUE_FULL`, ulangi setelah `Retry-After`.

Worker dan `collect-sku`/`preview` berbagi batas `Vision:MaxConcurrentInspections`, jadi selama antrean bekerja kedua
endpoint itu menjawab 429. Foto dihapus begitu job selesai (foto milik job macet yang gagal: paling lambat ±1 jam).

Mengaktifkan (`docker-compose.yml` berisi API + PostgreSQL, database tidak dibuka ke luar):

1. Isi environment dari `.env.example`, deploy dengan `Queue__Enabled=false`, isi volume `models`.
2. Buat tabel, sekali saja: `docker exec -i <container-db> sh -c 'psql -v ON_ERROR_STOP=1 -U "$POSTGRES_USER" -d "$POSTGRES_DB"' < database/scripts/001-create-inspection-job.sql`
3. Ubah `Queue__Enabled=true`, lalu deploy ulang.

Backup: `docker exec <container-db> sh -c 'pg_dump -U "$POSTGRES_USER" "$POSTGRES_DB"' > backup.sql`. Jangan menjalankan
`docker compose down -v`: perintah itu menghapus database dan folder model.

Test repository memakai PostgreSQL asli dan dilewati jika `TEST_STACK_INSPECTION_DB` (connection string database kosong
khusus test) tidak diatur.

## Folder model

File model **tidak di-commit** dan **tidak ikut di image** (sesuai brief). Lokasinya dari `Vision:ModelsDirectory`:

```
<Vision:ModelsDirectory>/
  carton-v1/
    carton-v1.onnx        ← hasil export Carton Trainer
    model-card.json       ← inputSize, recommendedThresholds, metrik, status
  carton-v2/
    ...
  carton-embed-v1/        ← embedder tampilan kardus (Vision:AppearanceModel), bukan model deteksi
    carton-embed-v1.onnx
    model-card.json
  label-loc-v1/           ← label locator (Vision:LabelLocatorModel), bukan model deteksi kardus
    label-loc-v1.onnx
    model-card.json
  fast-reject-v3/         ← classifier fast reject (Photo:ClassifierModel), bukan model deteksi
    fast-reject-v3.onnx
    model-card.json       ← task "fast-reject classifier ...", recommendedRejectThreshold
```

- Nama subfolder = nama model di `GET /api/v1/models`, dropdown Swagger, dan field `model` Collect SKU.
- Nama file `.onnx` diambil dari `model-card.json` (`onnx.file`); tanpa model card dipakai file `.onnx` pertama,
  dengan input size dan threshold default `Vision:*`.
- Model default: `Vision:DefaultModel` (misalnya env `Vision__DefaultModel=carton-v2`).
- Folder dipindai saat aplikasi start → setelah menambah/mengganti model, **restart** aplikasi.
- Session ONNX dibuat saat model pertama kali dipakai lalu disimpan di memori (±100–200 MB per model).

Menambah model baru: salin `carton-vN.onnx` dan `model-card.json` dari
`carton-trainer/registry/models/carton-vN/` ke `<ModelsDirectory>/carton-vN/`, lalu restart.

Embedder tampilan kardus: salin `carton-trainer/registry/models/carton-embed-vN/` (`.onnx` + `model-card.json`) ke
`<ModelsDirectory>/carton-embed-vN/` dan set `Vision:AppearanceModel`. Model card `task` "carton appearance embedder"
membuatnya tidak muncul di daftar model deteksi. Input `[N,3,192,192]` RGB 0–1 (crop kotak kardus, resize langsung
INTER_AREA), output `embedding` `[N,216]` sudah dinormalisasi L2.
Jika folder model tidak ada, inferensi tampilan dilewati (warning di log), Collect SKU tetap berjalan.

Recognizer teks (`Vision:LabelRecognizerModel`): `ppocr-rec-v4/ch_PP-OCRv4_rec_infer.onnx` (±10 MB) + `model-card.json`.
Model **bukan buatan kita**: PP-OCRv4 rec dari PaddleOCR (Baidu), lisensi Apache-2.0, diambil dari paket Python
`rapidocr-onnxruntime` 1.4.4 (`site-packages/rapidocr_onnxruntime/models/`). Daftar karakter dibaca dari metadata
model. Input `[N,3,48,W]` BGR (x/255 − 0.5)/0.5, output `[N,T,6625]` CTC (indeks 0 = blank).

Detektor karung: salin `carton-trainer/registry/models/sack-vN/` (`.onnx` + `model-card.json`) ke
`<ModelsDirectory>/sack-vN/` dan set `Vision:SackModel`. YOLOX 1 kelas, format sama dengan model kardus. Satu kotak =
satu **blok** karung (bukan per karung). Blok karung jadi cell `objectType` `Sack` (`sku` kosong, `readStatus`
`NotApplicable`): tidak dibaca OCR, tidak masuk `distinctSkus`/`skuSummary`, tidak dinilai Analyze, tetapi ikut
`restsOn`/`stacks` dan dihitung di gate deteksi. Ukuran blok = `boundingBox` dalam px foto (tinggi cm dihitung tim scoring).

Label locator: salin `carton-trainer/registry/models/label-loc-vN/` (`.onnx` + `model-card.json`) ke
`<ModelsDirectory>/label-loc-vN/` dan set `Vision:LabelLocatorModel`. Folder dengan nama itu (atau model card `task`
berisi "locator") tidak muncul di daftar model deteksi. Input `[1,3,320,320]` BGR 0–255: crop kotak kardus dari foto
asli, perkecil INTER_AREA sampai sisi terpanjang 384 px, lalu letterbox YOLOX (kiri-atas, isi 114); output
`[1,2100,6]` YOLOX. Label tegak (diputar 90°) dibaca setelah diputar (lihat `LabelLocatorRotatedMinConfidence`).

Classifier fast reject: salin folder `carton-trainer/registry/models/fast-reject-vN/` (cukup `.onnx` +
`model-card.json`) ke `<ModelsDirectory>/fast-reject-vN/`, set `Photo:ClassifierModel` dan
`Photo:ClassifierRejectThreshold` (= `recommendedRejectThreshold` di model card), lalu restart. Jika folder tidak
ada padahal `Photo:ClassifierModel` terisi, Collect SKU gagal 500 — kosongkan setting untuk menonaktifkan.
Input `images` `[1,3,320,320]` float32 RGB 0–1 (resize langsung tanpa letterbox, INTER_AREA), output `probs` `[1,2]`,
index 1 = p(tolak).

## Format model (YOLOX dari Carton Trainer)

Input `images` `[1,3,S,S]` float32 BGR **tanpa normalisasi**, letterbox di **kiri atas** dengan padding 114.
Output `output` `[1,N,6]` = `cx, cy, w, h, objectness, classScore` (piksel kanvas); skor = objectness × classScore.
Implementasi: `src/StackInspection.Infrastructure/Vision` (`LetterboxGeometry`, `YoloxPostprocessor`) —
diuji terhadap nilai referensi Python Carton Trainer.

## Publish

Runtime native dipilih otomatis sesuai target (paket runtime ada di project Api dengan kondisi `RuntimeIdentifier`).
Jika restore dijalankan terpisah, sertakan `-p:RuntimeIdentifier=<rid>`; tanpa itu library native tidak ikut dan API
gagal dengan `Unable to load shared library 'paddle_inference_c'`.

```bash
dotnet publish src/StackInspection.Api -c Release -r linux-x64 --self-contained false -o out/linux
dotnet publish src/StackInspection.Api -c Release -r win-x64   --self-contained false -o out/win
```

Model tidak ikut ter-publish: siapkan folder model di server dan arahkan `Vision:ModelsDirectory` ke sana.

### Windows Server + IIS

1. Pasang **ASP.NET Core 8 Hosting Bundle**.
2. Publish `-r win-x64`, salin ke folder situs. Siapkan folder model, misalnya `D:\StackInspection\models\carton-v1\`,
   lalu set `Vision__ModelsDirectory=D:\StackInspection\models` (environment variable app pool / `web.config`).
3. App pool: **No Managed Code**, **Enable 32-Bit Applications = False** (library native hanya 64-bit).
4. CPU harus mendukung AVX2 (runtime Paddle MKL). Jika tidak, ganti ke `Sdcb.PaddleInference.runtime.win64.openblas-noavx`.
5. ⚠️ Belum diuji di Windows: `onnxruntime.dll` milik Paddle tertimpa versi 1.30 milik Microsoft.ML.OnnxRuntime
   saat publish; perlu uji start-up + OCR di server Windows.

### Linux (Docker / Coolify)

```bash
docker build -t stack-inspection-api .
docker run -p 8080:8080 -v /data/stack-inspection/models:/app/models:ro stack-inspection-api
```

- Image berbasis `mcr.microsoft.com/dotnet/aspnet:8.0` + `libgomp1`. OpenCV memakai varian **slim** (tanpa GUI),
  sehingga tidak butuh GTK/X11.
- Model tidak ikut di image: pasang folder model ke `/app/models` (Coolify: *Persistent Storage*, read-only),
  lalu salin file model ke folder host lewat SSH/SFTP (`scp`).
- CPU harus mendukung **AVX2** (runtime Paddle MKL): cek `grep -c avx2 /proc/cpuinfo`.
- Port 8080, health check `GET /health`.

## Status

| Item | Status |
|---|---|
| Kedua endpoint dengan fake vision, sesuai fixture (41.67) | ✅ |
| Unit + integration test | ✅ 66 lulus |
| Swagger contoh 200 (kedua endpoint), request Analyze, 422 | ✅ |
| DTO C# ↔ TypeScript | ✅ |
| Vision asli di Linux (Coolify) | ⏳ menunggu deploy |
| Vision asli di Windows + IIS | ⏳ belum diuji |
