# 3. Idempotency keys in the same transaction

**Status:** accepted

## Context

When a connection drops, the client can't tell whether its payment went through. Sending it again might pay twice.

## Decision

Every request that moves money needs an `Idempotency-Key`. The key is inserted in the same database transaction as the
ledger entries, before anything else. Its primary key (user and key) makes a simultaneous duplicate wait for the first.

- Same key and same details: the first receipt, with `Idempotency-Replayed: true`.
- Same key and different details: 422.
- The first attempt failed: its key was rolled back, so it can be tried again.

Details are compared by hash. The PIN is left out of the hash, because a six-digit number is easy to recover from one.

## Consequences

- There is no moment when the money has moved but the key isn't saved, as there could be with a separate cache.
- A replay shows the receipt as it is now. If the payment has since been reversed, it says so.
- Keys are kept for ever. A real system would delete them after an agreed time.
