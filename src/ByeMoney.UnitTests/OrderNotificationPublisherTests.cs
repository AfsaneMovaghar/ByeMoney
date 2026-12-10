using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Application.Modules.Purchases.Commands.UpdatePhysicalDeliveryStatus;
using ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;
using ByeMoney.Application.Modules.Purchases.Notifications.Interfaces;
using ByeMoney.Application.Modules.Purchases.Notifications.Services;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces;
using ByeMoney.Application.Modules.TarhElahiIntegration.DTOs;
using ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Modules.Wallet.Services;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class OrderNotificationPublisherTests
{
    [Fact]
    public async Task NotifyOrderShippedAsync_SendsExpectedPayload_ForTarheElahiUser()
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
        sent.RawId.Should().Be($"cart:{cartId:D}");
        sent.Link.Should().Be($"/profile/orders/cart:{cartId:D}");
        sent.EventKey.Should().Be($"cart:{cartId:D}:shipped:9876543210");
        sent.Message.Should().Contain("9876543210");
    }

    [Fact]
    public async Task NotifyOrderDeliveredAsync_SkipsNonTarheElahiScope_AndSwallowsClientExceptions()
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
    }

    [Fact]
    public async Task UpdatePhysicalDeliveryStatusHandler_NotifiesShippedAndDelivered_AfterCommit()
    {
        var cartId = Guid.NewGuid();
        var buyerId = new UserId(Guid.NewGuid());
        var purchase = PhysicalProductPurchase.Create(
            new PhysicalProductPurchaseId(Guid.NewGuid()),
            cartId,
            buyerId,
            "prod-doc-1",
            "کتاب تست",
            1,
            100m,
            100m,
            FinancialScope.TarheElahi);

        var owner = new PhysicalPurchaseOwner(buyerId.Value, cartId);

        var repo = new Mock<IRepository<PhysicalProductPurchase, PhysicalProductPurchaseId>>();
        repo.Setup(x => x.GetByIdAsync(purchase.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(purchase);

        var store = new Mock<IPhysicalDeliveryStore>();
        store.Setup(x => x.FindOwnerAsync(purchase.Id.Value, It.IsAny<CancellationToken>()))
            .ReturnsAsync(owner);
        store.Setup(x => x.ExecuteLockedAsync(
                buyerId.Value,
                cartId,
                It.IsAny<Func<Task<PhysicalDeliveryStatusResponse>>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Guid, Guid, Func<Task<PhysicalDeliveryStatusResponse>>, CancellationToken>(
                (_, _, action, _) => action());

        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var notifier = new Mock<IOrderNotificationPublisher>();
        var handler = new UpdatePhysicalDeliveryStatusCommandHandler(
            repo.Object, store.Object, unitOfWork.Object, notifier.Object);

        await handler.Handle(
            new UpdatePhysicalDeliveryStatusCommand(
                purchase.Id.Value, nameof(PhysicalDeliveryStatus.Shipped), "1234567890", "postex"),
            CancellationToken.None);

        notifier.Verify(x => x.NotifyOrderShippedAsync(
            buyerId.Value, FinancialScope.TarheElahi, cartId, "1234567890", It.IsAny<CancellationToken>()), Times.Once);

        await handler.Handle(
            new UpdatePhysicalDeliveryStatusCommand(
                purchase.Id.Value, nameof(PhysicalDeliveryStatus.Delivered)),
            CancellationToken.None);

        notifier.Verify(x => x.NotifyOrderDeliveredAsync(
            buyerId.Value, FinancialScope.TarheElahi, cartId, It.IsAny<CancellationToken>()), Times.Once);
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
}
