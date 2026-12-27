using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ByeMoney.UnitTests;

public sealed partial class CartPostgresTests
{
    private CheckoutBatch NewCheckoutBatch(Guid? id = null) =>
        CheckoutBatch.Create(id ?? Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId,
            FinancialScope.TarheElahi, CheckoutBatchTests.Selection(), "OFF");

    private async Task<CheckoutBatch> PersistReadyBatchAsync(ApplicationDbContext db)
    {
        var batch = NewCheckoutBatch();
        db.Add(batch);
        await db.SaveChangesAsync();
        CheckoutBatchTests.SetQuote(batch);
        await db.SaveChangesAsync();
        return batch;
    }

    [CartPostgresFact]
    public async Task RepeatedAndCompetingBatchesUseSameActiveBuyerConstraint()
    {
        using var firstScope = _provider.CreateScope();
        using var secondScope = _provider.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
        var second = secondScope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
        var batch = NewCheckoutBatch();

        var competing = await Task.WhenAll(
            first.CreateAsync(batch, default), second.CreateAsync(NewCheckoutBatch(), default));

        var winner = competing.Should().ContainSingle(x => x.IsSuccess).Which.Value;
        competing.Should().ContainSingle(x => x.ErrorCode == CartErrorCodes.ActiveCheckout);
        var repeated = await Task.WhenAll(
            first.CreateAsync(NewCheckoutBatch(winner.Id), default),
            second.CreateAsync(NewCheckoutBatch(winner.Id), default));

        repeated.Should().OnlyContain(x => x.IsSuccess && x.Value.Id == winner.Id);
    }

    [CartPostgresFact]
    public async Task ConcurrentLegacyCartAndBatchHaveOneWinnerAndAdminRemainsIndependent()
    {
        using var scope = _provider.CreateScope();
        var batches = scope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
        var batch = NewCheckoutBatch();
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["legacy"], null, batch.ScopeId);

        var cartTask = Store.CreateAsync(cart, default);
        var batchTask = batches.CreateAsync(batch, default);
        await Task.WhenAll(cartTask, batchTask);

        (cartTask.Result.IsSuccess ^ batchTask.Result.IsSuccess).Should().BeTrue();
        if (cartTask.Result.IsSuccess)
        {
            batchTask.Result.ErrorCode.Should().Be(CartErrorCodes.ActiveCheckout);
            await Store.FailAsync(cart.Id, cart.BuyerId.Value, false, cart.ReservationId, default);
            await Store.RecordSynchronizationAsync(cart.Id, cart.BuyerId.Value, true, null, cart.ReservationId, default);
            (await batches.CreateAsync(batch, default)).IsSuccess.Should().BeTrue();
            (await Store.ReopenAsync(cart.Id, cart.BuyerId.Value, cart.ReservationId, default)).ErrorCode
                .Should().Be(CartErrorCodes.ActiveCheckout);
        }
        else
        {
            cartTask.Result.ErrorCode.Should().Be(CartErrorCodes.ActiveCheckout);
        }

