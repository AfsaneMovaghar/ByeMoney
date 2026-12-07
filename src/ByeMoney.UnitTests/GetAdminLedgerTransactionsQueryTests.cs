using ByeMoney.Application.Modules.Wallet.Queries.GetAdminLedgerTransactions;
using ByeMoney.Application.Modules.Wallet.Transactions.DTOs;
using ByeMoney.Application.Modules.Wallet.Transactions.Interfaces;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using FluentAssertions;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class GetAdminLedgerTransactionsQueryTests
{
    [Fact]
    public async Task Validator_AcceptsValidDefaultsAndFilters()
    {
        var validator = new GetAdminLedgerTransactionsQueryValidator();

        (await validator.ValidateAsync(new GetAdminLedgerTransactionsQuery(new AdminLedgerTransactionsFilter())))
            .IsValid.Should().BeTrue();

        (await validator.ValidateAsync(new GetAdminLedgerTransactionsQuery(new AdminLedgerTransactionsFilter(
                Page: 2,
                PageSize: 100,
                UserExternalId: "user-doc-1",
                Type: "topup",
                Direction: "debit",
                FromUtc: new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.FromHours(3.5)),
                ToUtc: new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero)))))
            .IsValid.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 20)]
    [InlineData(-1, 20)]
    [InlineData(1, 0)]
    [InlineData(1, 101)]
    [InlineData(int.MaxValue, 2)]
    public async Task Validator_RejectsInvalidPaging(int page, int pageSize)
    {
        var validator = new GetAdminLedgerTransactionsQueryValidator();
        var query = new GetAdminLedgerTransactionsQuery(new AdminLedgerTransactionsFilter(Page: page, PageSize: pageSize));

        (await validator.ValidateAsync(query)).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Validator_RejectsBlankOrOverlongUserExternalId(string externalId)
    {
        var validator = new GetAdminLedgerTransactionsQueryValidator();
        var query = new GetAdminLedgerTransactionsQuery(new AdminLedgerTransactionsFilter(UserExternalId: externalId));

        (await validator.ValidateAsync(query)).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Validator_RejectsOverlongUserExternalId()
    {
        var validator = new GetAdminLedgerTransactionsQueryValidator();
        var query = new GetAdminLedgerTransactionsQuery(new AdminLedgerTransactionsFilter(UserExternalId: new string('a', 101)));

        (await validator.ValidateAsync(query)).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("InvalidType")]
    [InlineData("1")]
    [InlineData("")]
    public async Task Validator_RejectsInvalidType(string type)
    {
        var validator = new GetAdminLedgerTransactionsQueryValidator();
        var query = new GetAdminLedgerTransactionsQuery(new AdminLedgerTransactionsFilter(Type: type));

        (await validator.ValidateAsync(query)).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("In")]
    [InlineData("1")]
    [InlineData("")]
    public async Task Validator_RejectsInvalidDirection(string direction)
    {
        var validator = new GetAdminLedgerTransactionsQueryValidator();
        var query = new GetAdminLedgerTransactionsQuery(new AdminLedgerTransactionsFilter(Direction: direction));

        (await validator.ValidateAsync(query)).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Validator_RejectsEqualOrReversedDateRange()
    {
        var validator = new GetAdminLedgerTransactionsQueryValidator();
        var t0 = new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.Zero);
        var t0Tehran = new DateTimeOffset(2026, 10, 1, 13, 30, 0, TimeSpan.FromHours(3.5));

        (await validator.ValidateAsync(new GetAdminLedgerTransactionsQuery(
                new AdminLedgerTransactionsFilter(FromUtc: t0, ToUtc: t0))))
            .IsValid.Should().BeFalse();

        (await validator.ValidateAsync(new GetAdminLedgerTransactionsQuery(
                new AdminLedgerTransactionsFilter(FromUtc: t0, ToUtc: t0Tehran))))
            .IsValid.Should().BeFalse();

        (await validator.ValidateAsync(new GetAdminLedgerTransactionsQuery(
                new AdminLedgerTransactionsFilter(FromUtc: t0.AddMinutes(1), ToUtc: t0))))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Handler_NormalizesFiltersAndMapsRows()
    {
        var txTopUpId = Guid.NewGuid();
        var topUpGuid = Guid.NewGuid();
        var txPurchaseId = Guid.NewGuid();
        var cartGuid = Guid.NewGuid();
        var createdAt = new DateTime(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);

        AdminLedgerTransactionReadFilter? capturedFilter = null;
        string? capturedScope = null;

        var reader = new Mock<IAdminLedgerTransactionReader>();
        reader.Setup(x => x.ListAsync(
                It.IsAny<AdminLedgerTransactionReadFilter>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Callback<AdminLedgerTransactionReadFilter, string, CancellationToken>((f, s, _) =>
            {
                capturedFilter = f;
                capturedScope = s;
            })
            .ReturnsAsync(new WalletTransactionPage<AdminLedgerTransactionRow>(
            [
                new AdminLedgerTransactionRow(
                    txTopUpId, "user-1", "Ali", "Ahmadi", LedgerReferenceType.TopUp,
                    topUpGuid.ToString(), 50m, 0m, createdAt, null, PaymentMethod.Gateway),
                new AdminLedgerTransactionRow(
                    txPurchaseId, "user-2", null, null, LedgerReferenceType.Purchase,
                    cartGuid.ToString(), -30m, -10m, createdAt.AddMinutes(-5), cartGuid, null)
            ], 1, 20, 2));

        var handler = new GetAdminLedgerTransactionsQueryHandler(reader.Object);
        var fromLocal = new DateTimeOffset(2026, 10, 1, 10, 0, 0, TimeSpan.FromHours(3.5));
        var toLocal = new DateTimeOffset(2026, 10, 2, 10, 0, 0, TimeSpan.FromHours(3.5));

        var result = await handler.Handle(new GetAdminLedgerTransactionsQuery(new AdminLedgerTransactionsFilter(
            Page: 1,
            PageSize: 20,
            UserExternalId: " user-1 ",
            Type: "topup",
            Direction: "credit",
            FromUtc: fromLocal,
            ToUtc: toLocal)), CancellationToken.None);

        capturedScope.Should().Be(FinancialScope.TarheElahi);
        capturedFilter.Should().NotBeNull();
        capturedFilter!.UserExternalId.Should().Be("user-1");
        capturedFilter.Type.Should().Be(LedgerReferenceType.TopUp);
        capturedFilter.Direction.Should().Be(LedgerTransactionDirection.Credit);
        capturedFilter.FromUtc.Should().Be(fromLocal.UtcDateTime);
        capturedFilter.ToUtc.Should().Be(toLocal.UtcDateTime);

        result.TotalCount.Should().Be(2);
        result.Items.Should().HaveCount(2);

        result.Items[0].UserDisplayName.Should().Be("Ali Ahmadi");
        result.Items[0].TopUpId.Should().Be(topUpGuid);
        result.Items[0].PaymentMethod.Should().Be("Gateway");
        result.Items[0].OrderId.Should().BeNull();

        result.Items[1].UserDisplayName.Should().BeNull();
        result.Items[1].TopUpId.Should().BeNull();
        result.Items[1].PaymentMethod.Should().BeNull();
        result.Items[1].OrderId.Should().Be($"cart:{cartGuid:D}");
    }
}
