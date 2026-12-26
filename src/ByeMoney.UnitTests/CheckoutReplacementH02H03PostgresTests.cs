using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Interfaces;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ByeMoney.UnitTests;

public sealed partial class CartPostgresTests
{
    private sealed class GateReplacementStore(
        ICheckoutReplacementStore inner,
        TaskCompletionSource decisionReached,
        TaskCompletionSource proceed) : ICheckoutReplacementStore
    {
        public async Task<CheckoutReplacementState> DecideAsync(
            Guid buyerId,
            string scopeId,
            string requestedType,
            Guid requestedId,
            CheckoutReplaceTarget? replaceTarget,
            CancellationToken ct)
        {
            var result = await inner.DecideAsync(buyerId, scopeId, requestedType, requestedId, replaceTarget, ct);
            decisionReached.TrySetResult();
            await proceed.Task.WaitAsync(ct);
            return result;
        }

        public Task<CheckoutReplacementState> DecideSameCartReopenAsync(
            Guid buyerId,
            string scopeId,
            Guid cartId,
            Guid? expectedReservationId,
            CancellationToken ct) =>
            inner.DecideSameCartReopenAsync(buyerId, scopeId, cartId, expectedReservationId, ct);
    }

    private CartService NewCartServiceWithReplacementStore(ICheckoutReplacementStore replacementStore)
    {
        var scope = _provider.CreateScope();
        var sp = scope.ServiceProvider;
        return new CartService(
            sp.GetRequiredService<ICartStore>(),
            _pricing.Object,
            sp.GetRequiredService<IUserRepository>(),
            sp.GetRequiredService<IWalletRepository>(),
            sp.GetRequiredService<ISystemSettingRepository>(),
            sp.GetRequiredService<ICoursePurchaseRepository>(),
            sp.GetRequiredService<ITopUpRequestRepository>(),
            replacementStore: replacementStore,
            replacementCoordinator: new CheckoutReplacementCoordinator(
                replacementStore,
                sp.GetRequiredService<ICartStore>(),
                _pricing.Object,
                Mock.Of<IBatchReservations>(),
                sp.GetRequiredService<IBatchTransaction>(),
                NullLogger<CheckoutReplacementCoordinator>.Instance));
    }

    private BatchHandler NewBatchHandlerWithReplacementStore(
        ICheckoutReplacementStore replacementStore,
        IBatchReservations remote)
    {
        var scope = _provider.CreateScope();
        var sp = scope.ServiceProvider;
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(x => x.UserId).Returns(_buyer.Id.Value);
        var tx = sp.GetRequiredService<IBatchTransaction>();
        var batches = sp.GetRequiredService<ICheckoutBatchStore>();
        var replacement = new CheckoutReplacementCoordinator(
            replacementStore,
            sp.GetRequiredService<ICartStore>(),
            _pricing.Object,
            remote,
            tx,
            NullLogger<CheckoutReplacementCoordinator>.Instance);
        var processor = new BatchProcessor(batches, tx, remote, NullLogger<BatchProcessor>.Instance);
        return new BatchHandler(
            current.Object,
            sp.GetRequiredService<IUserRepository>(),
            batches,
            remote,
            processor,
            replacement,
            NullLogger<BatchHandler>.Instance);
    }

    private async Task<Cart> PersistUnsyncedClosedCartAsync(
        string? scopeId = null,
        Guid? adminUserId = null,
        Guid? batchId = null,
        bool expired = false,
        bool paid = false)
    {
        var items = new[] { new CartItemInput($"c-{Guid.NewGuid():N}") };
        var effectiveScope = scopeId ?? FinancialScope.TarheElahi;
        var cart = adminUserId.HasValue
            ? Cart.CreateAdminOrder(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, items, adminUserId.Value, "تستی", effectiveScope)
            : Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, items, null, effectiveScope);
        cart.SetQuote([new(items[0].ExternalId, "دوره", 100, 0, 0, 100)]);

