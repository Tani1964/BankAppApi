using BankApp.Domain;

namespace BankApp.UnitTests;

public class MoneyAndNumbersTests
{
    [Theory]
    [InlineData("0.01", true)]
    [InlineData("10.50", true)]
    [InlineData("10.500", true)] // Trailing zeros don't change the value.
    [InlineData("1000000000", true)]
    [InlineData("0", false)]
    [InlineData("-5", false)]
    [InlineData("10.005", false)]
    [InlineData("1000000000.01", false)]
    public void Amounts_AreAcceptedOrRejected_NeverRounded(string amount, bool valid) =>
        Assert.Equal(valid, Money.IsValidAmount(decimal.Parse(amount)));

    [Fact]
    public void GeneratedAccountNumbers_AreValid_AndDiffer()
    {
        var numbers = Enumerable.Range(0, 500).Select(_ => AccountNumber.Generate()).ToList();
        Assert.All(numbers, n => Assert.True(AccountNumber.IsValid(n)));
        Assert.True(numbers.Distinct().Count() > 495);
    }

    [Fact]
    public void ChangingAnyDigit_MakesAnAccountNumberInvalid()
    {
        var number = AccountNumber.Generate();
        for (var i = 0; i < number.Length; i++)
        {
            var changed = number.ToCharArray();
            changed[i] = (char)('0' + (changed[i] - '0' + 1) % 10);
            Assert.False(AccountNumber.IsValid(new string(changed)));
        }
    }

    [Theory]
    [InlineData("482913", true)]
    [InlineData("112233", true)]
    [InlineData("111111", false)]
    [InlineData("123456", false)]
    [InlineData("987654", false)]
    [InlineData("48291", false)]
    [InlineData("48291a", false)]
    [InlineData("４８２９１３", false)] // Digits, but not the ones on a keypad.
    public void WeakPins_AreRejected(string pin, bool acceptable)
    {
        var error = Record.Exception(() => PinRules.EnsureAcceptable(pin));
        Assert.Equal(acceptable, error == null);
    }
}
