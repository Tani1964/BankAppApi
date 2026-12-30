# 2. Row locks for payments

**Status:** accepted

## Context

If two payments read a balance of 100 at the same moment, both can decide that spending 100 is fine.

## Options

- **Optimistic:** let both try, and make the second fail because the row's version changed. Under load, valid payments fail and need retries.
- **Serializable transactions:** correct, but also needs retries.
- **Row locks** (`SELECT ... FOR UPDATE`): the second payment waits a few milliseconds, then sees the new balance.

## Decision

Use row locks for anything that changes an account, always taken in id order so that opposite
transfers can't deadlock. Accounts also have a version column, so code that forgets the lock fails
instead of overwriting.

## Consequences

- Nobody has to handle retries, and a payment is refused only for a real reason.
- Payments on one account happen one at a time. That is fine for a person's account, but a very busy
  merchant account would need another design.
- Slow work, such as checking a PIN, must happen before the lock is taken.
