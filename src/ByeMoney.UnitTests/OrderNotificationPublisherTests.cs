using System.Net;
using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Application.Modules.Purchases.Commands.ResolveCarrierReturn;
using ByeMoney.Application.Modules.Purchases.Commands.UpdatePhysicalDeliveryStatus;
using ByeMoney.Application.Modules.Purchases.Delivery.DTOs;
using ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;
using ByeMoney.Application.Modules.Purchases.Delivery.Services;
using ByeMoney.Application.Modules.Purchases.Notifications.Interfaces;
using ByeMoney.Application.Modules.Purchases.Notifications.Services;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces;
using ByeMoney.Application.Modules.TarhElahiIntegration.DTOs;
using ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;
using ByeMoney.Application.Modules.Wallet.Commands.RecordGatewayResult;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Clients;
using ByeMoney.Infrastructure.Modules.Wallet.Services;
using FluentAssertions;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class OrderNotificationPublisherTests
{
    [Fact]
    public async Task NotifyOrderShippedAsync_SendsExpectedPayload_UsingResources()
    {
        var user = User.CreateFromStrapi("strapi-user-42", confirmed: true, blocked: false);
        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.GetByIdAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        TarhElahiUserNotificationDto? sent = null;
        var client = new Mock<ITarhElahiNotificationClient>();
        client.Setup(x => x.SendNotificationAsync(It.IsAny<TarhElahiUserNotificationDto>(), It.IsAny<CancellationToken>()))
            .Callback<TarhElahiUserNotificationDto, CancellationToken>((dto, _) => sent = dto)
            .ReturnsAsync(true);

        var publisher = new OrderNotificationPublisher(
            userRepo.Object,
            client.Object,
            NullLogger<OrderNotificationPublisher>.Instance);

        var cartId = Guid.Parse("11111111-1111-1111-1111-111111111111");
        await publisher.NotifyOrderShippedAsync(
            user.Id.Value, FinancialScope.TarheElahi, cartId, "9876543210");

        sent.Should().NotBeNull();
        sent!.ExternalUserId.Should().Be("strapi-user-42");
        sent.Type.Should().Be("shipped");
        sent.Title.Should().NotBeNullOrWhiteSpace();
        sent.RawId.Should().Be($"cart:{cartId:D}");
        sent.Link.Should().Be($"/profile/orders/cart:{cartId:D}");
        sent.EventKey.Should().Be($"cart:{cartId:D}:shipped:9876543210");
        sent.Message.Should().Contain("9876543210");
    }

    [Fact]
    public async Task NotifyOrderPaymentFailedAsync_UsesCartLinkWithCartId_AndOrderLinkWithoutCartId()
    {
        var user = User.CreateFromStrapi("strapi-user-77", confirmed: true, blocked: false);
        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.GetByIdAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var sentPayloads = new List<TarhElahiUserNotificationDto>();
        var client = new Mock<ITarhElahiNotificationClient>();
        client.Setup(x => x.SendNotificationAsync(It.IsAny<TarhElahiUserNotificationDto>(), It.IsAny<CancellationToken>()))
            .Callback<TarhElahiUserNotificationDto, CancellationToken>((dto, _) => sentPayloads.Add(dto))
            .ReturnsAsync(true);

        var publisher = new OrderNotificationPublisher(
            userRepo.Object,
            client.Object,
            NullLogger<OrderNotificationPublisher>.Instance);

        var cartId = Guid.NewGuid();
        var topUpId = Guid.NewGuid();

        await publisher.NotifyOrderPaymentFailedAsync(user.Id.Value, FinancialScope.TarheElahi, cartId, topUpId, reversed: false);
        await publisher.NotifyOrderPaymentFailedAsync(user.Id.Value, FinancialScope.TarheElahi, null, topUpId, reversed: true);

        sentPayloads.Should().HaveCount(2);
        sentPayloads[0].Link.Should().Be("/cart");
        sentPayloads[1].Link.Should().Be($"/profile/orders/topup:{topUpId:D}");
        sentPayloads[1].Hint.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task NotifyPhysicalCancelledAsync_DistinguishesPartialAdminCancellation_WithItemAndQuantity()
    {
        var user = User.CreateFromStrapi("strapi-user-88", confirmed: true, blocked: false);
        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.GetByIdAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var sentPayloads = new List<TarhElahiUserNotificationDto>();
        var client = new Mock<ITarhElahiNotificationClient>();
        client.Setup(x => x.SendNotificationAsync(It.IsAny<TarhElahiUserNotificationDto>(), It.IsAny<CancellationToken>()))
            .Callback<TarhElahiUserNotificationDto, CancellationToken>((dto, _) => sentPayloads.Add(dto))
            .ReturnsAsync(true);

        var publisher = new OrderNotificationPublisher(
            userRepo.Object,
            client.Object,
            NullLogger<OrderNotificationPublisher>.Instance);

        var cartId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        await publisher.NotifyPhysicalCancelledAsync(
            user.Id.Value, FinancialScope.TarheElahi, cartId, opId, byAdmin: true, "عدم موجودی",
            isPartial: true, itemTitle: "کتاب اول", cancelledQuantity: 2);

        sentPayloads.Should().ContainSingle();
        sentPayloads[0].Type.Should().Be("canceled");
        sentPayloads[0].Title.Should().Contain("بخشی");
        sentPayloads[0].Message.Should().Contain("کتاب اول");
        sentPayloads[0].Message.Should().Contain("2");
        sentPayloads[0].Message.Should().Contain("عدم موجودی");
    }

    [Fact]
    public async Task NotifyOrderDeliveredAsync_SkipsNonTarheElahiScope_AndSwallowsExceptionsAndCancellation()
    {
        var user = User.CreateFromStrapi("strapi-user-99", confirmed: true, blocked: false);
        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.GetByIdAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var client = new Mock<ITarhElahiNotificationClient>();
        client.Setup(x => x.SendNotificationAsync(It.IsAny<TarhElahiUserNotificationDto>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new HttpRequestException("Network down"));

        var publisher = new OrderNotificationPublisher(
            userRepo.Object,
            client.Object,
            NullLogger<OrderNotificationPublisher>.Instance);

        var cartId = Guid.NewGuid();
        await publisher.NotifyOrderDeliveredAsync(user.Id.Value, "other-scope", cartId);
        client.Verify(
            x => x.SendNotificationAsync(It.IsAny<TarhElahiUserNotificationDto>(), It.IsAny<CancellationToken>()),
            Times.Never);

        var act = () => publisher.NotifyOrderDeliveredAsync(user.Id.Value, FinancialScope.TarheElahi, cartId);
        await act.Should().NotThrowAsync();

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        userRepo.Setup(x => x.GetByIdAsync(user.Id, It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException(cts.Token));
        var cancelAct = () => publisher.NotifyOrderDeliveredAsync(user.Id.Value, FinancialScope.TarheElahi, cartId, cts.Token);
        await cancelAct.Should().NotThrowAsync();
    }

    [Fact]
    public async Task TarhElahiNotificationClient_HandlesSuccessFailureNetworkErrorAndNullBaseAddress()
    {
        var payload = new TarhElahiUserNotificationDto
        {
            ExternalUserId = "u1",
            Type = "shipped",
            Title = "t",
            Message = "m",
            EventKey = "k1",
        };

        var unconfiguredClient = new TarhElahiNotificationClient(
            new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))),
            NullLogger<TarhElahiNotificationClient>.Instance);
        (await unconfiguredClient.SendNotificationAsync(payload)).Should().BeFalse();

        var okClient = new TarhElahiNotificationClient(
            new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)))
            {
                BaseAddress = new Uri("https://strapi.local/")
            },
            NullLogger<TarhElahiNotificationClient>.Instance);
        (await okClient.SendNotificationAsync(payload)).Should().BeTrue();

        var failClient = new TarhElahiNotificationClient(
            new HttpClient(new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)))
            {
                BaseAddress = new Uri("https://strapi.local/")
            },
            NullLogger<TarhElahiNotificationClient>.Instance);
        (await failClient.SendNotificationAsync(payload)).Should().BeFalse();

        var throwsClient = new TarhElahiNotificationClient(
            new HttpClient(new StubHttpHandler(_ => throw new HttpRequestException("boom")))
            {
                BaseAddress = new Uri("https://strapi.local/")
            },
            NullLogger<TarhElahiNotificationClient>.Instance);
        (await throwsClient.SendNotificationAsync(payload)).Should().BeFalse();
    }

    [Fact]
    public async Task UpdatePhysicalDeliveryStatusHandler_MultiItemCart_NotifiesDeliveredOnlyWhenAllActiveItemsDelivered()
    {
        var cartId = Guid.NewGuid();
        var buyerId = new UserId(Guid.NewGuid());
        var item1 = PhysicalProductPurchase.Create(
            new PhysicalProductPurchaseId(Guid.NewGuid()),
            cartId, buyerId, "prod-1", "کتاب ۱", 1, 100m, 100m, FinancialScope.TarheElahi);
        var item2 = PhysicalProductPurchase.Create(
            new PhysicalProductPurchaseId(Guid.NewGuid()),
            cartId, buyerId, "prod-2", "کتاب ۲", 1, 100m, 100m, FinancialScope.TarheElahi);

        item1.MarkShipped("1111111111", "postex", "parcel-1");
        item2.MarkShipped("2222222222", "postex", "parcel-2");
        var oldShippedAt = DateTime.UtcNow.AddDays(-20);
        typeof(PhysicalProductPurchase).GetProperty(nameof(PhysicalProductPurchase.ShippedAtUtc))!.SetValue(item1, oldShippedAt);
        typeof(PhysicalProductPurchase).GetProperty(nameof(PhysicalProductPurchase.ShippedAtUtc))!.SetValue(item2, oldShippedAt);

        var owner = new PhysicalPurchaseOwner(buyerId.Value, cartId);

        var repo = new Mock<IRepository<PhysicalProductPurchase, PhysicalProductPurchaseId>>();
        repo.Setup(x => x.GetByIdAsync(item1.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item1);
        repo.Setup(x => x.GetByIdAsync(item2.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item2);

        var store = new Mock<IPhysicalDeliveryStore>();
        store.Setup(x => x.FindOwnerAsync(item1.Id.Value, It.IsAny<CancellationToken>())).ReturnsAsync(owner);
        store.Setup(x => x.FindOwnerAsync(item2.Id.Value, It.IsAny<CancellationToken>())).ReturnsAsync(owner);
        store.Setup(x => x.GetPurchasesAsync(cartId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([item1, item2]);
        store.Setup(x => x.ExecuteLockedAsync(
                buyerId.Value, cartId,
                It.IsAny<Func<Task<PhysicalDeliveryStatusResponse>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Guid, Guid, Func<Task<PhysicalDeliveryStatusResponse>>, CancellationToken>(
                (_, _, action, _) => action());

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var notifier = new Mock<IOrderNotificationPublisher>();
        var handler = new UpdatePhysicalDeliveryStatusCommandHandler(
            repo.Object, store.Object, unitOfWork.Object, notifier.Object);

        // Item 1 delivered while item 2 is still Shipped -> must NOT notify cart delivered
        await handler.Handle(
            new UpdatePhysicalDeliveryStatusCommand(item1.Id.Value, nameof(PhysicalDeliveryStatus.Delivered)),
            CancellationToken.None);
        notifier.Verify(x => x.NotifyOrderDeliveredAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        // Item 2 delivered -> all active items delivered -> notify once
        await handler.Handle(
            new UpdatePhysicalDeliveryStatusCommand(item2.Id.Value, nameof(PhysicalDeliveryStatus.Delivered)),
            CancellationToken.None);
        notifier.Verify(x => x.NotifyOrderDeliveredAsync(
            buyerId.Value, FinancialScope.TarheElahi, cartId, It.IsAny<CancellationToken>()), Times.Once);

        // Replay item 2 delivered -> must NOT notify again
        await handler.Handle(
            new UpdatePhysicalDeliveryStatusCommand(item2.Id.Value, nameof(PhysicalDeliveryStatus.Delivered)),
            CancellationToken.None);
        notifier.Verify(x => x.NotifyOrderDeliveredAsync(
            buyerId.Value, FinancialScope.TarheElahi, cartId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PhysicalDeliverySyncService_ConfirmExpiredAsync_NotifiesOncePerCartOnlyWhenAllActiveDelivered()
    {
        var cartId = Guid.NewGuid();
        var buyerId = new UserId(Guid.NewGuid());
        var item1 = PhysicalProductPurchase.Create(
            new PhysicalProductPurchaseId(Guid.NewGuid()),
            cartId, buyerId, "prod-1", "کتاب ۱", 1, 100m, 100m, FinancialScope.TarheElahi);
        var item2 = PhysicalProductPurchase.Create(
            new PhysicalProductPurchaseId(Guid.NewGuid()),
            cartId, buyerId, "prod-2", "کتاب ۲", 1, 100m, 100m, FinancialScope.TarheElahi);
        item1.MarkShipped("1111111111", "postex", "parcel-1");
        item2.MarkShipped("2222222222", "postex", "parcel-2");
        var oldShippedAt = DateTime.UtcNow.AddDays(-20);
        typeof(PhysicalProductPurchase).GetProperty(nameof(PhysicalProductPurchase.ShippedAtUtc))!.SetValue(item1, oldShippedAt);
        typeof(PhysicalProductPurchase).GetProperty(nameof(PhysicalProductPurchase.ShippedAtUtc))!.SetValue(item2, oldShippedAt);

        var repo = new Mock<IRepository<PhysicalProductPurchase, PhysicalProductPurchaseId>>();
        repo.Setup(x => x.GetByIdAsync(item1.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item1);
        repo.Setup(x => x.GetByIdAsync(item2.Id, It.IsAny<CancellationToken>())).ReturnsAsync(item2);

        var store = new Mock<IPhysicalDeliveryStore>();
        store.Setup(x => x.GetShippedAsync(
                It.IsAny<DateTime>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<int>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync([
                new PhysicalDeliveryCandidate(item1.Id.Value, buyerId.Value, cartId, "1111111111", "postex", "parcel-1", oldShippedAt),
                new PhysicalDeliveryCandidate(item2.Id.Value, buyerId.Value, cartId, "2222222222", "postex", "parcel-2", oldShippedAt),
            ]);
        store.Setup(x => x.GetPurchasesAsync(cartId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([item1, item2]);
        store.Setup(x => x.ExecuteLockedAsync(
                buyerId.Value, cartId, It.IsAny<Func<Task<(int, string)>>>(), It.IsAny<CancellationToken>()))
            .Returns<Guid, Guid, Func<Task<(int, string)>>, CancellationToken>((_, _, action, _) => action());

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var notifier = new Mock<IOrderNotificationPublisher>();

        var syncService = new PhysicalDeliverySyncService(
            store.Object,
            repo.Object,
            unitOfWork.Object,
            [],
            new PhysicalDeliverySettings { AutoConfirmAfterDays = 7 },
            NullLogger<PhysicalDeliverySyncService>.Instance,
            notifier.Object);

        var count = await syncService.ConfirmExpiredAsync(CancellationToken.None);
        count.Should().Be(2);
        notifier.Verify(x => x.NotifyOrderDeliveredAsync(
            buyerId.Value, FinancialScope.TarheElahi, cartId, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ResolveCarrierReturnHandler_NotifiesOnceOnFirstResolve_AndSkipsOnReplay()
    {
        var cartId = Guid.NewGuid();
        var buyerId = new UserId(Guid.NewGuid());
        var adminId = Guid.NewGuid();
        var purchase = PhysicalProductPurchase.Create(
            new PhysicalProductPurchaseId(Guid.NewGuid()),
            cartId, buyerId, "prod-1", "کتاب ۱", 1, 100m, 100m, FinancialScope.TarheElahi);
        purchase.MarkShipped("1111111111", "postex", "parcel-1");
        purchase.MarkCarrierReturned(DateTime.UtcNow.AddDays(-1));

        var owner = new PhysicalPurchaseOwner(buyerId.Value, cartId);

        var repo = new Mock<IRepository<PhysicalProductPurchase, PhysicalProductPurchaseId>>();
        repo.Setup(x => x.GetByIdAsync(purchase.Id, It.IsAny<CancellationToken>())).ReturnsAsync(purchase);

        var store = new Mock<IPhysicalDeliveryStore>();
        store.Setup(x => x.FindOwnerAsync(purchase.Id.Value, It.IsAny<CancellationToken>())).ReturnsAsync(owner);
        store.Setup(x => x.ExecuteLockedAsync(
                buyerId.Value, cartId,
                It.IsAny<Func<Task<CarrierReturnResolutionResponse>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Guid, Guid, Func<Task<CarrierReturnResolutionResponse>>, CancellationToken>(
                (_, _, action, _) => action());

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var currentUser = new Mock<ICurrentUserService>();
        currentUser.Setup(x => x.UserId).Returns(adminId);
        var notifier = new Mock<IOrderNotificationPublisher>();

        var handler = new ResolveCarrierReturnCommandHandler(
            repo.Object, store.Object, unitOfWork.Object, currentUser.Object, notifier.Object);

        var cmd = new ResolveCarrierReturnCommand(
            purchase.Id.Value, nameof(CarrierReturnResolution.DeliveryConfirmed), "تحویل تایید شد");

        await handler.Handle(cmd, CancellationToken.None);
        await handler.Handle(cmd, CancellationToken.None);

        notifier.Verify(x => x.NotifyCarrierReturnResolvedAsync(
            buyerId.Value, FinancialScope.TarheElahi, cartId,
            CarrierReturnResolution.DeliveryConfirmed, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task GatewayTopUpService_NotifiesOnOpenReview_RetryOpenInFreshScope_AndUnpaidResult()
    {
        var userId = new UserId(Guid.NewGuid());
        var cartId = Guid.NewGuid();
        var topUp = TopUpRequest.CreateGateway(userId, 50m, 10000m, FinancialScope.TarheElahi);
        topUp.AttachToCart(cartId);

        var repo = new Mock<ITopUpRequestRepository>();
        repo.Setup(x => x.GetByClientReferenceCodeAsync(topUp.ClientReferenceCode, It.IsAny<CancellationToken>()))
            .ReturnsAsync(topUp);

        var freshTopUp = TopUpRequest.CreateGateway(userId, 50m, 10000m, FinancialScope.TarheElahi);
        freshTopUp.AttachToCart(cartId);
        var freshRepo = new Mock<ITopUpRequestRepository>();
        freshRepo.Setup(x => x.GetByClientReferenceCodeAsync(topUp.ClientReferenceCode, It.IsAny<CancellationToken>()))
            .ReturnsAsync(freshTopUp);

        var freshWork = new Mock<IUnitOfWork>();
        freshWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);

        var sp = new Mock<IServiceProvider>();
        sp.Setup(x => x.GetService(typeof(ITopUpRequestRepository))).Returns(freshRepo.Object);
        sp.Setup(x => x.GetService(typeof(IUnitOfWork))).Returns(freshWork.Object);
        var scope = new Mock<IServiceScope>();
        scope.Setup(x => x.ServiceProvider).Returns(sp.Object);
        var scopeFactory = new Mock<IServiceScopeFactory>();
        scopeFactory.Setup(x => x.CreateScope()).Returns(scope.Object);

        var work = new Mock<IUnitOfWork>();
        work.SetupSequence(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DbUpdateConcurrencyException())
            .ReturnsAsync(1);

        var notifier = new Mock<IOrderNotificationPublisher>();
        var service = new GatewayTopUpService(
            repo.Object,
            Mock.Of<ITopUpSettlementService>(),
            Mock.Of<INoorCreditService>(),
            work.Object,
            Mock.Of<IPublisher>(),
            scopeFactory.Object,
            notifier.Object);

        // Concurrency retry path in OpenReviewAsync -> RetryOpenInFreshScopeAsync must notify
        var openRes = await service.OpenReviewAsync(topUp.ClientReferenceCode, "CASE-1", "TIMEOUT");
        openRes.IsSuccess.Should().BeTrue();
        notifier.Verify(x => x.NotifyOrderPaymentUnderReviewAsync(
            userId.Value, FinancialScope.TarheElahi, cartId, freshTopUp.Id.Value, "CASE-1", It.IsAny<CancellationToken>()), Times.Once);

        var unpaidTopUp = TopUpRequest.CreateGateway(userId, 50m, 10000m, FinancialScope.TarheElahi);
        unpaidTopUp.AttachToCart(cartId);
        repo.Setup(x => x.GetByClientReferenceCodeAsync(unpaidTopUp.ClientReferenceCode, It.IsAny<CancellationToken>()))
            .ReturnsAsync(unpaidTopUp);

        // RecordResultAsync Unpaid must notify
        var failRes = await service.RecordResultAsync(new RecordGatewayResultCommand(
            unpaidTopUp.ClientReferenceCode, "SEP", "evt-1", GatewayResultKinds.Unpaid,
            null, null, "-1", null, null, DateTime.UtcNow));
        failRes.IsSuccess.Should().BeTrue(failRes.ErrorMessage);
        notifier.Verify(x => x.NotifyOrderPaymentFailedAsync(
            userId.Value, FinancialScope.TarheElahi, cartId, unpaidTopUp.Id.Value, false, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TopUpRejectionService_NotifiesOnlyOrderLinkedTarheElahiTopUp()
    {
        var userId = new UserId(Guid.NewGuid());
        var cartId = Guid.NewGuid();
        var orderTopUp = TopUpRequest.Create(
            userId, 50m, PaymentMethod.CardToCard, FinancialScope.TarheElahi);
        orderTopUp.AttachToCart(cartId);

        var standaloneTopUp = TopUpRequest.Create(
            userId, 50m, PaymentMethod.CardToCard, FinancialScope.TarheElahi);

        var repo = new Mock<ITopUpRequestRepository>();
        repo.Setup(x => x.GetByIdAsync(orderTopUp.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(orderTopUp);
        repo.Setup(x => x.GetByIdAsync(standaloneTopUp.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(standaloneTopUp);

        var work = new Mock<IUnitOfWork>();
        work.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>())).ReturnsAsync(1);
        var scopeFactory = new Mock<IServiceScopeFactory>();
        var notifier = new Mock<IOrderNotificationPublisher>();

        var service = new TopUpRejectionService(repo.Object, work.Object, scopeFactory.Object, notifier.Object);

        var r1 = await service.RejectAsync(orderTopUp.Id.Value, "فیش ناخوانا");
        r1.IsSuccess.Should().BeTrue();
        notifier.Verify(x => x.NotifyOrderPaymentRejectedAsync(
            userId.Value, FinancialScope.TarheElahi, cartId, orderTopUp.Id.Value, "فیش ناخوانا", It.IsAny<CancellationToken>()), Times.Once);

        var r2 = await service.RejectAsync(standaloneTopUp.Id.Value, "فیش ناخوانا");
        r2.IsSuccess.Should().BeTrue();
        notifier.Verify(x => x.NotifyOrderPaymentRejectedAsync(
            It.IsAny<Guid>(), It.IsAny<string>(), null, standaloneTopUp.Id.Value, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task NotifyGiftNoorGrantedAsync_AndRefundNotifications_AttachSmsMetadata()
    {
        var user = User.CreateFromStrapi("strapi-user-99", confirmed: true, blocked: false);
        var userRepo = new Mock<IUserRepository>();
        userRepo.Setup(x => x.GetByIdAsync(user.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(user);

        var sentPayloads = new List<TarhElahiUserNotificationDto>();
        var client = new Mock<ITarhElahiNotificationClient>();
        client.Setup(x => x.SendNotificationAsync(It.IsAny<TarhElahiUserNotificationDto>(), It.IsAny<CancellationToken>()))
            .Callback<TarhElahiUserNotificationDto, CancellationToken>((dto, _) => sentPayloads.Add(dto))
            .ReturnsAsync(true);

        var publisher = new OrderNotificationPublisher(
            userRepo.Object,
            client.Object,
            NullLogger<OrderNotificationPublisher>.Instance);

        var batchId = Guid.NewGuid();
        var cartId = Guid.NewGuid();
        var opId = Guid.NewGuid();

        await publisher.NotifyGiftNoorGrantedAsync(user.Id.Value, FinancialScope.TarheElahi, batchId, 150m, "هدیه ویژه", user.ExternalUserId);
        await publisher.NotifyPhysicalCancelledAsync(user.Id.Value, FinancialScope.TarheElahi, cartId, opId, byAdmin: true, "لغو", refundAmountNoor: 200m);
        await publisher.NotifyClosedParcelRefundedAsync(user.Id.Value, FinancialScope.TarheElahi, cartId, opId, "بسته بدون تسویه", refundAmountNoor: 300m);

        sentPayloads.Should().HaveCount(3);

        sentPayloads[0].Type.Should().Be("confirmed");
        sentPayloads[0].Link.Should().Be("/profile/wallet");
        sentPayloads[0].Sms.Should().NotBeNull();
        sentPayloads[0].Sms!.Kind.Should().Be("gift");
        sentPayloads[0].Sms!.AmountNoor.Should().Be(150m);

        sentPayloads[1].Sms.Should().NotBeNull();
        sentPayloads[1].Sms!.Kind.Should().Be("refund");
        sentPayloads[1].Sms!.AmountNoor.Should().Be(200m);

        sentPayloads[2].Sms.Should().NotBeNull();
        sentPayloads[2].Sms!.Kind.Should().Be("refund");
        sentPayloads[2].Sms!.AmountNoor.Should().Be(300m);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
