using System.Net;
using BankApp.IntegrationTests.Support;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BankApp.IntegrationTests;

/// <summary>Attacks the books directly, as a bug or someone with database access might.</summary>
public class LedgerIntegrityTests(BankApi api) : IClassFixture<BankApi>
{
    private async Task<string> RefusalAsync(string sql)
    {
        var error = await Assert.ThrowsAsync<PostgresException>(() => api.InDatabaseAsync(db => db.Database.ExecuteSqlRawAsync(sql)));
        return error.SqlState + " " + error.ConstraintName + " " + error.MessageText;
    }

    [Theory]
    [InlineData("""UPDATE "LedgerEntries" SET "Amount" = 1""")]
    [InlineData("""DELETE FROM "LedgerEntries" """)]
    [InlineData("""TRUNCATE "LedgerEntries" """)]
    [InlineData("""UPDATE "LedgerTransactions" SET "Amount" = 1""")]
    [InlineData("""DELETE FROM "LedgerTransactions" """)]
    [InlineData("""DELETE FROM "AuditEvents" """)]
    public async Task History_CannotBeChangedOrDeleted(string sql) => Assert.Contains("append-only", await RefusalAsync(sql));

    [Fact]
    public async Task Balances_CannotBeChangedWithoutTheLedger()
    {
        var (_, account) = await api.NewCustomerAsync(100);

        Assert.Contains("does not match its ledger", await RefusalAsync(
            $"""UPDATE "Accounts" SET "Balance" = 1000000 WHERE "Id" = '{account.Id}'"""));
        Assert.Contains("CK_Accounts_Balance", await RefusalAsync(
            $"""UPDATE "Accounts" SET "Balance" = -1 WHERE "Id" = '{account.Id}'"""));
        Assert.Equal(100, await api.BalanceAsync(account));
    }

    [Fact]
    public async Task ATransaction_MustBalance()
    {
        var (client, _) = await api.NewCustomerAsync();
        string Insert(string reference, string type = "Deposit") => $"""
            INSERT INTO "LedgerTransactions" ("Id", "Reference", "Type", "Amount", "Currency", "InitiatedBy", "CreatedAt")
            VALUES (gen_random_uuid(), '{reference}', '{type}', 10, 'NGN', '{client.UserId}', now())
            """;

        Assert.Contains("does not balance", await RefusalAsync(Insert("NO-ENTRIES")));
        Assert.Contains("CK_LedgerTransactions_Reversal", await RefusalAsync(Insert("BAD-REVERSAL", "Reversal")));
        Assert.Contains("does not balance", await RefusalAsync($"""
            WITH t AS ({Insert("ONE-SIDED")} RETURNING "Id")
            INSERT INTO "LedgerEntries" ("TransactionId", "AccountId", "Direction", "Amount")
            SELECT "Id", '00000000-0000-0000-0000-000000000001', 'Debit', 10 FROM t
            """));
    }

    [Fact]
    public async Task PeopleWithAccounts_CannotBeDeleted()
    {
        var (client, _) = await api.NewCustomerAsync();
        Assert.StartsWith(PostgresErrorCodes.ForeignKeyViolation, await RefusalAsync($"""DELETE FROM "Users" WHERE "Id" = '{client.UserId}'"""));
    }

    [Fact]
    public async Task ACrashBeforeCommit_LeavesNothingBehind_AndRevealsNothing()
    {
        var (ada, adaAccount) = await api.NewCustomerAsync(100);
        var (_, bolaAccount) = await api.NewCustomerAsync();

        api.Probe.Transactions.FailPayments = true;
        var crashed = await ada.TransferAsync(adaAccount, bolaAccount.Number, 40, key: "crash-key");
        api.Probe.Transactions.FailPayments = false;

        await crashed.AssertProblemAsync(HttpStatusCode.InternalServerError, "unexpected");
        Assert.DoesNotContain("secret-detail", await crashed.Content.ReadAsStringAsync());
        Assert.Equal((100m, 0m), (await api.BalanceAsync(adaAccount), await api.BalanceAsync(bolaAccount)));

        // The key was rolled back as well, so trying again works.
        Assert.Equal(HttpStatusCode.Created, (await ada.TransferAsync(adaAccount, bolaAccount.Number, 40, key: "crash-key")).StatusCode);
    }

    [Fact]
    public async Task TheMigrations_MatchTheModel() =>
        Assert.False(await api.FromDatabaseAsync(db => Task.FromResult(db.Database.HasPendingModelChanges())));
}

// Corrupts its database on purpose, so it has one to itself.
public class ReconciliationTests(BankApi api) : IClassFixture<BankApi>
{
    [Fact]
    public async Task Reconciliation_PassesOnGoodBooks_AndFindsTampering()
    {
        var (ada, adaAccount) = await api.NewCustomerAsync(100);
        var (_, bolaAccount) = await api.NewCustomerAsync(50);
        await ada.TransferAsync(adaAccount, bolaAccount.Number, 25);
        await ada.WithdrawAsync(adaAccount, 5);

        var good = await api.ReconcileAsync();
        Assert.True(good.IsBalanced);
        Assert.Equal((2, 4), (good.AccountsChecked, good.TransactionsChecked));
        var naira = good.Totals.Single(t => t.Currency == Domain.Currency.NGN);
        Assert.Equal((180m, 180m, 145m, 145m), (naira.Debits, naira.Credits, naira.CustomerBalances, naira.SimulatedCash));

        // Only the owner of the table can switch the database's own checks off.
        await api.InDatabaseAsync(async db =>
        {
            await db.Database.ExecuteSqlAsync($"""ALTER TABLE "Accounts" DISABLE TRIGGER accounts_match_ledger""");
            await db.Database.ExecuteSqlAsync($"""UPDATE "Accounts" SET "Balance" = 9999 WHERE "Id" = {adaAccount.Id}""");
        });

        var bad = await api.ReconcileAsync();
        Assert.False(bad.IsBalanced);
        Assert.Equal(new(adaAccount.Id, 9999m, 70m), Assert.Single(bad.BalanceMismatches));
    }
}