        if (paid)
        {
            if (batchId.HasValue)
            {
                typeof(Cart).GetProperty(nameof(Cart.CheckoutBatchId))!.SetValue(cart, batchId.Value);
            }
            cart.MarkPaid();
        }
        else
        {
            if (batchId.HasValue)
            {
                typeof(Cart).GetProperty(nameof(Cart.CheckoutBatchId))!.SetValue(cart, batchId.Value);
            }
            if (expired)
            {
                using var scope = _provider.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                db.Add(cart);
                await db.SaveChangesAsync();
                await db.Database.ExecuteSqlInterpolatedAsync(
                    $"UPDATE \"Carts\" SET \"ExpiresAtUtc\" = {DateTime.UtcNow.AddMinutes(-5)} WHERE \"Id\" = {cart.Id}");
                var tracked = await db.Set<Cart>().AsTracking().SingleAsync(x => x.Id == cart.Id);
                await db.Entry(tracked).ReloadAsync();
                tracked.Fail(expired: true);
                tracked.Status.Should().Be(CartStatus.Expired);
                await db.SaveChangesAsync();
                return tracked;
            }
            cart.Fail(expired: false);
        }

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Add(cart);
            await db.SaveChangesAsync();
        }

        return cart;
    }

    [CartPostgresFact]
    public async Task H02_CartResponse_ExposesCurrentReservationId_AndUpdatesOnReopen()
    {
        var cart = await Ready(["a"]);
        var service = NewCartService();

        var active = await service.GetActiveAsync(_buyer.Id.Value, default);
        active.IsSuccess.Should().BeTrue();
        active.Value!.ReservationId.Should().Be(cart.ReservationId);

        var fetched = await service.GetAsync(_buyer.Id.Value, cart.Id, default);
        fetched.Value.ReservationId.Should().Be(cart.ReservationId);

        await Store.FailAsync(cart.Id, _buyer.Id.Value, false, cart.ReservationId, default);
        await Store.RecordSynchronizationAsync(cart.Id, _buyer.Id.Value, true, null, cart.ReservationId, default);

        SetupCartPrepareSuccess("a");
        var reopened = await service.PrepareAsync(
            _buyer.Id.Value, cart.Id, [new CartItemInput("a")], "OFF",
            replaceTarget: null, default, expectedReservationId: cart.ReservationId);

        reopened.IsSuccess.Should().BeTrue();
        reopened.Value.ReservationId.Should().NotBe(Guid.Empty);
        reopened.Value.ReservationId.Should().NotBe(cart.ReservationId);
    }

    [CartPostgresFact]
    public async Task H02_TwoTabsSameCartId_DifferentReservationId_ReadyNoTopUp_BlocksStaleTargets()
    {
        // تب ۱ رزرو R1 را دارد؛ سبد بسته و با رزرو جدید R2 (Ready و بدون شارژ) بازگشایی می‌شود
        var initial = await Ready(["a"]);
        var r1 = initial.ReservationId;
        await Store.FailAsync(initial.Id, _buyer.Id.Value, false, r1, default);
        await Store.RecordSynchronizationAsync(initial.Id, _buyer.Id.Value, true, null, r1, default);
        var reopened = (await Store.ReopenAsync(initial.Id, _buyer.Id.Value, r1, default)).Value;
        await Store.SetQuoteAsync(reopened.Id, _buyer.Id.Value, [new("a", "الف", 100, 0, 0, 100)], reopened.ReservationId, default);
        var r2 = reopened.ReservationId;
        r2.Should().NotBe(r1);
        reopened.TopUpRequestId.Should().BeNull();

        var service = NewCartService();
        var remote = new Mock<IBatchReservations>();
        remote.Setup(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CheckoutBatch b, CancellationToken _) => BuildReserved(b));
        var batchHandler = NewBatchHandler(remote.Object);

        // Cart -> Cart با نسخهٔ قدیمی R1، مفقود و نامعتبر
        var staleCartTarget = new CheckoutReplaceTarget("cart", initial.Id, ExpectedStatus: "Ready", ExpectedReservationId: r1);
        var missingVersionTarget = new CheckoutReplaceTarget("cart", initial.Id, ExpectedStatus: "Ready");
        var randomVersionTarget = new CheckoutReplaceTarget("cart", initial.Id, ExpectedStatus: "Ready", ExpectedReservationId: Guid.NewGuid());

        foreach (var target in new[] { staleCartTarget, missingVersionTarget, randomVersionTarget })
        {
            var cartResult = await service.PrepareAsync(_buyer.Id.Value, Guid.NewGuid(), [new CartItemInput("b")], null, target, default);
            cartResult.IsFailure.Should().BeTrue();
            cartResult.ErrorCode.Should().Be(CartErrorCodes.ActiveCheckout);

            var batchResult = await batchHandler.Handle(new BatchRequest(
                BatchAction.Checkout, Guid.NewGuid(), Items: BatchSelectionItems(), Coupon: "OFF", ReplaceTarget: target), default);
            batchResult.Status.Should().Be(409);
            batchResult.Error!.Code.Should().Be(CartErrorCodes.ActiveCheckout);
        }

        // رزرو جدید R2 همچنان Ready و دست‌نخورده است
        var stillActive = (await Store.FindAsync(initial.Id, _buyer.Id.Value, default))!;
        stillActive.Status.Should().Be(CartStatus.Ready);
        stillActive.ReservationId.Should().Be(r2);
        _pricing.Verify(x => x.TransitionAsync(It.Is<CartTransitionRequest>(r => r.CartId == r2), "release", It.IsAny<CancellationToken>()), Times.Never);
        remote.Verify(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()), Times.Never);

        // نسخهٔ صحیح R2 برای Cart -> Batch پذیرفته می‌شود
        var validTarget = new CheckoutReplaceTarget("cart", initial.Id, ExpectedStatus: "Ready", ExpectedReservationId: r2);
        var batchSuccess = await batchHandler.Handle(new BatchRequest(
            BatchAction.Checkout, Guid.NewGuid(), Items: BatchSelectionItems(), Coupon: "OFF", ReplaceTarget: validTarget), default);
        batchSuccess.Status.Should().Be(201);
        (await Store.FindAsync(initial.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Failed);
    }

    [CartPostgresFact]
    public async Task H02_ClosedReplaceTargetRetry_AndValidActiveReplay_WorkCorrectly()
    {
        var oldCart = await Ready(["a"]);
        var oldRes = oldCart.ReservationId;
        await Store.FailAsync(oldCart.Id, _buyer.Id.Value, false, oldRes, default);
        await Store.RecordSynchronizationAsync(oldCart.Id, _buyer.Id.Value, true, null, oldRes, default);

        SetupCartPrepareSuccess("b");
        var service = NewCartService();

        // نسخهٔ قدیمی روی هدف بسته‌شده رد می‌شود
        var staleClosed = await service.PrepareAsync(
            _buyer.Id.Value, Guid.NewGuid(), [new CartItemInput("b")], null,
            new("cart", oldCart.Id, ExpectedStatus: "Ready", ExpectedReservationId: Guid.NewGuid()), default);
        staleClosed.IsFailure.Should().BeTrue();
        staleClosed.ErrorCode.Should().Be(CartErrorCodes.ActiveCheckout);

        // retry با نسخهٔ صحیح هدف بسته‌شده موفق می‌شود
        var newCartId = Guid.NewGuid();
        var validRetry = await service.PrepareAsync(
            _buyer.Id.Value, newCartId, [new CartItemInput("b")], null,
            new("cart", oldCart.Id, ExpectedStatus: "Ready", ExpectedReservationId: oldRes), default);
        validRetry.IsSuccess.Should().BeTrue();
        var activeRes = validRetry.Value.ReservationId;

        // replay معتبر همان سبد Ready فعال (بدون expectedReservationId) هیچ release یا رزرو جدیدی ایجاد نمی‌کند
        var replay = await service.PrepareAsync(
            _buyer.Id.Value, newCartId, [new CartItemInput("b")], null,
            replaceTarget: null, default, expectedReservationId: null);
        replay.IsSuccess.Should().BeTrue();
        replay.Value.ReservationId.Should().Be(activeRes);
        _pricing.Verify(x => x.TransitionAsync(It.Is<CartTransitionRequest>(r => r.CartId == activeRes), "release", It.IsAny<CancellationToken>()), Times.Never);
    }

    [CartPostgresFact]
    public async Task H02_SameCartIdReopen_RequiresExactExpectedReservationId_ForAwaitingTopUpExpiredAndClosed()
    {
        SetupCartPrepareSuccess("a");
        var service = NewCartService();

        // ۱) AwaitingTopUp با شارژ Pending
        var awaiting = await AwaitingTopUp();
        var r1 = awaiting.ReservationId;

        var missingAwaiting = await service.PrepareAsync(
            _buyer.Id.Value, awaiting.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: null);
        missingAwaiting.IsFailure.Should().BeTrue();
        missingAwaiting.ErrorCode.Should().Be(CartErrorCodes.Conflict);

        var staleAwaiting = await service.PrepareAsync(
            _buyer.Id.Value, awaiting.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: Guid.NewGuid());
        staleAwaiting.IsFailure.Should().BeTrue();
        staleAwaiting.ErrorCode.Should().Be(CartErrorCodes.Conflict);

        (await Store.FindAsync(awaiting.Id, _buyer.Id.Value, default))!.ReservationId.Should().Be(r1);
        _pricing.Verify(x => x.TransitionAsync(It.Is<CartTransitionRequest>(r => r.CartId == r1), "release", It.IsAny<CancellationToken>()), Times.Never);

        // بازگشایی عمدی با R1 موفق است و R2 می‌سازد
        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest req, CancellationToken _) => Result<CartQuote>.Success(
                new(req.CartId, req.BuyerExternalUserId, req.CouponCode,
                    [new("a", "الف", 200, 0, 20, 180), new("b", "ب", 100, 0, 10, 90)])));
        var reopenOk = await service.PrepareAsync(
            _buyer.Id.Value, awaiting.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: r1);
        reopenOk.IsSuccess.Should().BeTrue();
        var r2 = reopenOk.Value.ReservationId;
        r2.Should().NotBe(r1);

        // درخواست دیررس با R1 پس از ایجاد R2 رد می‌شود و R2 دست‌نخورده می‌ماند
        var lateTab = await service.PrepareAsync(
            _buyer.Id.Value, awaiting.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: r1);
        lateTab.IsFailure.Should().BeTrue();
        lateTab.ErrorCode.Should().Be(CartErrorCodes.Conflict);
        (await Store.FindAsync(awaiting.Id, _buyer.Id.Value, default))!.ReservationId.Should().Be(r2);

        // ۲) Ready منقضی‌شده بدون نسخه یا با نسخهٔ قدیمی رد می‌شود، با نسخهٔ صحیح بازگشایی می‌شود
        using (var dbScope = _provider.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Carts\" SET \"ExpiresAtUtc\" = {DateTime.UtcNow.AddMinutes(-10)} WHERE \"Id\" = {awaiting.Id}");
        }

        var missingExpiredReady = await service.PrepareAsync(
            _buyer.Id.Value, awaiting.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: null);
        missingExpiredReady.IsFailure.Should().BeTrue();
        missingExpiredReady.ErrorCode.Should().Be(CartErrorCodes.Conflict);

        var reopenExpiredReady = await service.PrepareAsync(
            _buyer.Id.Value, awaiting.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: r2);
        reopenExpiredReady.IsSuccess.Should().BeTrue();
        var r3 = reopenExpiredReady.Value.ReservationId;
        r3.Should().NotBe(r2);

        // ۳) Failed و Expired بدون نسخه یا با نسخهٔ قدیمی بازگشایی نمی‌شوند
        await Store.FailAsync(awaiting.Id, _buyer.Id.Value, false, r3, default);
        await Store.RecordSynchronizationAsync(awaiting.Id, _buyer.Id.Value, true, null, r3, default);

        var missingClosed = await service.PrepareAsync(
            _buyer.Id.Value, awaiting.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: null);
        missingClosed.IsFailure.Should().BeTrue();
        missingClosed.ErrorCode.Should().Be(CartErrorCodes.Conflict);

        var reopenClosed = await service.PrepareAsync(
            _buyer.Id.Value, awaiting.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: r3);
        reopenClosed.IsSuccess.Should().BeTrue();
        reopenClosed.Value.ReservationId.Should().NotBe(r3);
    }

    [CartPostgresFact]
    public async Task H03_DeterministicRaceBetweenDecisionAndInsert_BlocksCartCreate_Reopen_AndBatchCreate()
    {
        SetupCartPrepareSuccess("race-item");

        // ۱) CartStore.CreateAsync
        {
            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var scope = _provider.CreateScope();
            var gate = new GateReplacementStore(scope.ServiceProvider.GetRequiredService<ICheckoutReplacementStore>(), reached, proceed);
            var svc = NewCartServiceWithReplacementStore(gate);
            var newCartId = Guid.NewGuid();

            var task = Task.Run(() => svc.PrepareAsync(_buyer.Id.Value, newCartId, [new CartItemInput("race-item")], null, default));
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var blockingCart = await PersistUnsyncedClosedCartAsync();
            proceed.SetResult();

            var result = await task;
            result.IsFailure.Should().BeTrue();
            result.ErrorCode.Should().Be(CartErrorCodes.Unavailable, result.ErrorMessage);
            (await Store.FindAsync(newCartId, _buyer.Id.Value, default)).Should().BeNull();
            _pricing.Verify(x => x.PrepareAsync(It.Is<CartQuoteRequest>(r => r.CartId == newCartId), It.IsAny<CancellationToken>()), Times.Never);

            await Store.RecordSynchronizationAsync(blockingCart.Id, _buyer.Id.Value, true, null, blockingCart.ReservationId, default);
            var retry = await NewCartService().PrepareAsync(_buyer.Id.Value, newCartId, [new CartItemInput("race-item")], null, default);
            retry.IsSuccess.Should().BeTrue();
            await Store.FailAsync(newCartId, _buyer.Id.Value, false, retry.Value.ReservationId, default);
            await Store.RecordSynchronizationAsync(newCartId, _buyer.Id.Value, true, null, retry.Value.ReservationId, default);
        }

        // ۲) CartStore.ReopenAsync
        {
            SetupCartPrepareSuccess("reopen-target");
            var targetCart = await Ready(["reopen-target"]);
            await Store.FailAsync(targetCart.Id, _buyer.Id.Value, false, targetCart.ReservationId, default);
            await Store.RecordSynchronizationAsync(targetCart.Id, _buyer.Id.Value, true, null, targetCart.ReservationId, default);

            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var scope = _provider.CreateScope();
            var gate = new GateReplacementStore(scope.ServiceProvider.GetRequiredService<ICheckoutReplacementStore>(), reached, proceed);
            var svc = NewCartServiceWithReplacementStore(gate);

            var task = Task.Run(() => svc.PrepareAsync(
                _buyer.Id.Value, targetCart.Id, [new CartItemInput("reopen-target")], "OFF",
                replaceTarget: null, default, expectedReservationId: targetCart.ReservationId));
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var blockingCart = await PersistUnsyncedClosedCartAsync(expired: true);
            proceed.SetResult();

            var result = await task;
            result.IsFailure.Should().BeTrue();
            result.ErrorCode.Should().Be(CartErrorCodes.Unavailable, result.ErrorMessage);
            (await Store.FindAsync(targetCart.Id, _buyer.Id.Value, default))!.ReservationId.Should().Be(targetCart.ReservationId);

            await Store.RecordSynchronizationAsync(blockingCart.Id, _buyer.Id.Value, true, null, blockingCart.ReservationId, default);
            var retry = await NewCartService().PrepareAsync(
                _buyer.Id.Value, targetCart.Id, [new CartItemInput("reopen-target")], "OFF",
                replaceTarget: null, default, expectedReservationId: targetCart.ReservationId);
            retry.IsSuccess.Should().BeTrue();
            await Store.FailAsync(targetCart.Id, _buyer.Id.Value, false, retry.Value.ReservationId, default);
            await Store.RecordSynchronizationAsync(targetCart.Id, _buyer.Id.Value, true, null, retry.Value.ReservationId, default);
        }

        // ۳) CheckoutBatchStore.CreateAsync
        {
            var remote = new Mock<IBatchReservations>();
            remote.Setup(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((CheckoutBatch b, CancellationToken _) => BuildReserved(b));

            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var scope = _provider.CreateScope();
            var gate = new GateReplacementStore(scope.ServiceProvider.GetRequiredService<ICheckoutReplacementStore>(), reached, proceed);
            var handler = NewBatchHandlerWithReplacementStore(gate, remote.Object);
            var batchId = Guid.NewGuid();

            var task = Task.Run(() => handler.Handle(new BatchRequest(
                BatchAction.Checkout, batchId, Items: BatchSelectionItems(), Coupon: "OFF"), default));
            await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var blockingCart = await PersistUnsyncedClosedCartAsync();
            proceed.SetResult();

            var result = await task;
            result.Status.Should().Be(503);
            result.Error!.Code.Should().Be(CartErrorCodes.BatchUnavailable);
            remote.Verify(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()), Times.Never);

            await Store.RecordSynchronizationAsync(blockingCart.Id, _buyer.Id.Value, true, null, blockingCart.ReservationId, default);
            var retry = await NewBatchHandler(remote.Object).Handle(new BatchRequest(
                BatchAction.Checkout, batchId, Items: BatchSelectionItems(), Coupon: "OFF"), default);
            retry.Status.Should().Be(201);
        }
    }

    [CartPostgresFact]
    public async Task H03_Paid_AdminOrder_BatchChild_AndDifferentScope_DoNotBlock()
    {
        await PersistUnsyncedClosedCartAsync(paid: true);
        await PersistUnsyncedClosedCartAsync(adminUserId: Guid.NewGuid());
        await PersistUnsyncedClosedCartAsync(scopeId: FinancialScope.BuyMoney);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var batch = await PersistReadyBatchAsync(db);
            batch.BeginFinalizing(batch.QuoteVersion!.Value);
            var childCarts = batch.MarkPaid(batch.QuoteVersion.Value);
            db.AddRange(childCarts);
            await db.SaveChangesAsync();
        }

        // CartStore.CreateAsync برای سبد عادی آزاد است
        var newCart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [new CartItemInput("free-course")], null, FinancialScope.TarheElahi);
        var createCart = await Store.CreateAsync(newCart, default);
        createCart.IsSuccess.Should().BeTrue();
        await Store.FailAsync(newCart.Id, _buyer.Id.Value, false, newCart.ReservationId, default);
        await Store.RecordSynchronizationAsync(newCart.Id, _buyer.Id.Value, true, null, newCart.ReservationId, default);

        // CartStore.ReopenAsync آزاد است
        var reopen = await Store.ReopenAsync(newCart.Id, _buyer.Id.Value, newCart.ReservationId, default);
        reopen.IsSuccess.Should().BeTrue();
        await Store.FailAsync(newCart.Id, _buyer.Id.Value, false, reopen.Value.ReservationId, default);
        await Store.RecordSynchronizationAsync(newCart.Id, _buyer.Id.Value, true, null, reopen.Value.ReservationId, default);

        // CheckoutBatchStore.CreateAsync در TarheElahi با وجود Paid، ادمین، فرزند Batch و سبد آزادنشدهٔ Scope دیگر آزاد است
        using (var scope = _provider.CreateScope())
        {
            var batches = scope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
            var tarheBatch = CheckoutBatch.Create(
                Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, FinancialScope.TarheElahi,
                CheckoutBatchTests.Selection(), null);
            var createBatch = await batches.CreateAsync(tarheBatch, default);
            createBatch.IsSuccess.Should().BeTrue();
        }
    }
}
