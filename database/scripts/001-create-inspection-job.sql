-- Antrean inspeksi foto (Queue:Enabled). Dijalankan manual SEKALI di database stack_inspection:
--   psql -v ON_ERROR_STOP=1 -d stack_inspection -f 001-create-inspection-job.sql
BEGIN;

CREATE TABLE inspection_job (
  id              uuid         PRIMARY KEY,
  status          varchar(16)  NOT NULL DEFAULT 'queued'
                  CONSTRAINT ck_inspection_job_status CHECK (status IN ('queued', 'processing', 'succeeded', 'failed')),
  model           varchar(128),
  candidate_skus  text[]       NOT NULL DEFAULT '{}',
  image_path      varchar(512),
  result          jsonb,
  error           jsonb,
  attempt_count   int          NOT NULL DEFAULT 0,
  created_at      timestamptz  NOT NULL DEFAULT now(),
  started_at      timestamptz,
  finished_at     timestamptz,
  duration_ms     int
);

COMMENT ON COLUMN inspection_job.image_path IS 'Nama file foto di Queue:StoragePath; null setelah job selesai (foto dihapus)';
COMMENT ON COLUMN inspection_job.result IS 'CollectSkuResponse, hanya untuk status succeeded';
COMMENT ON COLUMN inspection_job.error IS 'InspectionJobErrorDto, hanya untuk status failed';

CREATE INDEX ix_inspection_job_queued ON inspection_job (created_at, id) WHERE status = 'queued';
CREATE INDEX ix_inspection_job_processing ON inspection_job (started_at) WHERE status = 'processing';
CREATE INDEX ix_inspection_job_finished_at ON inspection_job (finished_at);

COMMIT;
