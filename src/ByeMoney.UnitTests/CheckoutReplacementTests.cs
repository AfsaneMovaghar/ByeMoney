using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Commands.PrepareCart;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using static ByeMoney.UnitTests.CheckoutBatchTests;

namespace ByeMoney.UnitTests;

public sealed class CheckoutReplacementTests
{
    [Fact]
    public void ReplaceTargetValidation_EnforcesTypeIdAndVersionRules()
    {
        var reservationId = Guid.NewGuid();
        CheckoutReplaceTarget.IsValid(null).Should().BeTrue();
        CheckoutReplaceTarget.IsValid(new("cart", Guid.NewGuid(), ExpectedReservationId: reservationId)).Should().BeTrue();
        CheckoutReplaceTarget.IsValid(new("cart", Guid.NewGuid(), ExpectedStatus: "Ready", ExpectedReservationId: reservationId)).Should().BeTrue();
        CheckoutReplaceTarget.IsValid(new("cart", Guid.NewGuid())).Should().BeFalse();
        CheckoutReplaceTarget.IsValid(new("cart", Guid.NewGuid(), ExpectedReservationId: Guid.Empty)).Should().BeFalse();
        CheckoutReplaceTarget.IsValid(new("cart", Guid.NewGuid(), QuoteVersion: Guid.NewGuid(), ExpectedReservationId: reservationId)).Should().BeFalse();
        CheckoutReplaceTarget.IsValid(new("cart", Guid.Empty, ExpectedReservationId: reservationId)).Should().BeFalse();
        CheckoutReplaceTarget.IsValid(new("cart", Guid.NewGuid(), ExpectedStatus: "Paid", ExpectedReservationId: reservationId)).Should().BeFalse();
        CheckoutReplaceTarget.IsValid(new("batch", Guid.NewGuid(), QuoteVersion: null, ExpectedStatus: "Preparing")).Should().BeTrue();
        CheckoutReplaceTarget.IsValid(new("batch", Guid.NewGuid(), QuoteVersion: Guid.NewGuid(), ExpectedStatus: "AwaitingTopUp")).Should().BeTrue();
        CheckoutReplaceTarget.IsValid(new("batch", Guid.NewGuid(), QuoteVersion: Guid.NewGuid(), ExpectedReservationId: reservationId)).Should().BeFalse();
        CheckoutReplaceTarget.IsValid(new("batch", Guid.NewGuid(), ExpectedStatus: "Finalizing")).Should().BeFalse();
        CheckoutReplaceTarget.IsValid(new("order", Guid.NewGuid())).Should().BeFalse();
    }

