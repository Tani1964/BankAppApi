using BankApp.Domain;

namespace BankApp.UnitTests;

public class LedgerTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 31, 12, 0, 0, TimeSpan.Zero);
    private readonly Account _cash = Account.SimulatedCash(Guid.NewGuid(), Currency.NGN, Now);

    private static PostingContext Context() => new(Guid.NewGuid(), TransactionReference.Generate(Now), Guid.NewGuid(), Now);

    private Account NewAccount(decimal balance = 0, Currency currency = Currency.NGN)
    {
        var account = Account.Open(Guid.NewGuid(), AccountNumber.Generate(), "Test", AccountType.Savings, currency, Now);
        if (balance > 0) LedgerTransaction.Deposit(_cash, account, balance, currency, null, Context());
        return account;
    }

    private static void AssertFails(ErrorCode code, Action action) =>
        Assert.Equal(code, Assert.Throws<BusinessRuleException>(action).Code);

    [Fact]
    public void Transfer_PostsOneDebitAndOneEqualCredit()
    {
        var (source, destination) = (NewAccount(100), NewAccount());

        var transfer = LedgerTransaction.Transfer(source, destination, 30.25m, Currency.NGN, " Rent ", Context());

        Assert.Equal(69.75m, source.Balance);
        Assert.Equal(30.25m, destination.Balance);
        Assert.Equal("Rent", transfer.Description);
        Assert.Collection(transfer.Entries,
            debit => Assert.Equal((source.Id, EntryDirection.Debit, 30.25m, 69.75m),
                (debit.AccountId, debit.Direction, debit.Amount, debit.BalanceAfter)),
            credit => Assert.Equal((destination.Id, EntryDirection.Credit, 30.25m, 30.25m),
                (credit.AccountId, credit.Direction, credit.Amount, credit.BalanceAfter)));
    }

    [Fact]
    public void Transfer_CanEmptyAnAccount_ButNotOverdrawIt()
    {
        var (source, destination) = (NewAccount(100), NewAccount());

        AssertFails(ErrorCode.InsufficientFunds,
            () => LedgerTransaction.Transfer(source, destination, 100.01m, Currency.NGN, null, Context()));
        Assert.Equal((100m, 0m), (source.Balance, destination.Balance));

        LedgerTransaction.Transfer(source, destination, 100m, Currency.NGN, null, Context());
        Assert.Equal((0m, 100m), (source.Balance, destination.Balance));
    }

    [Fact]
    public void Transfer_NeedsMatchingCurrencies()
    {
        var naira = NewAccount(100);
        AssertFails(ErrorCode.CurrencyMismatch,
            () => LedgerTransaction.Transfer(naira, NewAccount(currency: Currency.USD), 10, Currency.NGN, null, Context()));
        AssertFails(ErrorCode.CurrencyMismatch,
            () => LedgerTransaction.Transfer(naira, NewAccount(), 10, Currency.USD, null, Context()));
        Assert.Equal(100, naira.Balance);
    }

    [Fact]
    public void Transfer_ToTheSameOrTheBanksAccount_IsRefused()
    {
        var account = NewAccount(100);
        AssertFails(ErrorCode.SameAccount, () => LedgerTransaction.Transfer(account, account, 10, Currency.NGN, null, Context()));
        AssertFails(ErrorCode.DestinationUnavailable, () => LedgerTransaction.Transfer(account, _cash, 10, Currency.NGN, null, Context()));
    }

    [Fact]
    public void FrozenAccounts_CannotSendOrReceive()
    {
        var (frozen, other) = (NewAccount(100), NewAccount(100));
        frozen.Freeze();

        AssertFails(ErrorCode.AccountNotActive, () => LedgerTransaction.Transfer(frozen, other, 10, Currency.NGN, null, Context()));
        AssertFails(ErrorCode.DestinationUnavailable, () => LedgerTransaction.Transfer(other, frozen, 10, Currency.NGN, null, Context()));
        AssertFails(ErrorCode.AccountNotActive, () => LedgerTransaction.Withdrawal(frozen, _cash, 10, Currency.NGN, null, Context()));
        AssertFails(ErrorCode.AccountNotActive, () => LedgerTransaction.Deposit(_cash, frozen, 10, Currency.NGN, null, Context()));
    }

    [Fact]
    public void Reversal_PostsTheMirrorImage_EvenWhenFrozen()
    {
        var (source, destination) = (NewAccount(100), NewAccount());
        var transfer = LedgerTransaction.Transfer(source, destination, 40, Currency.NGN, null, Context());
        destination.Freeze();

        var reversal = LedgerTransaction.Reverse(transfer, source, destination, "Fraud", Context());

        Assert.Equal((100m, 0m), (source.Balance, destination.Balance));
        Assert.Equal(transfer.Id, reversal.ReversesId);
        Assert.Equal(destination.Id, reversal.Entries.Single(e => e.Direction == EntryDirection.Debit).AccountId);
        AssertFails(ErrorCode.NotReversible, () => LedgerTransaction.Reverse(reversal, destination, source, "Again", Context()));
    }

    [Fact]
    public void Reversal_CannotTakeMoneyThatHasBeenSpent()
    {
        var (source, destination) = (NewAccount(100), NewAccount());
        var transfer = LedgerTransaction.Transfer(source, destination, 40, Currency.NGN, null, Context());
        LedgerTransaction.Withdrawal(destination, _cash, 1, Currency.NGN, null, Context());

        AssertFails(ErrorCode.InsufficientFunds, () => LedgerTransaction.Reverse(transfer, source, destination, "Mistake", Context()));
        Assert.Equal((60m, 39m), (source.Balance, destination.Balance));
    }

    [Fact]
    public void Accounts_FollowTheirLifecycle()
    {
        var account = NewAccount(5);
        AssertFails(ErrorCode.AccountNotEmpty, () => account.Close(Now));
        AssertFails(ErrorCode.InvalidStatusChange, account.Unfreeze);

        LedgerTransaction.Withdrawal(account, _cash, 5, Currency.NGN, null, Context());
        account.Freeze();
        AssertFails(ErrorCode.InvalidStatusChange, () => account.Close(Now));

        account.Unfreeze();
        account.Close(Now);
        Assert.Equal((AccountStatus.Closed, Now), (account.Status, account.ClosedAt));
        AssertFails(ErrorCode.InvalidStatusChange, account.Freeze);
        AssertFails(ErrorCode.InvalidStatusChange, () => account.Close(Now));
    }

    [Fact]
    public void ClosingAFrozenAccountWithMoney_ReportsTheStatus() // Not the balance: that isn't the real obstacle.
    {
        var account = NewAccount(5);
        account.Freeze();
        AssertFails(ErrorCode.InvalidStatusChange, () => account.Close(Now));
    }
}
