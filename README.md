# BlobDock

BlobDock is an S3-like file storage service built with .NET 10, PostgreSQL and an S3-compatible object store. Large files are uploaded in numbered parts, so a dropped connection only costs the part that was in flight. Downloads go through time-limited signed links that support resuming with `Range`, and a background worker makes thumbnails for images. I built it to cover what makes file storage hard: files too big for memory, two requests racing to finish the same upload, links that must not be forged or stretched, and work that has to happen later without being lost.

[![CI](https://github.com/hmzckd/blobdock/actions/workflows/ci.yml/badge.svg)](https://github.com/hmzckd/blobdock/actions/workflows/ci.yml)

## What it includes

- Multipart uploads of up to 5 GB in 5–64 MB parts, each checked with SHA-256 before it reaches storage
- A whole-file SHA-256 check on complete, read back from storage rather than trusted from the client
- Upload states changed only by conditional `UPDATE`s, so concurrent `complete` and `abort` calls cannot both win (shown first with a failing test)
- HMAC-signed download links with a key id for rotation, a 15 minute default and a 24 hour maximum
- Downloads with `Range`, `If-Range` and `HEAD`, streamed from storage without buffering, served as attachments with `nosniff`
- A Hangfire worker that makes 256 px WebP thumbnails, detects images by their magic bytes and refuses image bombs before decoding
- Recurring jobs that expire stale uploads, purge the bytes of deleted files and requeue thumbnails that were missed
- A `blobdock` command-line client that resumes uploads and downloads where they stopped and retries with backoff and jitter
- Integration tests on real PostgreSQL and RustFS containers with Testcontainers, and CI that also builds and starts the Docker images

## How it fits together

```mermaid
flowchart LR
    cli([blobdock CLI or any HTTP client])

    subgraph api [BlobDock.Api]
        uploads[Uploads<br/>parts, complete, abort]
        files[Files<br/>details, links, delete]
        download[Download /d/id<br/>signature, Range]
    end

    subgraph worker [BlobDock.Worker]
        thumbs[Thumbnail job]
        jobs[Recurring jobs<br/>expire, purge, requeue]
    end

    db[(PostgreSQL<br/>uploads, parts, files,<br/>hangfire schema)]
    store[(RustFS<br/>S3 API)]

    cli -->|X-Api-Key| uploads
    cli -->|X-Api-Key| files
    cli -->|signed link| download
    uploads --> db
    uploads -->|multipart upload| store
    uploads -->|enqueue thumbnail| db
    files --> db
    download --> db
    download -->|byte range| store
    db -->|job| thumbs
    thumbs --> store
    jobs --> db
    jobs --> store
```

The bytes live in object storage under `files/{id}` and `thumbnails/{id}.webp`. PostgreSQL holds everything about them: names, sizes, hashes and states. The API and the worker are separate processes that share the database; Hangfire keeps its queue in the `hangfire` schema of the same PostgreSQL.

## How an upload moves

```mermaid
stateDiagram-v2
    [*] --> IN_PROGRESS: POST /api/uploads
    IN_PROGRESS --> COMPLETING: POST complete (claimed by one request)
    COMPLETING --> COMPLETED: parts joined, SHA-256 matches
    COMPLETING --> IN_PROGRESS: parts missing
    COMPLETING --> ABORTED: SHA-256 does not match
    IN_PROGRESS --> ABORTED: DELETE
    IN_PROGRESS --> EXPIRED: 24 hours old
    COMPLETING --> EXPIRED: stuck for 24 hours
```

Every arrow is one `UPDATE uploads SET status = @to WHERE id = @id AND status = @from`. When two requests try the same move, PostgreSQL lets one of them change the row; the other changes nothing and gets `409`. The slow work (joining up to 5 GB and hashing it) happens after the claim, without holding a lock.

## Stack

| Area | Technology |
| --- | --- |
| API | ASP.NET Core 10 controllers on .NET 10 |
| Database | PostgreSQL 18, EF Core 10 with Npgsql, EF Core migrations |
| Object storage | RustFS (S3 API), AWS SDK for .NET |
| Background jobs | Hangfire with PostgreSQL storage, in a separate .NET Worker Service |
| Images | SkiaSharp (MIT), WebP output |
| Tests | xUnit v3, WebApplicationFactory, Testcontainers, FakeTimeProvider |
| CI | GitHub Actions: tests, then building and starting the Docker images |

RustFS stands in for MinIO, whose official Docker image is no longer available on Docker Hub. Any S3-compatible store works by changing `Storage:ServiceUrl`.

## Repository layout

```text
.
├── src/
│   ├── BlobDock.Api/        HTTP API: uploads, files, signed links, downloads, Hangfire dashboard
│   ├── BlobDock.Worker/     Hangfire server: thumbnail job and recurring maintenance jobs
│   ├── BlobDock.Core/       shared entities, DbContext, migrations, storage client, job contracts
│   └── BlobDock.Cli/        the blobdock command-line client
├── tests/BlobDock.Tests/    integration tests against real PostgreSQL and RustFS
├── docs/adr/                architecture decision records
├── GLOSSARY.md              terms used in the code
├── Dockerfile               one build, two images: api and worker
└── compose.yaml             PostgreSQL and RustFS, plus the API and the worker with the app profile
```

## Run with Docker

Docker Desktop is the only requirement:

```powershell
docker compose --profile app up --build
```

The first build takes a few minutes.

| What | Where |
| --- | --- |
| API | `http://localhost:5090` (header `X-Api-Key: dev-api-key-0123456789`) |
| Health check | `http://localhost:5090/health` |
| Hangfire dashboard | `http://localhost:5090/hangfire` |
| RustFS console | `http://localhost:9001` (user `blobdock`, password `blobdock-secret`) |
| PostgreSQL | `localhost:5437` (user, password and database `blobdock`) |

The containers run in the `Development` environment, which turns on the Hangfire dashboard and uses the development API key and signing key from `appsettings.Development.json`. A real deployment leaves the environment unset, sets `ApiKey__Key` and `Signing__Keys__*` from secrets, and has no dashboard.

`docker compose --profile app down -v` stops everything and deletes the data.

### Try it

With the .NET 10 SDK, build the client once:

```powershell
dotnet build src/BlobDock.Cli
$blobdock = ".\src\BlobDock.Cli\bin\Debug\net10.0\blobdock.exe"
```

Upload a file, press `Ctrl+C` halfway, and run the same command again. It continues with the missing parts:

```powershell
& $blobdock upload .\video.mp4
```

```text
Resuming upload 01a21db5-cd25-7413-8954-1ef65cca6ab9
Upload 01a21db5-cd25-7413-8954-1ef65cca6ab9: 29/39 parts already there
...
File 01a21dc0-26b7-7647-be93-108e1af115a3 stored (1073741824 bytes, sha256 a7ca33...)
```

Get a signed link and download it. A stopped download also continues where it stopped:

```powershell
$url = & $blobdock link <fileId> --minutes 15
& $blobdock download $url .\copy.mp4
```

Upload an image and ask for its thumbnail a few seconds later:

```powershell
& $blobdock upload .\photo.jpg
Invoke-RestMethod http://localhost:5090/api/files/<fileId> -Headers @{ "X-Api-Key" = "dev-api-key-0123456789" }
& $blobdock link <fileId> --thumbnail
```

In a local test with everything in Docker, a 1 GB file uploaded in about 11 seconds with 4 parts in parallel and downloaded in about 4 seconds, while the API container stayed around 240 MB of memory (`docker stats`). Parts pass through a temporary file and downloads are streamed, so the memory does not grow with the file size.

## Develop locally

With the .NET 10 SDK installed, start only PostgreSQL and RustFS and run the two processes from the source:

```powershell
docker compose up -d
dotnet run --project src/BlobDock.Api
dotnet run --project src/BlobDock.Worker
```

The API listens on `http://localhost:5090`, applies migrations and creates the bucket on start.

## Checks

The tests need the .NET 10 SDK and a running Docker, because they start their own PostgreSQL and RustFS containers:

```powershell
dotnet test
```

They cover the upload protocol and its limits, concurrent `complete` and `abort` calls, a client that disconnects while completing, signed links and key rotation, `Range` and `If-Range` downloads, thumbnails for real and fake images, the recurring jobs with a fake clock, a real Hangfire server picking up a job the API enqueued, and the CLI resuming uploads and downloads.

## API overview

Everything under `/api` needs the `X-Api-Key` header. Errors are `application/problem+json` (RFC 9457).

| Endpoint | Purpose |
| --- | --- |
| `POST /api/uploads` | Start an upload: `fileName`, `size`, `partSize`, `contentType`. Returns the upload id and the part count |
| `GET /api/uploads/{id}` | Status, received parts and `missingParts` |
| `PUT /api/uploads/{id}/parts/{n}` | Send part `n` as `application/octet-stream` with `X-Content-SHA256`. Sending a part again replaces it |
| `POST /api/uploads/{id}/complete` | Join the parts and check the file `sha256`. Returns the file id |
| `DELETE /api/uploads/{id}` | Abort an upload in progress |
| `GET /api/files/{id}` | File details and thumbnail status (`PENDING`, `READY`, `NONE`, `FAILED`) |
| `POST /api/files/{id}/links` | Create a signed link: `expiresInSeconds` (default 900, at most 86,400) and `variant` (`original` or `thumbnail`) |
| `DELETE /api/files/{id}` | Delete a file. It disappears at once; the worker removes its bytes later |
| `GET`, `HEAD /d/{id}?v=&exp=&kid=&sig=` | Download through a signed link. No API key; supports `Range` and `If-Range` |
| `GET /health` | PostgreSQL and storage status |

| Status | When |
| --- | --- |
| `400` | Invalid request, for example a part size outside 5–64 MB, a file over 5 GB or more than 1,000 parts |
| `401` | Missing or wrong API key |
| `403` | Forged, changed or expired download link |
| `404` | Unknown or deleted upload or file |
| `409` | The upload is not in progress, parts are missing, or the thumbnail is not ready |
| `413` | A part larger than its expected size |
| `416` | A `Range` outside the file |
| `422` | A part or file SHA-256 that does not match the bytes |

## Design decisions

Each decision has a short record in [`docs/adr/`](docs/adr/) with its reasons and consequences.

| ADR | Decision |
| --- | --- |
| [0001](docs/adr/0001-keep-bytes-in-object-storage-and-metadata-in-postgres.md) | Bytes in object storage, everything about them in PostgreSQL |
| [0002](docs/adr/0002-own-multipart-upload-protocol.md) | Our own multipart upload protocol on top of S3 multipart uploads, instead of tus |
| [0003](docs/adr/0003-change-upload-state-with-conditional-updates.md) | Upload states change only through conditional updates, not row locks |
| [0004](docs/adr/0004-sign-download-links-ourselves.md) | Download links signed by the API with HMAC, and bytes served through the API |
| [0005](docs/adr/0005-background-jobs-with-hangfire-and-a-sweeper.md) | Hangfire for background work, with a sweeper instead of an outbox |

## Non-goals

- User accounts and per-user permissions: one API key protects the API
- Content deduplication: two uploads of the same bytes are stored twice
- Serving downloads straight from object storage with presigned S3 URLs (the alternative in ADR 0004)

## Roadmap

- Presigned S3 URLs so large downloads do not pass through the API
- Per-client API keys with storage quotas
- Thumbnails for the first frame of videos and the first page of PDFs
- Metrics for upload sizes, job durations and failures