    [Fact]
    public void CloseOutcomeForTopUp_PreservesFinancialStatusAndReason()
    {
        var buyerId = new UserId(Guid.NewGuid());

        var pending = TopUpRequest.CreateGateway(buyerId, 50, 1000, FinancialScope.TarheElahi);
        BatchSettlement.CloseOutcomeForTopUp(pending).Should().Be((CheckoutBatchStatus.Failed, CartErrorCodes.BatchReplaced));

        var unknown = TopUpRequest.CreateGateway(buyerId, 50, 1000, FinancialScope.TarheElahi);
        unknown.RecordGatewayResult("evt-u", "SEP", GatewayResultKinds.Unknown, "tx-u", "rrn-u", "-2", 50000, 50000, DateTime.UtcNow);
        BatchSettlement.CloseOutcomeForTopUp(unknown).Should().Be((CheckoutBatchStatus.Review, "TOPUP_REVIEW"));

        var rejected = TopUpRequest.CreateGateway(buyerId, 50, 1000, FinancialScope.TarheElahi);
        rejected.Reject("cancelled by bank");
        BatchSettlement.CloseOutcomeForTopUp(rejected).Should().Be((CheckoutBatchStatus.Failed, "TOPUP_REJECTED"));

        var bankConflict = TopUpRequest.CreateGateway(buyerId, 50, 1000, FinancialScope.TarheElahi);
        bankConflict.Reject("cancelled by bank");
        bankConflict.RecordGatewayResult("evt-bc", "SEP", GatewayResultKinds.Verified, "tx-bc", "rrn-bc", "0", 50000, 50000, DateTime.UtcNow);
        BatchSettlement.CloseOutcomeForTopUp(bankConflict).Should().Be((CheckoutBatchStatus.Review, "TOPUP_REVIEW"));

        var unresolved = TopUpRequest.CreateGateway(buyerId, 50, 1000, FinancialScope.TarheElahi);
        unresolved.OpenFinancialReview("case-unres", FinancialReviewReasonCodes.NoCallback);
        var unresEvidence = new FinancialReviewEvidence(
            OperationId: Guid.NewGuid(), ExpectedRevision: 1, CheckedReportDate: DateOnly.FromDateTime(DateTime.UtcNow),
            MatchingDepositFound: false, Note: "not found", DepositReference: null, DepositDate: null,
            DepositAmountRial: null, ManualRefundReference: null);
        unresolved.ResolveManualReview("case-unres", FinancialReviewOutcomeCodes.NoMatchingDeposit, null, unresEvidence, Guid.NewGuid(), "Admin").IsSuccess.Should().BeTrue();
        BatchSettlement.CloseOutcomeForTopUp(unresolved).Should().Be((CheckoutBatchStatus.Review, "TOPUP_REVIEW"));

        var refunded = TopUpRequest.CreateGateway(buyerId, 50, 1000, FinancialScope.TarheElahi);
        refunded.OpenFinancialReview("case-ref", FinancialReviewReasonCodes.NoCallback);
        var refEvidence = new FinancialReviewEvidence(
            OperationId: Guid.NewGuid(), ExpectedRevision: 1, CheckedReportDate: DateOnly.FromDateTime(DateTime.UtcNow),
            MatchingDepositFound: null, Note: "refunded", DepositReference: null, DepositDate: null,
            DepositAmountRial: null, ManualRefundReference: "ref-1");
        refunded.ResolveManualReview("case-ref", FinancialReviewOutcomeCodes.ManualRefund, null, refEvidence, Guid.NewGuid(), "Admin").IsSuccess.Should().BeTrue();
        BatchSettlement.CloseOutcomeForTopUp(refunded).Should().Be((CheckoutBatchStatus.Failed, "TOPUP_REFUNDED"));

        var exceptional = TopUpRequest.CreateGateway(buyerId, 50, 1000, FinancialScope.TarheElahi);
        exceptional.Reject("cancelled");
        exceptional.RecordGatewayResult("evt-ex", "SEP", GatewayResultKinds.Verified, "tx-ex", "rrn-ex", "0", 50000, 50000, DateTime.UtcNow);
        var exEvidence = new FinancialReviewEvidence(
            OperationId: Guid.NewGuid(), ExpectedRevision: 1, CheckedReportDate: DateOnly.FromDateTime(DateTime.UtcNow),
            MatchingDepositFound: true, Note: "exceptional", DepositReference: "dep-ex",
            DepositDate: DateOnly.FromDateTime(DateTime.UtcNow), DepositAmountRial: 50000, ManualRefundReference: null);
        exceptional.ResolveManualReview(exceptional.ReviewCaseId!, FinancialReviewOutcomeCodes.ConfirmedExceptional, "dep-ex", exEvidence, Guid.NewGuid(), "Admin").IsSuccess.Should().BeTrue();
        BatchSettlement.CloseOutcomeForTopUp(exceptional).Should().Be((CheckoutBatchStatus.Failed, "TOPUP_EXCEPTIONAL"));
    }

