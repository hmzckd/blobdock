# 0002. Our own multipart upload protocol, modelled on S3

## Status

Accepted

## Context

Clients must be able to upload files of up to 5 GB over unreliable connections, and continue after a failure
without sending the whole file again. Two common options exist:

- **tus**, an open resumable upload protocol with a ready-made .NET server library.
- **S3 multipart upload**, where the client starts an upload, sends numbered parts in any order and finally asks
  the server to join them.

## Decision

BlobDock offers its own small HTTP API that follows the S3 multipart model and maps each call onto a real S3
multipart upload:

| BlobDock | Object storage |
| --- | --- |
| `POST /api/uploads` | `CreateMultipartUpload` |
| `PUT /api/uploads/{id}/parts/{n}` | `UploadPart` |
| `GET /api/uploads/{id}` | (our own `upload_parts` table) |
| `POST /api/uploads/{id}/complete` | `CompleteMultipartUpload` |
| `DELETE /api/uploads/{id}` | `AbortMultipartUpload` |

Rules for a part:

- Parts are 5 to 64 MB (S3 requires at least 5 MB for every part except the last), at most 1,000 parts and 5 GB.
- Every part comes with an `X-Content-SHA256` header. The API computes the hash while it reads the body and rejects
  a mismatch with `422` before anything reaches the object store.
- The body is spooled to a temporary file, never held in memory. The AWS SDK needs a seekable stream to sign and
  retry the request, and the request body is not seekable.
- Sending a part again replaces it (`INSERT ... ON CONFLICT DO UPDATE`), so retrying a part is always safe.

## Consequences

- We own the parts that matter in an interview: checksums, retries, resuming, part limits.
- Any client that knows S3 multipart uploads finds the API familiar.
- Each part is written to local disk once before it goes to the object store. This costs disk I/O but keeps
  memory flat: at most 64 MB of temporary disk per concurrent part.
- We do not get the tus ecosystem (ready-made JavaScript and mobile clients).
