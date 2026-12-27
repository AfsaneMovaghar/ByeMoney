using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ByeMoney.UnitTests;

public sealed partial class CartPostgresTests
{
    private CartService NewCartService()
    {
        var scope = _provider.CreateScope();
        return scope.ServiceProvider.GetRequiredService<CartService>();
    }

    private BatchHandler NewBatchHandler(IBatchReservations remote)
    {
        var scope = _provider.CreateScope();
        var sp = scope.ServiceProvider;
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(x => x.UserId).Returns(_buyer.Id.Value);
        var tx = sp.GetRequiredService<IBatchTransaction>();
        var batches = sp.GetRequiredService<ICheckoutBatchStore>();
        var replacement = new CheckoutReplacementCoordinator(
            sp.GetRequiredService<ICheckoutReplacementStore>(),
            sp.GetRequiredService<ICartStore>(),
            _pricing.Object,
            remote,
            tx,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CheckoutReplacementCoordinator>.Instance);
        var processor = new BatchProcessor(batches, tx, remote, Microsoft.Extensions.Logging.Abstractions.NullLogger<BatchProcessor>.Instance);
        return new BatchHandler(
            current.Object,
            sp.GetRequiredService<IUserRepository>(),
            batches,
            remote,
            processor,
            replacement,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<BatchHandler>.Instance);
    }

    private static ReservedBatch BuildReserved(CheckoutBatch batch)
    {
        var sample = CheckoutBatchTests.Quotes();
        var groups = sample.Select(g => new BatchGroup(
            g.GroupKey, g.ShippingOriginId, g.ShippingOriginLabel, g.ShippingRuleLabel,
            g.Items.Select(i => new BatchLine(
                CheckoutBatch.ItemTypeKey(i.Type), i.ExternalItemId, i.ParentExternalId,
                i.Quantity, i.Title, i.BasePriceInNoor, i.ItemDiscountInNoor, i.CouponDiscountInNoor, i.PriceInNoor)).ToArray(),
            g.Totals)).ToArray();
        var totals = new CheckoutBatchTotals(330, 25, 50, 10, 265);
        var quote = new BatchQuote(batch.CouponCode, "address-v1", groups, totals);
        var details = sample.Select(g => new GroupFacts(
            g.GroupKey, Guid.NewGuid(), null, g.PackagingAmountInNoor,
            g.EstimatedCarrierCostIrr, g.RequestPostexPackaging,
            g.Items.Select(i => new LineFacts(
                CheckoutBatch.ItemTypeKey(i.Type), i.ExternalItemId, i.UnitSupplyCostAmount,
                i.UnitSupplyCostCurrency, i.Parcel)).ToArray())).ToArray();
        var addr = CheckoutBatchTests.Address();
        var rAddr = new ReservationAddress(addr.Province, addr.City, addr.PostalCode, addr.FullAddress,
            addr.RecipientName, addr.RecipientPhone, addr.CityDocumentId!, addr.Version);
        return new ReservedBatch(batch.Id, batch.BuyerExternalUserId, "reserved", Guid.NewGuid(),
            DateTime.UtcNow.AddMinutes(15), quote, rAddr, details);
    }

    private static BatchItem[] BatchSelectionItems() =>
        CheckoutBatchTests.Selection()
            .Select(i => new BatchItem(CheckoutBatch.ItemTypeKey(i.Type), i.ExternalId, i.Quantity))
            .ToArray();

