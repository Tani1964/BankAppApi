# 1. Double-entry, append-only ledger

**Status:** accepted

## Context

The first version stored a balance that any request could overwrite, and transactions that could be
deleted. Nothing could show how a balance came to be, or that it was right.

## Decision

- Every movement is a transaction with one debit and one credit of the same amount.
- Creating a transaction is the only code that changes a balance.
- Rows are never updated or deleted. A reversal is a new, opposite transaction, and each transaction can be reversed once.
- The balance is also stored on the account, so checking funds reads one row.
- PostgreSQL triggers and constraints enforce all of this, whatever the application does.
- Simulated cash accounts store no balance. If they did, every deposit in a currency would queue for the same row.

Amounts are `decimal` in C# and `numeric(19,2)` in PostgreSQL. An amount with more than two decimal places
is refused, not rounded.

## Consequences

- The books can be proved from the entries, which is what reconciliation does.
- The stored balance is a copy that could be wrong, so a trigger compares it with the latest entry at every commit.
- Rules in triggers are easy to overlook. They are kept in one file, `LedgerRules.cs`, and have their own tests.
- Transactions with more than two sides, such as fees, would need a change to the model.