    [Fact]
    public async Task Validators_AcceptValidReplaceTargetAndRejectInvalid()
    {
        var batchValidator = new BatchValidator();
        var cartValidator = new PrepareCartValidator();
        var items = new[] { new BatchItem("course", "c1", 1) };

        (await batchValidator.ValidateAsync(new BatchRequest(
            BatchAction.Preview, Items: items, ReplaceTarget: new("cart", Guid.NewGuid(), ExpectedReservationId: Guid.NewGuid())))).IsValid.Should().BeFalse();

        (await batchValidator.ValidateAsync(new BatchRequest(
            BatchAction.Checkout, Id: Guid.NewGuid(), Items: items, ReplaceTarget: new("cart", Guid.NewGuid(), QuoteVersion: Guid.NewGuid(), ExpectedReservationId: Guid.NewGuid())))).IsValid.Should().BeFalse();

        (await batchValidator.ValidateAsync(new BatchRequest(
            BatchAction.Checkout, Id: Guid.NewGuid(), Items: items, ReplaceTarget: new("cart", Guid.NewGuid())))).IsValid.Should().BeFalse();

        (await batchValidator.ValidateAsync(new BatchRequest(
            BatchAction.Checkout, Id: Guid.NewGuid(), Items: items, ReplaceTarget: new("cart", Guid.NewGuid(), ExpectedReservationId: Guid.NewGuid())))).IsValid.Should().BeTrue();

        (await batchValidator.ValidateAsync(new BatchRequest(
            BatchAction.Checkout, Id: Guid.NewGuid(), Items: items, ReplaceTarget: new("batch", Guid.NewGuid(), QuoteVersion: Guid.NewGuid())))).IsValid.Should().BeTrue();

        (await batchValidator.ValidateAsync(new BatchRequest(
            BatchAction.Checkout, Id: Guid.NewGuid(), Items: items, ReplaceTarget: new("batch", Guid.NewGuid(), QuoteVersion: Guid.NewGuid(), ExpectedReservationId: Guid.NewGuid())))).IsValid.Should().BeFalse();

        (await cartValidator.ValidateAsync(new PrepareCartCommand(
            Guid.NewGuid(), [new("c1")], null, new("batch", Guid.NewGuid(), QuoteVersion: Guid.NewGuid())))).IsValid.Should().BeTrue();

        (await cartValidator.ValidateAsync(new PrepareCartCommand(
            Guid.NewGuid(), [new("c1")], null, new("cart", Guid.NewGuid())))).IsValid.Should().BeFalse();

        (await cartValidator.ValidateAsync(new PrepareCartCommand(
            Guid.NewGuid(), [new("c1")], null, new("cart", Guid.NewGuid(), ExpectedReservationId: Guid.NewGuid())))).IsValid.Should().BeTrue();

        (await cartValidator.ValidateAsync(new PrepareCartCommand(
            Guid.NewGuid(), [new("c1")], null, ExpectedReservationId: Guid.Empty))).IsValid.Should().BeFalse();

        (await cartValidator.ValidateAsync(new PrepareCartCommand(
            Guid.NewGuid(), [new("c1")], null, ExpectedReservationId: Guid.NewGuid()))).IsValid.Should().BeTrue();

        (await cartValidator.ValidateAsync(new PrepareCartCommand(
            Guid.NewGuid(), [new("c1")], null, new("invalid", Guid.NewGuid())))).IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task Coordinator_TransientAndPermanentBatchReleaseFailuresBlockNewReserve()
    {
        var buyerId = Guid.NewGuid();
        var batch = NewBatch();
        batch.Close(CheckoutBatchStatus.Failed, CartErrorCodes.BatchReplaced);

        var replacementStore = new Mock<ICheckoutReplacementStore>();
        replacementStore.Setup(x => x.DecideAsync(buyerId, FinancialScope.TarheElahi, "batch", It.IsAny<Guid>(), It.IsAny<CheckoutReplaceTarget?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutReplacementState(null, BatchToRelease: batch));

        var batchTx = new Mock<IBatchTransaction>();
        batchTx.Setup(x => x.Run(batch, It.IsAny<Action<CheckoutBatch>>(), It.IsAny<CancellationToken>()))
            .Callback<CheckoutBatch, Action<CheckoutBatch>, CancellationToken>((current, change, _) => change(current))
            .Returns(Task.CompletedTask);

        var remote = new Mock<IBatchReservations>();
        remote.Setup(x => x.Transition(batch, "release", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("temporary timeout"));

        var coordinator = new CheckoutReplacementCoordinator(
            replacementStore.Object,
            Mock.Of<ICartStore>(),
            Mock.Of<ICartPricingClient>(),
            remote.Object,
            batchTx.Object,
            NullLogger<CheckoutReplacementCoordinator>.Instance);

        var transient = await coordinator.EnsureCanStartAsync(buyerId, FinancialScope.TarheElahi, "batch", Guid.NewGuid(), null, default);
        transient.IsFailure.Should().BeTrue();
        transient.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        batch.SyncStatus.Should().Be(CheckoutBatchSyncStatus.ReleasePending);
        batch.NextAttemptAtUtc.Should().NotBeNull();

        remote.Setup(x => x.Transition(batch, "release", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ReservationException(new("BATCH_CONFLICT", "already committed", batch.Id, [])));

        var permanent = await coordinator.EnsureCanStartAsync(buyerId, FinancialScope.TarheElahi, "batch", Guid.NewGuid(), null, default);
        permanent.IsFailure.Should().BeTrue();
        permanent.ErrorCode.Should().Be(CartErrorCodes.BatchConflict);
        permanent.Should().BeOfType<CheckoutBlockingFailure>().Which.BlockingBatchId.Should().Be(batch.Id);
        batch.SyncStatus.Should().Be(CheckoutBatchSyncStatus.ManualReview);
    }

    [Fact]
    public async Task BatchHandler_MapsUnavailableTo503AndProtectsAwaitingTopUpAndFinalizingCancel()
    {
        var buyer = User.CreateInitial("handler-buyer");
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(x => x.UserId).Returns(buyer.Id.Value);
        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetByIdAsync(buyer.Id, It.IsAny<CancellationToken>())).ReturnsAsync(buyer);

        var batch = CheckoutBatch.Create(Guid.NewGuid(), buyer.Id.Value, buyer.ExternalUserId, FinancialScope.TarheElahi, Selection(), null);
        var version = SetQuote(batch);
        batch.BeginFinalizing(version);
        var batchStore = new Mock<ICheckoutBatchStore>();
        batchStore.Setup(x => x.FindAsync(batch.Id, buyer.Id.Value, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutBatchRead(batch, null, []));

        var replacementStore = new Mock<ICheckoutReplacementStore>();
        replacementStore.Setup(x => x.DecideAsync(buyer.Id.Value, FinancialScope.TarheElahi, "batch", It.IsAny<Guid>(), It.IsAny<CheckoutReplaceTarget?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutReplacementState(Result.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable)));

        var coordinator = new CheckoutReplacementCoordinator(
            replacementStore.Object,
            Mock.Of<ICartStore>(),
            Mock.Of<ICartPricingClient>(),
            Mock.Of<IBatchReservations>(),
            Mock.Of<IBatchTransaction>(),
            NullLogger<CheckoutReplacementCoordinator>.Instance);

        var processor = new BatchProcessor(batchStore.Object, Mock.Of<IBatchTransaction>(), Mock.Of<IBatchReservations>(), NullLogger<BatchProcessor>.Instance);
        var handler = new BatchHandler(current.Object, users.Object, batchStore.Object, Mock.Of<IBatchReservations>(), processor, coordinator, NullLogger<BatchHandler>.Instance);

        var unavailable = await handler.Handle(new BatchRequest(
            BatchAction.Checkout, Id: Guid.NewGuid(), Items: [new("product", "p1", 1), new("product", "p2", 1)]), default);
        unavailable.Status.Should().Be(503);
        unavailable.Error!.Code.Should().Be(CartErrorCodes.BatchUnavailable);

        var cancelFinalizing = await handler.Handle(new BatchRequest(BatchAction.Cancel, Id: batch.Id), default);
        cancelFinalizing.Status.Should().Be(409);
        cancelFinalizing.Error!.Code.Should().Be(CartErrorCodes.BatchConflict);
    }

    [Fact]
    public async Task BatchHandler_MapsCreateAsyncUnavailableTo503InsteadOf409()
    {
        var buyer = User.CreateInitial("handler-create-unavailable");
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(x => x.UserId).Returns(buyer.Id.Value);
        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetByIdAsync(buyer.Id, It.IsAny<CancellationToken>())).ReturnsAsync(buyer);

        var batchStore = new Mock<ICheckoutBatchStore>();
        batchStore.Setup(x => x.CreateAsync(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CheckoutBatch>.Failure(CartErrors.Unavailable, CartErrorCodes.BatchUnavailable));

        var replacementStore = new Mock<ICheckoutReplacementStore>();
        replacementStore.Setup(x => x.DecideAsync(buyer.Id.Value, FinancialScope.TarheElahi, "batch", It.IsAny<Guid>(), It.IsAny<CheckoutReplaceTarget?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new CheckoutReplacementState(Failure: null));

        var coordinator = new CheckoutReplacementCoordinator(
            replacementStore.Object,
            Mock.Of<ICartStore>(),
            Mock.Of<ICartPricingClient>(),
            Mock.Of<IBatchReservations>(),
            Mock.Of<IBatchTransaction>(),
            NullLogger<CheckoutReplacementCoordinator>.Instance);

        var remote = new Mock<IBatchReservations>();
        var processor = new BatchProcessor(batchStore.Object, Mock.Of<IBatchTransaction>(), remote.Object, NullLogger<BatchProcessor>.Instance);
        var handler = new BatchHandler(current.Object, users.Object, batchStore.Object, remote.Object, processor, coordinator, NullLogger<BatchHandler>.Instance);

        var result = await handler.Handle(new BatchRequest(
            BatchAction.Checkout, Id: Guid.NewGuid(), Items: [new("product", "p1", 1), new("product", "p2", 1)]), default);

        result.Status.Should().Be(503);
        result.Error!.Code.Should().Be(CartErrorCodes.BatchUnavailable);
        remote.Verify(x => x.Prepare(It.IsAny<CheckoutBatch>(), It.IsAny<CancellationToken>()), Times.Never);
    }
}
