# 0003. Change the upload state with conditional updates

## Status

Accepted

## Context

`complete` and `abort` first checked the state in memory and then wrote it back. Two requests that arrive at the
same time both read `IN_PROGRESS` and both go ahead. A test with ten concurrent `complete` calls showed one `201`
and nine `500` (duplicate key on `files`). A `complete` racing an `abort` could leave a stored file behind an
aborted upload.

Options:

1. Lock the row with `SELECT ... FOR UPDATE` and keep the transaction open for the whole request.
2. Optimistic concurrency with a version column (`xmin` in PostgreSQL) and retry on conflict.
3. A conditional update: `UPDATE uploads SET status = 'COMPLETING' WHERE id = @id AND status = 'IN_PROGRESS'`.

## Decision

Every state change is one conditional update (`MoveAsync(id, from, to)`); the request that changed one row won,
every other request gets `409`. `complete` first moves the upload to `COMPLETING`, does the slow work (joining the
parts, hashing the file) without holding any lock, and then moves it to `COMPLETED` in the same transaction that
inserts the file row. If anything fails on the way, it moves the upload back to `IN_PROGRESS` or to `ABORTED`.

## Consequences

- No database lock or transaction is held while the object store joins and hashes up to 5 GB.
- There is no retry loop; the loser is told the truth (`409`, with the current state).
- The extra `COMPLETING` state is visible to clients and covers "someone is finishing this upload right now".
- If the process dies while an upload is `COMPLETING`, the upload stays there. The expiry job (BD-10) cleans up
  uploads that are still `IN_PROGRESS` or `COMPLETING` after their expiry time.
