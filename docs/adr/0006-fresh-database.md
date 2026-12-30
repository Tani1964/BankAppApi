# 6. A fresh PostgreSQL database

**Status:** accepted

## Context

The first version committed its SQLite file, `BankApp.db`, to the repository. It held one user and no accounts or transactions.

## Decision

Start again on PostgreSQL with new migrations. SQLite has no row locks, stores decimals as text and lacks the
triggers this design needs. The old schema also kept PINs as plain text, and there was no financial history to carry over.

The file was removed from version control and is ignored from now on. The application never reads or changes it.

## Consequences

- The old user has to register again.
- **The old file is still in the Git history.** Removing it means rewriting the history and force-pushing,
  which is a separate decision for the repository's owner. Treat any password used there as exposed.
