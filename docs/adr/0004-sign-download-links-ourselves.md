# 0004. Sign download links ourselves and stream downloads through the API

## Status

Accepted

## Context

Files must be shareable for a limited time without handing out the API key. S3 compatible stores can create
presigned URLs themselves, so a client could download straight from the object store.

## Decision

- The API signs links with HMAC-SHA256 over `fileId`, `variant` and `exp`, with a key chosen by `kid`.
  Default lifetime 15 minutes, maximum 24 hours.
- `GET /d/{fileId}` checks the signature and the expiry, then streams the object from the object store.
- Downloads support a single `Range` (`206 Partial Content`, `416` outside the file) and `If-Range` with the
  file's SHA-256 as the `ETag`, so a broken download can continue without mixing two versions of a file.
- Responses are sent as attachments with `X-Content-Type-Options: nosniff`, so a browser never runs an uploaded
  HTML or script file as part of our site.

## Consequences

- The object store stays private; it never needs to be reachable from clients.
- A deleted file stops downloading at once, even with a link that has not expired, because the API checks the
  database on every download.
- Every downloaded byte passes through the API. At large scale a presigned URL to the object store (or a CDN)
  would take that load off the API; the signing and expiry logic would stay the same.
- A single link cannot be revoked before it expires except by deleting the file or removing its signing key.
