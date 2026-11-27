# 0001. Keep bytes in object storage and metadata in PostgreSQL

## Status

Accepted

## Context

BlobDock stores files of up to 5 GB. For every file we need two kinds of data: the bytes themselves, and facts about
them (name, size, hash, upload state, thumbnail state). The facts are small and are queried and updated often. The
bytes are large, written once and read as a stream.

## Decision

- The bytes go to an object store that speaks the S3 API. Locally this is RustFS in Docker. The API talks to it with
  the official AWS SDK for .NET (`AWSSDK.S3`).
- The metadata goes to PostgreSQL.
- The API sits in front of both. Clients never talk to the object store directly.

## Consequences

- PostgreSQL stays small, fast to back up and easy to query. Large files never pass through a database transaction.
- Because the code only uses the S3 API, moving to Amazon S3 or any other S3 compatible store is a configuration
  change (endpoint, keys), not a code change.
- Every write now touches two systems that cannot share one transaction. Each step that writes to both has to decide
  which side is written first and how a half-finished write is cleaned up. Later ADRs describe these choices.
