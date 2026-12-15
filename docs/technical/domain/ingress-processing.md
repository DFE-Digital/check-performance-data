# Ingress processing

`CsvSchemaFileProcessor` (Infrastructure) validates the supplier CSV files of an exercise. It then
writes one JSON file for each school. The memory that a run uses does not grow with the number of
rows. A file of 400,000 pupil rows runs in about 120 MB of managed heap.

## Flow of a run

For each dataset slot, in slot order:

1. **Download.** The CSV blob goes to a blob in the private temporary container. The SHA-256
   checksum is calculated while the blob streams, so the blob is read once. The schema is small, so it stays in memory.
   A missing blob, a read failure and a checksum mismatch fail the run with the failure codes
   `InputNotFound`, `InputReadFailed` and `ChecksumMismatch`.
2. **Partition.** `CsvSchoolPartitioner` reads the CSV once. It checks the header, the column count
   and blank rows. It hashes the school key (FNV-1a, so the bucket is the same in every process) and
   appends the row to one of 256 bucket blobs. Each bucket line is one JSON array, so a quoted
   field with line breaks stays on one line. The partitioner keeps the row count of each school, in
   the order that the schools first appear in the file.
3. **Transform.** The processor reads one bucket, groups its rows by school, and deletes the bucket
   blob. For each school it applies the schema steps and calls `IsValid` once. The licensed
   Newtonsoft.Json.Schema package counts each call, so one call for each school keeps the count low.
4. **Spool.** A valid school goes to a spool blob for its dataset. A run with an error, or a
   validate-only run, spools nothing.

When every dataset is valid, the write phase reads the spool blobs of each school, merges them in
dataset order, and uploads the blobs. The blob names, the `releaseId` rules and the rollback on a
write failure do not depend on the spool. Nothing is saved unless every dataset is valid.

The rows of a school must fit in memory. A school has a few thousand pupils at most.

## Order of output

Buckets are read in hash order. The error log, the summary and the school list still follow the
order in which the schools first appear in the file, then the sample schools. The "Validating"
progress messages follow bucket order. Their totals are the same as for a file read in one piece.

## Sample schools

The rows of a school that sees sample data are not written to a bucket. The summary still counts
them. The generated rows form extra school groups that the processor reads after the buckets.

## Temporary blobs

`IngressWorkspace` makes one blob container for each run on the app storage account. The name is
`cpd-ingress-` and a random id. The temporary blobs hold pupil data, so the workspace has these rules:

- The container is never public.
- Every blob name is random. No name holds data.
- The run deletes the container when it ends, on success, failure or cancellation.
- At the start of a run the processor deletes `cpd-ingress-` containers that are more than one day
  old. This removes the containers that a crash leaves behind.

Bucket blobs are append blobs. `IngressWorkspace.TempBlobWriter` buffers the rows and appends them
in blocks of 1 MiB, so a row does not cost one request. The app host disk holds no pupil data. The
storage identity of the app needs permission to create and delete containers.