        var admin = Cart.CreateAdminOrder(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId,
            [new("admin-item")], _buyer.Id.Value, null, batch.ScopeId);
        (await Store.CreateAsync(admin, default)).IsSuccess.Should().BeTrue();
    }

    [CartPostgresFact]
    public async Task BatchSnapshotsTopUpAndPaidChildrenAreReadableAndExcludedFromLegacyRecovery()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var batches = scope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
        var batch = await PersistReadyBatchAsync(db);
        (await batches.GetPendingAsync(default)).Should().BeEmpty();
        var topUp = TopUpRequest.CreateGateway(batch.BuyerId, 10, 10, batch.ScopeId);
        batch.AwaitTopUp(batch.QuoteVersion!.Value, topUp);
        db.Add(topUp);
        await db.SaveChangesAsync();

        var waiting = (await batches.FindByTopUpAsync(topUp.Id.Value, _buyer.Id.Value, batch.ScopeId, default))!;
        waiting.Batch.Groups.Should().HaveCount(3);
        waiting.Orders.Should().BeEmpty();
        var reader = scope.ServiceProvider.GetRequiredService<IOrderReader>();
        var unpaidSnapshot = await reader.ReadAsync(_buyer.Id.Value, null, batch.ScopeId, default);
        unpaidSnapshot.PaidCheckoutBatches.Should().BeEmpty();
        waiting.TopUp!.Id.Should().Be(topUp.Id);
        (await batches.FindByTopUpAsync(topUp.Id.Value, Guid.NewGuid(), batch.ScopeId, default)).Should().BeNull();
        (await batches.FindAsync(batch.Id, _buyer.Id.Value, FinancialScope.BuyMoney, default)).Should().BeNull();
        (await Store.FindByTopUpAsync(topUp.Id.Value, _buyer.Id.Value, default)).Should().BeNull();

        topUp.ConfirmGateway("transaction", "reference", "SEP").IsSuccess.Should().BeTrue();
        await db.SaveChangesAsync();
        (await batches.GetPendingAsync(default)).Should().ContainSingle();

        batch.BeginFinalizing(batch.QuoteVersion.Value, topUp);
        db.AddRange(batch.MarkPaid(batch.QuoteVersion.Value));
        await db.SaveChangesAsync();

        var paid = (await batches.GetPendingAsync(default)).Should().ContainSingle().Which;
        paid.Orders.Should().HaveCount(3).And.OnlyContain(x => x.CheckoutBatchId == batch.Id && !x.Synchronized);
        paid.Orders.Sum(x => x.Total).Should().Be(265);
        var summary = new OrderCheckoutBatch(batch.Id, 3, 265);
        var snapshot = await reader.ReadAsync(_buyer.Id.Value, null, batch.ScopeId, default);
        OrderMapping.Build(snapshot).Where(row => row.Details.CheckoutBatchId == batch.Id)
            .Select(row => row.Details.ToListItem().SharedCheckout)
            .Should().HaveCount(3).And.OnlyContain(checkout => checkout == summary);

        var exact = OrderSearchNormalization.Classify(null, $"cart:{paid.Orders[0].Id}");
        var filtered = await reader.ReadAsync(_buyer.Id.Value, null, batch.ScopeId, exact, default);
        filtered.Carts.Should().ContainSingle();
        OrderMapping.Build(filtered).Single(row => row.Details.CartId == paid.Orders[0].Id)
            .Details.ToListItem().SharedCheckout.Should().Be(summary);
        paid.Orders.Single(x => x.ShippingOriginId == "tabriz").Items.Single().UnitSupplyCostAmount.Should().Be(0);
        paid.Orders.Single(x => x.ShippingOriginId == "ramsar").Items.Single().UnitSupplyCostAmount.Should().BeNull();
        (await Store.GetPendingAsync(default)).Should().BeEmpty();
        (await batches.FindActiveAsync(_buyer.Id.Value, batch.ScopeId, default)).Should().BeNull();
    }

    [CartPostgresFact]
    public async Task BatchDatabaseRejectsSecondTopUpAndActiveChild()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var batch = await PersistReadyBatchAsync(db);
        var topUp = TopUpRequest.CreateGateway(batch.BuyerId, 10, 10, batch.ScopeId);
        batch.AwaitTopUp(batch.QuoteVersion!.Value, topUp);
        db.Add(topUp);
        await db.SaveChangesAsync();

        var duplicate = TopUpRequest.CreateGateway(batch.BuyerId, 20, 10, batch.ScopeId);
        var entry = db.Add(duplicate);
        entry.Property(x => x.CheckoutBatchId).CurrentValue = batch.Id;
        await AssertPostgresConstraintAsync(db, PostgresErrorCodes.UniqueViolation, "IX_TopUpRequests_CheckoutBatchId");
        entry.State = EntityState.Detached;

        var group = batch.Groups.First();
        var child = Cart.Create(group.CartId, _buyer.Id.Value, _buyer.ExternalUserId, ["legacy"], null, batch.ScopeId);
        var childEntry = db.Add(child);
        childEntry.Property(x => x.CheckoutBatchId).CurrentValue = batch.Id;
        childEntry.Property(x => x.ReservationId).CurrentValue = group.ReservationId;
        await AssertPostgresConstraintAsync(db, PostgresErrorCodes.CheckViolation, "CK_Carts_BatchChild");
    }

    [CartPostgresFact]
    public async Task BatchConcurrencyTokenRejectsStaleWrite()
    {
        using var firstScope = _provider.CreateScope();
        using var secondScope = _provider.CreateScope();
        var first = firstScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var second = secondScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var batch = NewCheckoutBatch();
        first.Add(batch);
        await first.SaveChangesAsync();
        var stale = await second.Set<CheckoutBatch>().SingleAsync(x => x.Id == batch.Id);

        batch.Close(CheckoutBatchStatus.Cancelled, null);
        await first.SaveChangesAsync();
        stale.Close(CheckoutBatchStatus.Failed, "STOCK_UNAVAILABLE");

        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    [CartPostgresFact]
    public async Task CheckoutBatchMigrationRoundTripsWithExistingOrder()
    {
        var cart = await Ready(["migration-order"]);
        (await Store.PayAsync(cart.Id, cart.BuyerId.Value, cart.ReservationId, default)).IsSuccess.Should().BeTrue();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261214135734_AddPhysicalProductPurchaseExternalParentId");
        await migrator.MigrateAsync();

        db.ChangeTracker.Clear();
        var existing = await Store.FindAsync(cart.Id, cart.BuyerId.Value, default);
        existing!.Status.Should().Be(CartStatus.Paid);
        existing.CheckoutBatchId.Should().BeNull();
        existing.Items.Single().ExternalItemId.Should().Be("migration-order");
        (await db.Set<CoursePurchase>().AnyAsync(x => x.CartId == cart.Id)).Should().BeTrue();
    }

    [CartPostgresFact]
    public async Task CheckoutBatchMigrationRefusesToDiscardGroupedPurchases()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var batch = await PersistReadyBatchAsync(db);
        var migrator = db.GetService<IMigrator>();

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            migrator.MigrateAsync("20261214135734_AddPhysicalProductPurchaseExternalParentId"));
        exception.MessageText.Should().Be("Cannot remove checkout batches while batch records exist.");
        (await db.Set<CheckoutBatch>().AnyAsync(x => x.Id == batch.Id)).Should().BeTrue();
    }

    private static async Task AssertPostgresConstraintAsync(ApplicationDbContext db, string code, string constraint)
    {
        var failure = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        var postgres = failure.InnerException.Should().BeOfType<PostgresException>().Subject;
        postgres.SqlState.Should().Be(code);
        postgres.ConstraintName.Should().Be(constraint);
    }

    [CartPostgresFact]
    public async Task ConcurrentSettlementPersistsOneDebitAndEveryChild()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var b = await PersistReadyBatchAsync(db);
        var tx = scope.ServiceProvider.GetRequiredService<IBatchTransaction>();
        await tx.Pay(b, BatchSettlement.Apply, default);
        var store = scope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
        var pending = (await store.FindAsync(b.Id, _buyer.Id.Value, b.ScopeId, default))!.Batch;
        pending.Status.Should().Be(CheckoutBatchStatus.Finalizing);
        await Task.WhenAll(tx.Pay(pending, BatchSettlement.Apply, default),
            tx.Pay(pending, BatchSettlement.Apply, default));
        var result = await store.FindAsync(b.Id, _buyer.Id.Value, b.ScopeId, default);
        result!.Batch.Status.Should().Be(CheckoutBatchStatus.Paid);
        result.Orders.Should().HaveCount(3);
        var wallet = await db.Set<ByeMoney.Domain.Modules.Wallet.Wallets.Wallet>().AsNoTracking()
            .SingleAsync(w => w.UserId == _buyer.Id && w.ScopeId == b.ScopeId);
        wallet.TotalBalance.Should().Be(735);
        var ledger = await db.Set<ByeMoney.Domain.Modules.Wallet.Ledgers.LedgerEntry>().ToListAsync();
        ledger.Sum(x => x.Amount).Should().Be(0);
        ledger.Where(x => x.Amount < 0).Sum(x => x.Amount).Should().Be(-265);
    }

    [CartPostgresFact]
    public async Task ConcurrentTopUpConfirmationAndInterruptedDebitAreRecoverable()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var wallet = await db.Set<ByeMoney.Domain.Modules.Wallet.Wallets.Wallet>()
            .SingleAsync(x => x.UserId == _buyer.Id && x.ScopeId == FinancialScope.TarheElahi);
        wallet.ApplyDebit(840);
        var b = await PersistReadyBatchAsync(db);
        var tx = scope.ServiceProvider.GetRequiredService<IBatchTransaction>();
        var store = scope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
        async Task<CheckoutBatchRead> Read() =>
            (await store.FindAsync(b.Id, _buyer.Id.Value, b.ScopeId, default))!;
        Task Race(CheckoutBatch state) => Task.WhenAll(tx.Pay(state, BatchSettlement.Apply, default),
            tx.Pay(state, BatchSettlement.Apply, default));

        await Race(b);
        var awaiting = await Read();
        awaiting.Batch.Status.Should().Be(CheckoutBatchStatus.AwaitingTopUp);
        var top = await db.Set<TopUpRequest>().SingleAsync(t => t.CheckoutBatchId == b.Id);
        top.AmountNoor.Should().Be(105);
        top.ConfirmGateway("tx", "ref", "SEP").IsSuccess.Should().BeTrue();
        top.ConfirmGateway("tx", "ref", "SEP").IsSuccess.Should().BeTrue();
        wallet.ApplyCredit(top.AmountNoor);
        await db.SaveChangesAsync();
        await Race(awaiting.Batch);
        var pending = await Read();
        pending.Batch.Status.Should().Be(CheckoutBatchStatus.Finalizing);

        await Assert.ThrowsAsync<IOException>(() => tx.Pay(pending.Batch, (batch, charge, funds) =>
        {
            BatchSettlement.Apply(batch, charge, funds);
            throw new IOException("simulated interruption before persistence");
        }, default));
        (await Read()).Orders.Should().BeEmpty();
        await db.Entry(wallet).ReloadAsync();
        wallet.TotalBalance.Should().Be(265);
        await Race(pending.Batch);
        (await Read()).Orders.Should().HaveCount(3);
        await db.Entry(wallet).ReloadAsync();
        wallet.TotalBalance.Should().Be(0);
    }
}


