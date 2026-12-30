# 5. Two projects and no repositories

**Status:** accepted

## Context

The original controllers talked to the database directly. A common answer is four projects with
repositories, a unit of work and a mediator, which is a lot of machinery for an API of this size.

## Decision

- `BankApp.Domain` holds the money and ledger rules and depends on nothing.
- `BankApp.Api` holds everything else, in folders: Controllers, Application, Infrastructure and Http.
- Application services use the EF Core `DbContext` directly. It already is a unit of work, and its sets are repositories.
- Services have interfaces so that controllers can be tested on their own.
- The URL contains the version (`/api/v1`). There is only one version, so no versioning library.

## Consequences

- Locks, transactions and SQL are visible where they matter instead of hidden behind an abstraction.
- Services can't be tested without a database. That is intended: a fake database doesn't lock rows or run triggers.
- The compiler protects the domain, but folder boundaries inside the API rely on review.
