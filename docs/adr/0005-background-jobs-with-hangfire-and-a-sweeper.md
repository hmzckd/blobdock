# 0005. Background jobs with Hangfire, and a sweeper instead of an outbox

## Status

Accepted

## Context

Thumbnails, expired uploads and deleted files are handled outside the HTTP request. The API commits the file row
and then queues a thumbnail job. These are two writes: if the process stops between them, the file exists but no
job was queued. The classic answer is a transactional outbox: write the job into the same database transaction and
let a relay deliver it.

## Decision

- Background work runs in a separate process, `BlobDock.Worker`, with Hangfire. Jobs live in PostgreSQL (schema
  `hangfire`); the API only enqueues.
- Failed thumbnail jobs are retried three times. Permanent problems (not an image, broken, too many pixels, too
  large) end the job with `NONE` or `FAILED` instead of throwing.
- Three recurring jobs keep the data honest:
  - `expire-uploads` (hourly): uploads still `IN_PROGRESS` or `COMPLETING` after `expires_at` become `EXPIRED`,
    their multipart upload is aborted, and a half-joined object without a file row is removed.
  - `purge-deleted-files` (every 10 minutes): objects of deleted files are removed from storage.
  - `requeue-thumbnails` (every 10 minutes): files whose thumbnail is still `PENDING` after 10 minutes are queued
    again.
- The last job is our answer to the lost-enqueue problem: a **sweeper** instead of an outbox. The thumbnail job is
  idempotent, so queuing it twice is harmless. If enqueueing fails in the API, the API logs it and still answers
  `201`.

## Consequences

- One library gives queues, retries, schedules and a dashboard; no message broker to run.
- A lost thumbnail is late by at most about 20 minutes, never lost.
- The sweeper only works because the state that "something is still to do" (`PENDING`) is in our own tables.
  For work that has no such state, an outbox would still be needed (see LedgerPay).
- Deleting a file is two steps: the row is marked at once (downloads stop), the bytes go later.
