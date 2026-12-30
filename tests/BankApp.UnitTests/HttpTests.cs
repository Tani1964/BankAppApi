using System.Security.Claims;
using BankApp.Api.Application;
using BankApp.Api.Contracts;
using BankApp.Api.Controllers;
using BankApp.Api.Http;
using BankApp.Domain;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace BankApp.UnitTests;

public class HttpTests
{
    [Fact]
    public void EveryErrorCode_IsAClientError()
    {
        Assert.All(Enum.GetValues<ErrorCode>(), code => Assert.InRange(ApiExceptionHandler.StatusFor(code), 400, 499));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Payments_PassTheKeyOn_AndSayWhenTheyAreReplays(bool isReplay)
    {
        var userId = Guid.NewGuid();
        var request = new TransferRequest(Guid.NewGuid(), "1234567897", 10m, Currency.NGN, "482913");
        var receipt = new ReceiptResponse("TXN-1", TransactionType.Transfer, TransactionStatus.Completed, 10m,
            Currency.NGN, null, DateTimeOffset.UnixEpoch, "a", "b", null, null, []);
        var payments = new Mock<IPaymentService>(MockBehavior.Strict);
        payments
            .Setup(p => p.TransferAsync(It.Is<Actor>(a => a.UserId == userId), "key-12345", request, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PaymentResult(receipt, isReplay));

        var controller = new PaymentsController(payments.Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new(TokenClaims.UserId, userId.ToString()), new(TokenClaims.SessionId, Guid.NewGuid().ToString())], "test"))
                }
            }
        };

        var result = Assert.IsType<CreatedAtActionResult>(await controller.Transfer("key-12345", request, default));

        Assert.Same(receipt, result.Value);
        Assert.Equal(isReplay, controller.Response.Headers.ContainsKey(PaymentsController.ReplayedHeader));
    }
}
