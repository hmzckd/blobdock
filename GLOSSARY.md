# Glossary

| Term | Meaning in BlobDock |
| --- | --- |
| **Blob** | The raw bytes of a file, without any meaning attached. |
| **Object storage** | A store that keeps blobs under a key, like `files/0193...`, instead of in folders on a disk. Amazon S3 is the best known one. |
| **S3 API** | The HTTP API that Amazon S3 offers. Many other stores speak it too, so the same client code works against all of them. |
| **RustFS** | An open source object store that speaks the S3 API. BlobDock runs it locally in Docker. |
| **Bucket** | A named container of objects in object storage. BlobDock uses one bucket, `blobdock`. |
| **Object key** | The name of one object inside a bucket. |
| **Metadata** | Facts about a file: its name, size, hash and state. BlobDock keeps metadata in PostgreSQL and the bytes in object storage. |
| **Controller** | A class that groups related HTTP endpoints in ASP.NET Core. Each public method with an `[HttpGet]`-style attribute is one endpoint. |
| **Health check** | An endpoint (`/health`) that says whether the service and the systems it depends on are working. |
| **Path-style addressing** | Calling the store as `http://host:9000/blobdock/key` instead of `http://blobdock.host:9000/key`. Local S3 stores need it (`ForcePathStyle = true`). |
| **Upload session** | One row in `uploads`: a file that is being uploaded in parts and is not finished yet. |
| **Part** | One numbered piece of an upload (`upload_parts`). Parts are numbered from 1. |
| **Migration** | A versioned schema change (EF Core migrations in `src/BlobDock.Core/Data/Migrations`). The API applies them on startup. |
| **Testcontainers** | A library that starts real Docker containers (PostgreSQL, RustFS) for the tests and removes them afterwards. |
| **Multipart upload** | The S3 way to upload a big object in numbered parts: start it (`CreateMultipartUpload`), send parts (`UploadPart`), then join them (`CompleteMultipartUpload`) or cancel it (`AbortMultipartUpload`). |
| **API key** | A shared secret in the `X-Api-Key` header. Every `/api/...` endpoint needs it; `/health` and signed download links do not. |
| **ProblemDetails** | The standard JSON error format (RFC 9457): `type`, `title`, `status`, `detail`. Every BlobDock error uses it. |
| **SHA-256** | A hash function. The same bytes always give the same 64 hex characters; changing one byte changes the result completely. Used to detect damaged parts and files. |
| **Streaming** | Processing data piece by piece as it arrives, instead of loading all of it into memory first. |
| **Spooling** | Writing a stream to a temporary file so it can be read again from the start. |
| **Idempotent** | Doing the same request twice has the same effect as doing it once. Sending a part again is idempotent. |
| **ETag** | A short tag the object store returns for every stored part or object. Joining a multipart upload needs the ETag of each part. |
| **Stored file** | A row in `files`. A file exists only after its upload was completed and its SHA-256 matched. |
| **Conditional update** | `UPDATE ... WHERE id = @id AND status = 'IN_PROGRESS'`. Only one of many concurrent requests can change the row; the others see 0 rows changed. |
| **Race condition** | A bug that only shows when two requests run at the same time and the result depends on which one is faster. |
| **Signed link** | A download URL that carries its own proof: `/d/{fileId}?v=original&exp=...&kid=k1&sig=...`. The server recomputes the signature; if it matches and `exp` is in the future, the download is allowed. Nothing is stored in the database. |
| **HMAC-SHA256** | A signature made from a secret key and a message. Without the key nobody can produce a valid signature, and changing one character of the message changes the signature. |
| **Key id (`kid`)** | The name of the signing key a link was made with. It lets us add a new key, sign new links with it and still accept old links until the old key is removed (key rotation). |
| **Variant** | Which bytes a link opens: `original` (the uploaded file) or `thumbnail`. It is part of the signed message, so it cannot be changed in the URL. |
| **Constant-time comparison** | `CryptographicOperations.FixedTimeEquals`: compares two byte arrays in the same time whether the first or the last byte differs, so timing does not leak how much of a guess was right. |
| **Range request** | `Range: bytes=600-` asks for only part of a file. The answer is `206 Partial Content` with `Content-Range: bytes 600-999/1000`. This is how a broken download continues. |
| **`If-Range`** | "Send me the range only if the file is still the one with this ETag; otherwise send the whole file." It stops a resumed download from gluing two different files together. |
| **`nosniff`** | `X-Content-Type-Options: nosniff` tells the browser to trust our `Content-Type` and not guess, so an uploaded HTML file is never run as a page. |
| **Background job** | Work that runs outside the HTTP request, so the user does not wait for it. Creating a thumbnail is one. |
| **Worker** | `BlobDock.Worker`, a separate process that runs background jobs. The API only puts jobs into the queue. |
| **Hangfire** | A .NET library for background jobs. Jobs are stored in PostgreSQL (schema `hangfire`), retried on failure and shown on a dashboard (`/hangfire` in development). |
| **Magic bytes** | The first bytes of a file that tell its real format, for example `89 50 4E 47` for PNG. We trust them, not the `Content-Type` the client sent. |
| **Thumbnail** | A small WebP copy of an image, at most 256 pixels wide, stored as `thumbnails/{fileId}.webp`. |
| **Image bomb** | A small file that decodes into a huge image and fills the memory. We check the pixel count before decoding. |
| **Recurring job** | A job Hangfire runs on a schedule (cron). BlobDock has `expire-uploads`, `purge-deleted-files` and `requeue-thumbnails`. |
| **Sweeper** | A recurring job that looks for work that should have happened but did not (a thumbnail still `PENDING` after 10 minutes) and queues it again. |
| **Soft delete** | Deleting by setting `deleted_at` instead of removing the row. The file disappears from the API at once; its bytes are removed later. |
| **Checkpoint file** | A small file next to the source (`photo.jpg.blobdock-upload`) where the CLI writes the upload id, size and hash. Running the same command again reads it and continues the same upload. Downloads keep the ETag in `<target>.blobdock-download`. |
| **Retry with backoff** | When a call fails for a reason that may pass (5xx, 408, 429, a broken connection), the CLI waits and tries again: 1 s, 2 s, 4 s, 8 s, up to 5 attempts. |
| **Jitter** | A small random delay added to each backoff wait, so many clients that failed at the same moment do not all retry at the same moment. |
| **Parallel upload** | Sending several parts at the same time (`--parallel 4`). Parts are independent, so the order they arrive in does not matter. |
| **Docker image** | A packaged, runnable copy of a program with everything it needs. BlobDock has two: the API and the worker, built from one `Dockerfile`. |
| **Multi-stage build** | A `Dockerfile` with several `FROM` lines. The first stage has the full .NET SDK and compiles the code; the final stages copy only the compiled output onto the smaller ASP.NET Core runtime image. |
| **Compose profile** | A label on compose services that keeps them off by default. `docker compose up` starts only PostgreSQL and RustFS; `docker compose --profile app up` also starts the API and the worker. |
