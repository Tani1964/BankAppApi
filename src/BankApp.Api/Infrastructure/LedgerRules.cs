namespace BankApp.Api.Infrastructure;

/// <summary>
/// Rules the database enforces itself, so that a bug in the application, or someone with a SQL
/// prompt, can't quietly break the books. Added by the LedgerRules migration.
/// </summary>
public static class LedgerRules
{
    public const string Create = """
        CREATE FUNCTION reject_change() RETURNS trigger LANGUAGE plpgsql AS $$
        BEGIN
            RAISE EXCEPTION '% is append-only: % is not allowed', TG_TABLE_NAME, TG_OP
                USING ERRCODE = 'integrity_constraint_violation';
        END $$;

        CREATE TRIGGER ledger_transactions_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON "LedgerTransactions"
            FOR EACH STATEMENT EXECUTE FUNCTION reject_change();
        CREATE TRIGGER ledger_entries_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON "LedgerEntries"
            FOR EACH STATEMENT EXECUTE FUNCTION reject_change();
        CREATE TRIGGER audit_events_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON "AuditEvents"
            FOR EACH STATEMENT EXECUTE FUNCTION reject_change();

        -- Checked at commit, once every row of the transaction has been written.
        CREATE FUNCTION check_transaction_balances() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            transaction_id uuid;
            debits numeric;
            credits numeric;
            expected numeric;
            wrong_currency boolean;
        BEGIN
            IF TG_TABLE_NAME = 'LedgerTransactions' THEN
                transaction_id := NEW."Id";
            ELSE
                transaction_id := NEW."TransactionId";
            END IF;

            SELECT t."Amount",
                   COALESCE(SUM(e."Amount") FILTER (WHERE e."Direction" = 'Debit'), 0),
                   COALESCE(SUM(e."Amount") FILTER (WHERE e."Direction" = 'Credit'), 0),
                   COALESCE(BOOL_OR(a."Currency" <> t."Currency"), false)
            INTO expected, debits, credits, wrong_currency
            FROM "LedgerTransactions" t
            LEFT JOIN "LedgerEntries" e ON e."TransactionId" = t."Id"
            LEFT JOIN "Accounts" a ON a."Id" = e."AccountId"
            WHERE t."Id" = transaction_id
            GROUP BY t."Id";

            IF debits <> expected OR credits <> expected OR wrong_currency THEN
                RAISE EXCEPTION 'Transaction % does not balance: debits %, credits %, expected %',
                    transaction_id, debits, credits, expected USING ERRCODE = 'integrity_constraint_violation';
            END IF;
            RETURN NULL;
        END $$;

        CREATE CONSTRAINT TRIGGER ledger_transactions_balance AFTER INSERT ON "LedgerTransactions"
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION check_transaction_balances();
        CREATE CONSTRAINT TRIGGER ledger_entries_balance AFTER INSERT ON "LedgerEntries"
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION check_transaction_balances();

        -- A balance may only change alongside ledger entries that explain it.
        CREATE FUNCTION check_account_matches_ledger() RETURNS trigger LANGUAGE plpgsql AS $$
        DECLARE
            current_balance numeric;
            latest numeric;
        BEGIN
            SELECT "Balance" INTO current_balance FROM "Accounts" WHERE "Id" = NEW."Id";
            SELECT "BalanceAfter" INTO latest FROM "LedgerEntries"
            WHERE "AccountId" = NEW."Id" ORDER BY "Id" DESC LIMIT 1;

            IF NEW."Kind" = 'Customer' AND current_balance <> COALESCE(latest, 0) THEN
                RAISE EXCEPTION 'Balance of account % does not match its ledger', NEW."Id"
                    USING ERRCODE = 'integrity_constraint_violation';
            END IF;
            RETURN NULL;
        END $$;

        CREATE CONSTRAINT TRIGGER accounts_match_ledger AFTER INSERT OR UPDATE OF "Balance" ON "Accounts"
            DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION check_account_matches_ledger();
        """;

    public const string Drop = """
        DROP TRIGGER accounts_match_ledger ON "Accounts";
        DROP TRIGGER ledger_entries_balance ON "LedgerEntries";
        DROP TRIGGER ledger_transactions_balance ON "LedgerTransactions";
        DROP TRIGGER audit_events_append_only ON "AuditEvents";
        DROP TRIGGER ledger_entries_append_only ON "LedgerEntries";
        DROP TRIGGER ledger_transactions_append_only ON "LedgerTransactions";
        DROP FUNCTION check_account_matches_ledger();
        DROP FUNCTION check_transaction_balances();
        DROP FUNCTION reject_change();
        """;
}