    private void SetupCartPrepareSuccess(string itemId = "new-course")
    {
        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest req, CancellationToken _) => Result<CartQuote>.Success(
                new(req.CartId, req.BuyerExternalUserId, req.CouponCode, [new(itemId, "دوره جدید", 50, 0, 0, 50)])));
    }

    private async Task<CheckoutBatch> PersistAwaitingBatchAsync(string topUpCase)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var batch = await PersistReadyBatchAsync(db);
        var topUp = TopUpRequest.CreateGateway(batch.BuyerId, 25, 1000, batch.ScopeId);
        batch.AwaitTopUp(batch.QuoteVersion!.Value, topUp);
        if (topUpCase == "UnderReview")
        {
            topUp.RecordGatewayResult("evt-b-ur-" + Guid.NewGuid().ToString("N"), "SEP", GatewayResultKinds.Unknown, "tx", "rrn", "-2", 25000, 25000, DateTime.UtcNow);
        }
        else if (topUpCase == "Rejected")
        {
            topUp.Reject("cancelled");
        }
        else if (topUpCase == "Unresolved")
        {
            topUp.OpenFinancialReview("case-" + Guid.NewGuid().ToString("N"), FinancialReviewReasonCodes.NoCallback);
            var ev = new FinancialReviewEvidence(
                OperationId: Guid.NewGuid(), ExpectedRevision: 1, CheckedReportDate: DateOnly.FromDateTime(DateTime.UtcNow),
                MatchingDepositFound: false, Note: "not found", DepositReference: null, DepositDate: null,
                DepositAmountRial: null, ManualRefundReference: null);
            topUp.ResolveManualReview(topUp.ReviewCaseId!, FinancialReviewOutcomeCodes.NoMatchingDeposit, null, ev, Guid.NewGuid(), "Admin");
        }
        else if (topUpCase == "ManuallyRefunded")
        {
            topUp.OpenFinancialReview("case-" + Guid.NewGuid().ToString("N"), FinancialReviewReasonCodes.NoCallback);
            var ev = new FinancialReviewEvidence(
                OperationId: Guid.NewGuid(), ExpectedRevision: 1, CheckedReportDate: DateOnly.FromDateTime(DateTime.UtcNow),
                MatchingDepositFound: null, Note: "refunded", DepositReference: null, DepositDate: null,
                DepositAmountRial: null, ManualRefundReference: "ref-" + Guid.NewGuid().ToString("N"));
            topUp.ResolveManualReview(topUp.ReviewCaseId!, FinancialReviewOutcomeCodes.ManualRefund, null, ev, Guid.NewGuid(), "Admin");
        }
        else if (topUpCase == "Exceptional")
        {
            topUp.Reject("cancelled");
            topUp.RecordGatewayResult("evt-b-ex-" + Guid.NewGuid().ToString("N"), "SEP", GatewayResultKinds.Verified, "tx-ex-" + Guid.NewGuid().ToString("N"), "rrn-ex", "0", 25000, 25000, DateTime.UtcNow);
            var ev = new FinancialReviewEvidence(
                OperationId: Guid.NewGuid(), ExpectedRevision: 1, CheckedReportDate: DateOnly.FromDateTime(DateTime.UtcNow),
                MatchingDepositFound: true, Note: "exc", DepositReference: "dep-ex",
                DepositDate: DateOnly.FromDateTime(DateTime.UtcNow), DepositAmountRial: 25000, ManualRefundReference: null);
            topUp.ResolveManualReview(topUp.ReviewCaseId!, FinancialReviewOutcomeCodes.ConfirmedExceptional, "dep-ex", ev, Guid.NewGuid(), "Admin");
        }
        else if (topUpCase == "Confirmed")
        {
            topUp.ConfirmGateway("tx-ok-" + Guid.NewGuid().ToString("N"), "rrn-ok", "SEP");
        }
        db.Add(topUp);
        await db.SaveChangesAsync();
        return batch;
    }

    private async Task<Guid?> BatchTopUpIdAsync(Guid batchId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Set<TopUpRequest>()
            .Where(t => t.CheckoutBatchId == batchId)
            .Select(t => (Guid?)t.Id.Value)
            .SingleOrDefaultAsync();
    }

    [CartPostgresFact]
    public async Task ReplaceCartWithBatch_ReleasesCartBeforePreparingBatch()
    {
        var oldCart = await AwaitingTopUp();
        var sequence = new List<string>();
        _pricing.Setup(x => x.TransitionAsync(It.Is<CartTransitionRequest>(r => r.CartId == oldCart.ReservationId), "release", It.IsAny<CancellationToken>()))
            .Callback(() => sequence.Add("release-cart"))
            .ReturnsAsync(Result.Success());

        var remote = new Mock<IBatchReservations>();
        remote.Setup(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()))
            .Callback(() => sequence.Add("prepare-batch"))
            .ReturnsAsync((CheckoutBatch b, CancellationToken _) => BuildReserved(b));

        var handler = NewBatchHandler(remote.Object);
        var target = new CheckoutReplaceTarget("cart", oldCart.Id, ExpectedStatus: "AwaitingTopUp", ExpectedTopUpRequestId: oldCart.TopUpRequestId, ExpectedReservationId: oldCart.ReservationId);
        var result = await handler.Handle(new BatchRequest(
            BatchAction.Checkout, Guid.NewGuid(), Items: BatchSelectionItems(), Coupon: "OFF", ReplaceTarget: target), default);

        result.Status.Should().Be(201, result.Error?.Code + ": " + result.Error?.Error);
        sequence.Should().Equal("release-cart", "prepare-batch");
        var closed = (await Store.FindAsync(oldCart.Id, _buyer.Id.Value, default))!;
        closed.Status.Should().Be(CartStatus.Failed);
        closed.Synchronized.Should().BeTrue();
    }

    [CartPostgresFact]
    public async Task ReplaceBatchWithCart_AllStatusesPreserveOutcomeAndReleaseFirst()
    {
        var cases = new[]
        {
            ("Pending", CheckoutBatchStatus.Failed, CartErrorCodes.BatchReplaced),
            ("UnderReview", CheckoutBatchStatus.Review, "TOPUP_REVIEW"),
            ("Rejected", CheckoutBatchStatus.Failed, "TOPUP_REJECTED"),
            ("Unresolved", CheckoutBatchStatus.Review, "TOPUP_REVIEW"),
            ("ManuallyRefunded", CheckoutBatchStatus.Failed, "TOPUP_REFUNDED"),
            ("Exceptional", CheckoutBatchStatus.Failed, "TOPUP_EXCEPTIONAL")
        };

        foreach (var (topUpCase, expectedStatus, expectedReason) in cases)
        {
            var oldBatch = await PersistAwaitingBatchAsync(topUpCase);
            var oldTopUpId = await BatchTopUpIdAsync(oldBatch.Id);
            var sequence = new List<string>();
            var remote = new Mock<IBatchReservations>();
            remote.Setup(x => x.Transition(It.Is<CheckoutBatch>(b => b.Id == oldBatch.Id), "release", It.IsAny<CancellationToken>()))
                .Callback(() => sequence.Add($"release-{topUpCase}"))
                .Returns(Task.CompletedTask);

            _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
                .Callback(() => sequence.Add($"prepare-{topUpCase}"))
                .ReturnsAsync((CartQuoteRequest req, CancellationToken _) => Result<CartQuote>.Success(
                    new(req.CartId, req.BuyerExternalUserId, req.CouponCode, [new($"c-{topUpCase}", "دوره", 50, 0, 0, 50)])));

            using var scope = _provider.CreateScope();
            var sp = scope.ServiceProvider;
            var cartService = new CartService(
                sp.GetRequiredService<ICartStore>(),
                _pricing.Object,
                sp.GetRequiredService<IUserRepository>(),
                sp.GetRequiredService<IWalletRepository>(),
                sp.GetRequiredService<ByeMoney.Application.Modules.Settings.Interfaces.ISystemSettingRepository>(),
                sp.GetRequiredService<ByeMoney.Application.Modules.Purchases.Interfaces.ICoursePurchaseRepository>(),
                sp.GetRequiredService<ITopUpRequestRepository>(),
                replacementStore: sp.GetRequiredService<ICheckoutReplacementStore>(),
                replacementCoordinator: new CheckoutReplacementCoordinator(
                    sp.GetRequiredService<ICheckoutReplacementStore>(),
                    sp.GetRequiredService<ICartStore>(),
                    _pricing.Object,
                    remote.Object,
                    sp.GetRequiredService<IBatchTransaction>(),
                    Microsoft.Extensions.Logging.Abstractions.NullLogger<CheckoutReplacementCoordinator>.Instance));

            var target = new CheckoutReplaceTarget("batch", oldBatch.Id, oldBatch.QuoteVersion, "AwaitingTopUp", oldTopUpId);
            var cartId = Guid.NewGuid();
            var prepared = await cartService.PrepareAsync(_buyer.Id.Value, cartId, [new CartItemInput($"c-{topUpCase}")], null, target, default);

            prepared.IsSuccess.Should().BeTrue();
            sequence.Should().Equal($"release-{topUpCase}", $"prepare-{topUpCase}");

            var batches = sp.GetRequiredService<ICheckoutBatchStore>();
            var closed = (await batches.FindAsync(oldBatch.Id, _buyer.Id.Value, FinancialScope.TarheElahi, default))!;
            closed.Batch.Status.Should().Be(expectedStatus);
            closed.Batch.ReasonCode.Should().Be(expectedReason);
            closed.Batch.SyncStatus.Should().Be(CheckoutBatchSyncStatus.Synced);

            await Store.FailAsync(cartId, _buyer.Id.Value, false, cartId, default);
            await Store.RecordSynchronizationAsync(cartId, _buyer.Id.Value, true, null, cartId, default);
        }
    }

    [CartPostgresFact]
    public async Task ReplaceBatchWithBatch_UsesFreshIdAndLateConfirmationOnlyCreditsWallet()
    {
        var oldBatch = await PersistAwaitingBatchAsync("Pending");
        var oldTopUpId = (await BatchTopUpIdAsync(oldBatch.Id))!.Value;

        var remote = new Mock<IBatchReservations>();
        remote.Setup(x => x.Transition(It.Is<CheckoutBatch>(b => b.Id == oldBatch.Id), "release", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        remote.Setup(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CheckoutBatch b, CancellationToken _) => BuildReserved(b));

        var handler = NewBatchHandler(remote.Object);
        var target = new CheckoutReplaceTarget("batch", oldBatch.Id, oldBatch.QuoteVersion, "AwaitingTopUp", oldTopUpId);
        var newBatchId = Guid.NewGuid();
        var replaced = await handler.Handle(new BatchRequest(
            BatchAction.Checkout, newBatchId, Items: BatchSelectionItems(), Coupon: "OFF", ReplaceTarget: target), default);

        replaced.Status.Should().Be(201, replaced.Error?.Code + ": " + replaced.Error?.Error);
        replaced.View!.BatchId.Should().Be(newBatchId);

        var before = await Financials();
        using (var lateScope = _provider.CreateScope())
        {
            var db = lateScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(oldTopUpId));
            topUp!.ConfirmGateway("late-batch-tx", "late-batch-rrn", "SEP").IsSuccess.Should().BeTrue();
            await lateScope.ServiceProvider.GetRequiredService<ITopUpSettlementService>().SettleAsync(topUp);
        }

        using (var checkScope = _provider.CreateScope())
        {
            var batches = checkScope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
            var oldAfter = (await batches.FindAsync(oldBatch.Id, _buyer.Id.Value, FinancialScope.TarheElahi, default))!;
            oldAfter.Batch.Status.Should().Be(CheckoutBatchStatus.Failed);
            oldAfter.Batch.ReasonCode.Should().Be(CartErrorCodes.BatchReplaced);
            oldAfter.TopUp!.Status.Should().Be(TopUpStatus.Confirmed);
            oldAfter.Orders.Should().BeEmpty();
            var view = BatchView.From(oldAfter);
            view.TopUpStatus.Should().Be(nameof(TopUpStatus.Confirmed));
            (await batches.GetPendingAsync(default)).Should().BeEmpty();
        }

        var after = await Financials();
        after.Purchases.Should().Be(before.Purchases);
        after.Debit.Should().Be(before.Debit);
        after.Balance.Should().Be(before.Balance + 25m);
    }

    [CartPostgresFact]
    public async Task StaleAndImplicitRequestsCannotCloseNewerActivePurchase()
    {
        var remote = new Mock<IBatchReservations>();
        var handler = NewBatchHandler(remote.Object);
        var activeBatch = await PersistAwaitingBatchAsync("Pending");
        var activeTopUpId = await BatchTopUpIdAsync(activeBatch.Id);

        // درخواست تازه بدون replaceTarget
        var implicitBatch = await handler.Handle(new BatchRequest(
            BatchAction.Checkout, Guid.NewGuid(), Items: BatchSelectionItems(), Coupon: "OFF"), default);
        implicitBatch.Status.Should().Be(409);
        implicitBatch.Error!.Code.Should().Be(CartErrorCodes.ActiveCheckout);

        var cartService = NewCartService();
        var implicitCart = await cartService.PrepareAsync(_buyer.Id.Value, Guid.NewGuid(), ["fresh"], null, default);
        implicitCart.IsFailure.Should().BeTrue();
        implicitCart.ErrorCode.Should().Be(CartErrorCodes.ActiveCheckout);

        // نسخهٔ قدیمی quoteVersion
        var staleQuoteTarget = new CheckoutReplaceTarget("batch", activeBatch.Id, Guid.NewGuid(), "AwaitingTopUp", activeTopUpId);
        var staleQuote = await handler.Handle(new BatchRequest(
            BatchAction.Checkout, Guid.NewGuid(), Items: BatchSelectionItems(), Coupon: "OFF", ReplaceTarget: staleQuoteTarget), default);
        staleQuote.Status.Should().Be(409);
        staleQuote.Error!.Code.Should().Be(CartErrorCodes.ActiveCheckout);

        // عدم تطابق topUpRequestId
        var staleTopUpTarget = new CheckoutReplaceTarget("batch", activeBatch.Id, activeBatch.QuoteVersion, "Ready", null);
        var staleTopUp = await cartService.PrepareAsync(_buyer.Id.Value, Guid.NewGuid(), [new CartItemInput("fresh")], null, staleTopUpTarget, default);
        staleTopUp.IsFailure.Should().BeTrue();
        staleTopUp.ErrorCode.Should().Be(CartErrorCodes.ActiveCheckout);

        // سبد قدیمی بسته‌شده نباید با بازگشایی، Batch فعال را ببندد
        var oldClosed = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["old-closed"], "OFF", FinancialScope.TarheElahi);
        oldClosed.SetQuote([new("old-closed", "دوره قدیمی", 100, 0, 0, 100)]);
        oldClosed.Fail();
        oldClosed.RecordSynchronization(true, null);
        using (var dbScope = _provider.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Add(oldClosed);
            await db.SaveChangesAsync();
        }
        var staleReopen = await cartService.PrepareAsync(_buyer.Id.Value, oldClosed.Id, ["old-closed"], "OFF", default);
        staleReopen.IsFailure.Should().BeTrue();
        staleReopen.ErrorCode.Should().Be(CartErrorCodes.ActiveCheckout);

        remote.Verify(x => x.Transition(It.IsAny<CheckoutBatch>(), "release", It.IsAny<CancellationToken>()), Times.Never);
        remote.Verify(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [CartPostgresFact]
    public async Task ConfirmedTopUpFinalizingAndPaidManualReviewRulesAreEnforced()
    {
        // ۱) شارژ Confirmed عادی محافظت می‌شود
        var confirmedBatch = await PersistAwaitingBatchAsync("Confirmed");
        var confirmedTopUpId = await BatchTopUpIdAsync(confirmedBatch.Id);
        var remote = new Mock<IBatchReservations>();
        var handler = NewBatchHandler(remote.Object);
        var blocked = await handler.Handle(new BatchRequest(
            BatchAction.Checkout, Guid.NewGuid(), Items: BatchSelectionItems(), Coupon: "OFF",
            ReplaceTarget: new("batch", confirmedBatch.Id, confirmedBatch.QuoteVersion, "AwaitingTopUp", confirmedTopUpId)), default);
        blocked.Status.Should().Be(409);
        blocked.Error!.Code.Should().Be(CartErrorCodes.ActiveCheckout);

        // ۲) سفارش Paid با ManualReview هرگز مانع خرید تازه نمی‌شود
        using (var dbScope = _provider.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var tracked = await db.Set<CheckoutBatch>().Include(x => x.Groups).SingleAsync(x => x.Id == confirmedBatch.Id);
            var topUp = await db.Set<TopUpRequest>().SingleAsync(x => x.CheckoutBatchId == confirmedBatch.Id);
            tracked.BeginFinalizing(tracked.QuoteVersion!.Value, topUp);
            db.AddRange(tracked.MarkPaid(tracked.QuoteVersion.Value));
            tracked.RecordRecovery("BATCH_CONFLICT", null, manualReview: true);
            await db.SaveChangesAsync();
        }

        SetupCartPrepareSuccess("after-paid-manual-review");
        var freshCart = await NewCartService().PrepareAsync(_buyer.Id.Value, Guid.NewGuid(), ["after-paid-manual-review"], null, default);
        freshCart.IsSuccess.Should().BeTrue();
    }

    [CartPostgresFact]
    public async Task ReleasePendingRetryAfterTransientErrorAndManualReviewBlock()
    {
        var oldBatch = await PersistAwaitingBatchAsync("Pending");
        var oldTopUpId = await BatchTopUpIdAsync(oldBatch.Id);
        var remote = new Mock<IBatchReservations>();
        remote.SetupSequence(x => x.Transition(It.Is<CheckoutBatch>(b => b.Id == oldBatch.Id), "release", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("lost response"))
            .Returns(Task.CompletedTask);
        remote.Setup(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CheckoutBatch b, CancellationToken _) => BuildReserved(b));

        var handler = NewBatchHandler(remote.Object);
        var target = new CheckoutReplaceTarget("batch", oldBatch.Id, oldBatch.QuoteVersion, "AwaitingTopUp", oldTopUpId);
        var newId = Guid.NewGuid();

        var first = await handler.Handle(new BatchRequest(
            BatchAction.Checkout, newId, Items: BatchSelectionItems(), Coupon: "OFF", ReplaceTarget: target), default);
        first.Status.Should().Be(503);
        first.Error!.Code.Should().Be(CartErrorCodes.BatchUnavailable);
        remote.Verify(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()), Times.Never);

        using (var checkScope = _provider.CreateScope())
        {
            var batches = checkScope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
            var pending = (await batches.FindAsync(oldBatch.Id, _buyer.Id.Value, FinancialScope.TarheElahi, default))!;
            pending.Batch.Status.Should().Be(CheckoutBatchStatus.Failed);
            pending.Batch.ReasonCode.Should().Be(CartErrorCodes.BatchReplaced);
            pending.Batch.SyncStatus.Should().Be(CheckoutBatchSyncStatus.ReleasePending);
        }

        // تلاش مجدد پس از قطع موقت release را تمام می‌کند و سپس رزرو تازه می‌سازد
        var retry = await handler.Handle(new BatchRequest(
            BatchAction.Checkout, newId, Items: BatchSelectionItems(), Coupon: "OFF", ReplaceTarget: target), default);
        retry.Status.Should().Be(201, retry.Error?.Code + ": " + retry.Error?.Error);
        remote.Verify(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [CartPostgresFact]
    public async Task ReplacedCartCannotIssueTopUpTokenEvenWithPendingTopUp()
    {
        var oldCart = await AwaitingTopUp();
        await Store.FailAsync(oldCart.Id, _buyer.Id.Value, false, oldCart.ReservationId, default);

        var topUpResult = await Store.CreateTopUpAsync(oldCart.Id, _buyer.Id.Value, default);
        topUpResult.IsFailure.Should().BeTrue();
        topUpResult.ErrorCode.Should().Be(CartErrorCodes.Conflict);
    }

    [CartPostgresFact]
    public async Task PermanentReleaseFailureOnNonPaidBatchBlocksNewReserve()
    {
        var oldBatch = await PersistAwaitingBatchAsync("Pending");
        var oldTopUpId = await BatchTopUpIdAsync(oldBatch.Id);
        var remote = new Mock<IBatchReservations>();
        remote.Setup(x => x.Transition(It.Is<CheckoutBatch>(b => b.Id == oldBatch.Id), "release", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ReservationException(new("BATCH_CONFLICT", "already committed", oldBatch.Id, [])));

        var handler = NewBatchHandler(remote.Object);
        var target = new CheckoutReplaceTarget("batch", oldBatch.Id, oldBatch.QuoteVersion, "AwaitingTopUp", oldTopUpId);

        var first = await handler.Handle(new BatchRequest(
            BatchAction.Checkout, Guid.NewGuid(), Items: BatchSelectionItems(), Coupon: "OFF", ReplaceTarget: target), default);
        first.Status.Should().Be(409);
        first.Error!.Code.Should().Be(CartErrorCodes.BatchConflict);
        first.Error!.BatchId.Should().Be(oldBatch.Id);

        // خرید بعدی (حتی Cart) نباید روی رزرو آزادنشده ساخته شود
        var blockedCart = await NewCartService().PrepareAsync(_buyer.Id.Value, Guid.NewGuid(), ["blocked"], null, default);
        blockedCart.IsFailure.Should().BeTrue();
        blockedCart.ErrorCode.Should().Be(CartErrorCodes.BatchConflict);
        remote.Verify(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [CartPostgresFact]
    public async Task ConcurrentBatchReplacementVsGatewayCallback_NeverDoubleDebitsOrCreatesGhostOrder()
    {
        var oldBatch = await PersistAwaitingBatchAsync("Pending");
        var oldTopUpId = (await BatchTopUpIdAsync(oldBatch.Id))!.Value;

        var remote = new Mock<IBatchReservations>();
        remote.Setup(x => x.Transition(It.Is<CheckoutBatch>(b => b.Id == oldBatch.Id), "release", It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        remote.Setup(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CheckoutBatch b, CancellationToken _) => BuildReserved(b));

        var before = await Financials();
        var target = new CheckoutReplaceTarget("batch", oldBatch.Id, oldBatch.QuoteVersion, "AwaitingTopUp", oldTopUpId);

        var replaceTask = Task.Run(() => NewBatchHandler(remote.Object).Handle(
            new BatchRequest(BatchAction.Checkout, Guid.NewGuid(), Items: BatchSelectionItems(), Coupon: "OFF", ReplaceTarget: target), default));
        var callbackTask = Task.Run(async () =>
        {
            using var scope = _provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(oldTopUpId));
            var confirm = topUp!.ConfirmGateway("race-tx", "race-rrn", "SEP");
            if (confirm.IsSuccess)
            {
                await scope.ServiceProvider.GetRequiredService<ITopUpSettlementService>().SettleAsync(topUp);
            }
        });

        await Task.WhenAll(replaceTask, callbackTask);
        var after = await Financials();

        // در هر دو ترتیب رقابت: شارژ فقط یک‌بار اعتبار ایجاد کرده و هیچ برداشتی روی سفارش قدیمی رخ نداده است
        after.Purchases.Should().Be(before.Purchases);
        after.Debit.Should().Be(before.Debit);
        after.Balance.Should().Be(before.Balance + 25m);

        using var verifyScope = _provider.CreateScope();
        var batches = verifyScope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
        var oldAfter = (await batches.FindAsync(oldBatch.Id, _buyer.Id.Value, FinancialScope.TarheElahi, default))!;
        oldAfter.TopUp!.Status.Should().Be(TopUpStatus.Confirmed);
        oldAfter.Orders.Should().BeEmpty();

        if (replaceTask.Result.Status == 201)
        {
            oldAfter.Batch.Status.Should().Be(CheckoutBatchStatus.Failed);
            oldAfter.Batch.ReasonCode.Should().Be(CartErrorCodes.BatchReplaced);
        }
        else
        {
            replaceTask.Result.Status.Should().Be(409);
            replaceTask.Result.Error!.Code.Should().Be(CartErrorCodes.ActiveCheckout);
            oldAfter.Batch.Status.Should().Be(CheckoutBatchStatus.AwaitingTopUp);
        }
    }

    [CartPostgresFact]
    public async Task ConcurrentCartReplacementVsGatewayCallback_NeverDoubleDebitsOrLosesCredit()
    {
        var oldCart = await AwaitingTopUp();
        var oldTopUpId = oldCart.TopUpRequestId!.Value;
        SetupCartPrepareSuccess("race-cart-new");

        var before = await Financials();
        var target = new CheckoutReplaceTarget("cart", oldCart.Id, ExpectedStatus: "AwaitingTopUp", ExpectedTopUpRequestId: oldTopUpId, ExpectedReservationId: oldCart.ReservationId);

        var replaceTask = Task.Run(() => NewCartService().PrepareAsync(
            _buyer.Id.Value, Guid.NewGuid(), [new CartItemInput("race-cart-new")], null, target, default));
        var callbackTask = Task.Run(async () =>
        {
            using var scope = _provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(oldTopUpId));
            var confirm = topUp!.ConfirmGateway("race-cart-tx", "race-cart-rrn", "SEP");
            if (confirm.IsSuccess)
            {
                await scope.ServiceProvider.GetRequiredService<ITopUpSettlementService>().SettleAsync(topUp);
            }
        });

        await Task.WhenAll(replaceTask, callbackTask);
        var after = await Financials();

        after.Purchases.Should().Be(before.Purchases);
        after.Debit.Should().Be(before.Debit);
        after.Balance.Should().Be(before.Balance + 169m);

        var oldAfter = (await Store.FindAsync(oldCart.Id, _buyer.Id.Value, default))!;
        if (replaceTask.Result.IsSuccess)
        {
            oldAfter.Status.Should().Be(CartStatus.Failed);
            await NewCartService().ProcessAsync(oldAfter, default);
            var afterProcess = await Financials();
            afterProcess.Purchases.Should().Be(before.Purchases);
            afterProcess.Debit.Should().Be(before.Debit);
        }
        else
        {
            replaceTask.Result.ErrorCode.Should().Be(CartErrorCodes.Conflict);
            oldAfter.Status.Should().Be(CartStatus.AwaitingTopUp);
        }
    }
}
