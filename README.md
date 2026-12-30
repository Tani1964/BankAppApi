# BankApp API

A simulated bank built with ASP.NET Core and PostgreSQL. Customers open accounts, move money and
read their history; staff fund, freeze and reverse; and every movement is recorded in a
double-entry ledger that the database itself protects.

> **This is a learning and portfolio project.** No real money or payment provider is involved. It
> has not had an independent security review and makes no claim of regulatory compliance.

## Features

- **Accounts:** savings and current accounts in NGN, USD, GBP or EUR, with check-digit account numbers. Open, freeze, unfreeze, close.
- **Payments:** transfers, withdrawals, staff deposits (simulated funding) and reversals, each with a receipt.
- **History:** pages, filters, search and sorting, with the balance after every entry.
- **Safety:** double-entry bookkeeping, idempotency keys, row locks, append-only records and a reconciliation report.
- **Security:** short-lived access tokens, single-use refresh tokens, immediate logout, transaction PINs, staff roles, rate limits and an audit log.

## Run it

You need [Docker](https://docs.docker.com/get-docker/) and a Unix-like shell (on Windows, use WSL or Git Bash).

```sh
git clone https://github.com/Tani1964/BankAppApi.git
cd BankAppApi
scripts/init-env.sh          # creates .env with random secrets
docker compose up --build
```

Open <http://localhost:8080/swagger>. The database is created and filled with fictional data:

| Login | Can |
| --- | --- |
| `ada@example.test`, `bola@example.test` | Use their own accounts (PIN `482913`) |
| `operator@example.test` | Deposit, freeze, reverse |
| `admin@example.test` | Manage roles, read the audit log, reconcile |

The password for all of them is `Demo-password-1`. These logins only exist in the Development environment.

If a port is taken, change `API_PORT` or `DB_PORT` in `.env` (and the port in `ConnectionStrings__Bank`).
`docker compose down` stops everything; adding `-v` also deletes the data.

### Without Docker for the API

This needs the [.NET 11 SDK](https://dotnet.microsoft.com/download):

```sh
docker compose up -d --wait db
set -a; . ./.env; set +a
dotnet run --project src/BankApp.Api   # http://localhost:5213/swagger
```

### Configuration

| Setting | Meaning |
| --- | --- |
| `ConnectionStrings__Bank` | PostgreSQL connection string (required) |
| `Jwt__Key` | Signs access tokens, at least 32 characters (required) |
| `Pin__Pepper` | Mixed into PIN hashes, at least 32 characters (required). Changing it invalidates every PIN |
| `Jwt__AccessTokenMinutes`, `Jwt__SessionDays` | 10 and 14 by default |
| `Pin__MaxAttempts`, `Pin__LockMinutes` | 5 and 30 by default |
| `RateLimits__AuthPerMinute`, `RateLimits__PaymentsPerMinute`, `RateLimits__GeneralPerMinute` | 10, 30 and 300 by default |

The app won't start if a required setting is missing. Outside Development nothing is created
automatically; run these once:

```sh
dotnet BankApp.Api.dll migrate
dotnet BankApp.Api.dll grant-role you@example.com Admin   # after registering
```

## Try it

[BankApp.http](BankApp.http) has a ready-made request for each step. With curl:

```sh
API=http://localhost:8080/api/v1
TOKEN=$(curl -s $API/auth/login -H 'Content-Type: application/json' \
  -d '{"email":"ada@example.test","password":"Demo-password-1"}' | sed 's/.*"accessToken":"\([^"]*\)".*/\1/')

curl -s $API/accounts -H "Authorization: Bearer $TOKEN"

curl -s $API/transfers -H "Authorization: Bearer $TOKEN" -H 'Content-Type: application/json' \
  -H "Idempotency-Key: $(uuidgen)" \
  -d '{"sourceAccountId":"<id>","destinationAccountNumber":"<number>","amount":25.50,"currency":"NGN","pin":"482913"}'
```

| Endpoint (under `/api/v1`) | Who | Purpose |
| --- | --- | --- |
| `POST auth/register`, `auth/login`, `auth/refresh` | Anyone | Start using the bank |
| `POST auth/logout`, `auth/logout-all`, `auth/password` | Logged in | End sessions, change password |
| `GET me` · `POST`/`PUT me/pin` · `POST me/pin/reset` | Logged in | Profile and transaction PIN |
| `GET`/`POST accounts` · `GET accounts/{id}` · `POST accounts/{id}/close` | Owner | Accounts |
| `GET accounts/{id}/transactions` | Owner, operator | History |
| `POST transfers`, `withdrawals` | Owner | Move money (needs a PIN) |
| `GET transactions/{reference}` | Either side, operator | Receipt |
| `POST operations/deposits`, `operations/transactions/{reference}/reversal` | Operator | Fund, reverse |
| `GET operations/accounts` · `POST operations/accounts/{id}/freeze`, `unfreeze` | Operator | Account control |
| `GET admin/users` · `PUT`/`DELETE admin/users/{id}/roles/{role}` | Admin | Roles |
| `GET admin/reconciliation`, `admin/audit-events` | Admin | Checks and audit log |

Errors are [ProblemDetails](https://www.rfc-editor.org/rfc/rfc9457) with a stable `code`, such as
`insufficientFunds`, and a `correlationId` that also appears in the logs. `/health/live` says the
process is running; `/health/ready` says it can reach its database.

## How it is built

.NET 11, ASP.NET Core, Entity Framework Core 11, PostgreSQL 17, ASP.NET Core Identity, xUnit, Moq, Testcontainers.

```mermaid
flowchart LR
    Client -->|JSON over HTTP| Http
    subgraph Api[BankApp.Api]
        Http[Controllers and middleware<br/>who is asking, is it well formed] --> App[Application services<br/>permissions, locking, transactions]
        App --> Infra[Infrastructure<br/>EF Core, Identity, migrations]
    end
    App --> Domain[BankApp.Domain<br/>money and ledger rules, no dependencies]
    Infra --> Db[(PostgreSQL<br/>constraints and triggers)]
```

```text
src/BankApp.Domain       Rules for money, accounts and ledger postings
src/BankApp.Api
  Controllers, Contracts Endpoints and the shapes they accept and return
  Application            Use cases: AuthService, PinService, AccountService, PaymentService...
  Infrastructure         Database context, migrations, Identity, demo data
  Http                   Errors, correlation ids, rate limits, OpenAPI
tests                    Unit tests, and integration tests against real PostgreSQL
docs/adr                 Why the main decisions were made
```

### Database

```mermaid
erDiagram
    Users ||--o{ Accounts : owns
    Users ||--o{ Sessions : "logs in"
    Users ||--o| TransactionPins : has
    Users ||--o{ IdempotencyRecords : sends
    Users ||--o{ LedgerTransactions : initiates
    Sessions ||--o{ RefreshTokens : renews
    LedgerTransactions ||--|{ LedgerEntries : "has two"
    LedgerTransactions |o--o| LedgerTransactions : reverses
    Accounts ||--o{ LedgerEntries : "changed by"

    Accounts {
        uuid Id PK
        string Number UK
        string Kind "Customer or System"
        string Currency
        string Status "Active, Frozen or Closed"
        numeric Balance "never negative"
        uuid OwnerId FK
    }
    LedgerTransactions {
        uuid Id PK
        string Reference UK
        string Type
        numeric Amount
        uuid ReversesId FK "unique"
    }
    LedgerEntries {
        bigint Id PK
        uuid TransactionId FK
        uuid AccountId FK
        string Direction "Debit or Credit"
        numeric Amount
        numeric BalanceAfter
    }
    IdempotencyRecords {
        uuid UserId PK
        string Key PK
        bytes RequestHash
        uuid TransactionId
    }
```

There are also the standard Identity role tables, and `AuditEvents`, which deliberately has no foreign keys.

### Double-entry ledger

Money never appears or disappears; it moves between two accounts. Every transaction writes one
debit and one credit of the same amount. For deposits and withdrawals, the other side is the bank's
"simulated cash" account for that currency.

| | Debit | Credit |
| --- | --- | --- |
| Deposit 100 to Ada | Simulated cash 100 | Ada 100 |
| Ada pays Bola 40 | Ada 40 | Bola 40 |
| Reverse that payment | Bola 40 | Ada 40 |

A balance is a stored running total of those entries. No endpoint sets one, and PostgreSQL refuses to commit:

- an update or delete of a ledger or audit row;
- a transaction whose debits and credits aren't equal;
- a balance that differs from the account's latest entry, or is negative.

Mistakes are fixed by posting the opposite transaction. `GET admin/reconciliation` recalculates everything from the entries.

### What happens to a transfer

```mermaid
sequenceDiagram
    participant C as Client
    participant A as API
    participant D as PostgreSQL
    C->>A: POST /transfers with Idempotency-Key and PIN
    A->>D: Check the PIN, count a wrong attempt (own transaction)
    A->>D: BEGIN
    A->>D: Save the key, unless it exists
    Note over A,D: Same key already in progress? This waits for it.
    alt New key
        A->>D: Lock both accounts, in id order
        A->>A: Check status, currency and funds
        A->>D: Write transaction, entries and balances
        A->>D: COMMIT (triggers check the books)
        A-->>C: 201 and receipt
    else Key already used
        A-->>C: 201 and the first receipt, with Idempotency-Replayed: true
    end
```

- **Idempotency.** A client that gets no answer can safely send the same request again with the same
  key. The key is committed together with the money, so a failed payment can also be retried. The same key with
  different details is refused with 422.
- **Concurrency.** Row locks make payments from one account take turns. Locking in id order means two
  opposite transfers can't deadlock.

### Logging in

Login returns a 10-minute access token and a refresh token. Each access token names its session, which
is checked on every request, so logging out works at once. A refresh token works once; if it is
used again, somebody has a copy, so the session ends. Moving money also needs a six-digit PIN.

## Testing

```sh
dotnet test                          # Docker must be running
scripts/check-vulnerabilities.sh     # known vulnerabilities in packages
dotnet format --verify-no-changes
```

The integration tests run the real application over HTTP against a real PostgreSQL container; the
financial parts are never mocked. They cover, among others, duplicate and simultaneous payments, a
crash just before commit, attempts to edit the ledger with SQL, and access to other people's
accounts. To use your own server instead of a container, set `BANKAPP_TEST_POSTGRES`
to a connection string that is allowed to create databases.

## Security

- Passwords and PINs are stored as salted hashes. PIN hashes also need the pepper, which is not in the database.
- Five wrong passwords or PINs lock further attempts, even if they arrive all at once.
- Other people's accounts return 404, and their account numbers are masked on receipts.
- Unknown JSON properties are refused. Request bodies are never logged.
- Operators can't work on their own accounts, and admins can't change their own roles.

### Limitations

- There is no email service, so addresses aren't verified and a forgotten password can't be reset.
- Registration reveals whether an email is already registered.
- Someone who knows your email can lock your login for 15 minutes by guessing wrongly.
- Passwords aren't checked against lists of leaked ones, and there is no second factor at login.
- Rate limits are counted in memory, so each copy of the API counts separately. Behind a reverse
  proxy, configure forwarded headers first or everyone shares one limit.
- The API uses one database user, which owns the tables and could therefore turn the triggers off. A real
  deployment would run migrations as a different user.
- Old sessions, refresh tokens and idempotency keys are never cleaned up.
- There are no interest, fees, currency exchange, spending limits, or real approval steps for deposits.

## Design decisions

1. [Double-entry, append-only ledger](docs/adr/0001-double-entry-ledger.md)
2. [Row locks for payments](docs/adr/0002-row-locks.md)
3. [Idempotency keys in the same transaction](docs/adr/0003-idempotency.md)
4. [Access tokens tied to sessions](docs/adr/0004-sessions.md)
5. [Two projects and no repositories](docs/adr/0005-structure.md)
6. [A fresh PostgreSQL database](docs/adr/0006-fresh-database.md)
