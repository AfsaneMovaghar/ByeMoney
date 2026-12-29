using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Commands.CreatePhysicalShipment;
using ByeMoney.Application.Modules.Purchases.Commands.RecordManualCarrierCost;
using ByeMoney.Application.Modules.Purchases.Commands.RefreshPhysicalShipment;
using ByeMoney.Application.Modules.Purchases.Commands.ResolveCarrierAlert;
using ByeMoney.Application.Modules.Purchases.Commands.ResolveCarrierReturn;
using ByeMoney.Application.Modules.Purchases.Commands.UpdatePhysicalDeliveryStatus;
using ByeMoney.Application.Modules.Purchases.Orders.Constants;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrder;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrderCounts;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrderReceipt;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrders;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminCoursePurchases;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminCoursePurchaseReceipt;
using ByeMoney.Application.Modules.Purchases.Queries.GetOrderSettlementPeriods;
using ByeMoney.Application.Modules.Purchases.Queries.GetOrderSettlementPeriodOrders;
using ByeMoney.Application.Modules.Purchases.Queries.GetOrderSettlementPreview;
using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using FluentAssertions;
using Xunit;

namespace ByeMoney.UnitTests;

public sealed class ShippingRegionOperatorTests
{
    private static readonly Guid RegionAId = Guid.Parse("a1000000-0000-0000-0000-000000000001");
    private static readonly Guid RegionBId = Guid.Parse("a1000000-0000-0000-0000-000000000002");
    private static readonly Guid OperatorUserId = Guid.Parse("b1000000-0000-0000-0000-000000000001");
    private static readonly Guid AdminUserId = Guid.Parse("b1000000-0000-0000-0000-000000000002");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestrictedOperatorCannotImportOriginsOrSettings(bool dryRun)
    {
        var access = new FakeRegionAccess(new ShippingRegionAccessScope(true, new HashSet<Guid>()));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            new ImportShippingOriginsCommandHandler(null!, access)
                .Handle(new ImportShippingOriginsCommand(dryRun, []), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            new ImportShippingOriginSettingsCommandHandler(null!, access)
                .Handle(new ImportShippingOriginSettingsCommand(dryRun, null!), CancellationToken.None));
    }

    [Fact]
    public async Task RestrictedOperatorCannotBypassOrderScopeThroughGlobalReadEndpoints()
    {
        var user = new FakeCurrentUser(OperatorUserId);
        var access = new FakeRegionAccess(new ShippingRegionAccessScope(true, new HashSet<Guid> { RegionAId }));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            new GetAdminCoursePurchasesQueryHandler(null!, user, access)
                .Handle(new GetAdminCoursePurchasesQuery(new PurchaseHistoryFilter()), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            new GetAdminCoursePurchaseReceiptQueryHandler(null!, user, access)
                .Handle(new GetAdminCoursePurchaseReceiptQuery(Guid.NewGuid()), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            new GetOrderSettlementPeriodsQueryHandler(null!, user, access)
                .Handle(new GetOrderSettlementPeriodsQuery(), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            new GetOrderSettlementPeriodOrdersQueryHandler(null!, user, access)
                .Handle(new GetOrderSettlementPeriodOrdersQuery(Guid.NewGuid()), CancellationToken.None));
        await Assert.ThrowsAsync<ForbiddenAccessException>(() =>
            new GetOrderSettlementPreviewQueryHandler(null!, user, access)
                .Handle(new GetOrderSettlementPreviewQuery(), CancellationToken.None));
    }

    private static CartShippingSnapshot BuildSnapshot(Guid? regionId, string? regionCode, string? regionName) =>
        new(
            RegionId: regionId,
            RegionCode: regionCode,
            RegionDisplayName: regionName,
            DestinationCityCode: 74,
            Sender: new ShippingSenderSnapshot(
                "Ali", "Rezaei", "09120000000", "02100000000", null, null,
                "Street 1", 573, "Ramsar", "4691111111", 36.9, 50.6),
            CollectionType: ShippingCollectionType.PickUp,
            CourierCode: "postex",
            ServiceType: "regular",
            ConfiguredCostMode: ShippingCostMode.Fixed,
            ConfiguredPackagingMode: ShippingPackagingMode.Manual,
            AppliedCostMode: ShippingCostMode.Fixed,
            AppliedPackagingMode: ShippingPackagingMode.Manual,
            IsFreeShipping: false,
            BaseShippingAmountInNoor: 10,
            UsedFallback: false,
            FallbackReason: null);

    private static Cart CreateCart(Guid id, UserId buyerId, CartShippingSnapshot? snapshot)
    {
        var cart = (Cart)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Cart));
        typeof(Cart).GetProperty(nameof(Cart.Id))!.SetValue(cart, id);
        typeof(Cart).GetProperty(nameof(Cart.BuyerId))!.SetValue(cart, buyerId);
        typeof(Cart).GetProperty(nameof(Cart.ScopeId))!.SetValue(cart, FinancialScope.TarheElahi);
        typeof(Cart).GetProperty(nameof(Cart.Status))!.SetValue(cart, CartStatus.Paid);
        typeof(Cart).GetProperty(nameof(Cart.CreatedAtUtc))!.SetValue(cart, DateTime.UtcNow);
        typeof(Cart).GetProperty(nameof(Cart.ShippingSnapshot))!.SetValue(cart, snapshot);
        typeof(Cart).GetProperty(nameof(Cart.RequestedItemSignatures))!.SetValue(cart, Array.Empty<string>());
        typeof(Cart).GetField("_items", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .SetValue(cart, new List<CartItem>());
        return cart;
    }

    private static OrderSnapshot BuildOrdersSnapshot(out string orderAId, out string orderBId, out string legacyOrderId)
    {
        var buyerId = new UserId(Guid.Parse("c1000000-0000-0000-0000-000000000001"));
        var cartA = CreateCart(Guid.Parse("d1000000-0000-0000-0000-000000000001"), buyerId, BuildSnapshot(RegionAId, "north", "North"));
        var cartB = CreateCart(Guid.Parse("d1000000-0000-0000-0000-000000000002"), buyerId, BuildSnapshot(RegionBId, "south", "South"));
        var cartLegacy = CreateCart(Guid.Parse("d1000000-0000-0000-0000-000000000003"), buyerId, snapshot: null);

        orderAId = OrderIdFormat.For(OrderSourceType.Cart, cartA.Id);
        orderBId = OrderIdFormat.For(OrderSourceType.Cart, cartB.Id);
        legacyOrderId = OrderIdFormat.For(OrderSourceType.Cart, cartLegacy.Id);

        var buyer = new OrderBuyer(buyerId.Value, "ext-buyer", "Buyer One", "09121111111");
        return new OrderSnapshot(
            Carts: [cartA, cartB, cartLegacy],
            TopUps: [],
            Purchases: [],
            Buyers: [buyer],
            PhysicalPurchases: [],
            PhysicalCancellations: [],
            ClosedParcelRefunds: [],
            SettledOrderIds: new HashSet<string>(StringComparer.Ordinal));
    }

    [Fact]
    public async Task RestrictedOperator_ListAndCounts_ReturnsOnlyAssignedRegionOrders()
    {
        var snapshot = BuildOrdersSnapshot(out var orderAId, out _, out _);
        var reader = new FakeOrderReader(snapshot);
        var currentUser = new FakeCurrentUser(OperatorUserId);
        var access = new FakeRegionAccess(new ShippingRegionAccessScope(true, new HashSet<Guid> { RegionAId }));

        var listHandler = new GetAdminOrdersQueryHandler(reader, currentUser, access);
        var countsHandler = new GetAdminOrderCountsQueryHandler(reader, currentUser, access);

        var page = await listHandler.Handle(new GetAdminOrdersQuery(new AdminOrderFilter()), CancellationToken.None);
        var counts = await countsHandler.Handle(new GetAdminOrderCountsQuery(new AdminOrderFilter()), CancellationToken.None);

        page.TotalCount.Should().Be(1);
        page.Items.Select(i => i.OrderId).Should().Equal(orderAId);
        counts.All.Should().Be(1);
    }

    [Fact]
    public async Task UnrestrictedAdmin_List_IncludesAllRegionsAndLegacyOrders()
    {
        var snapshot = BuildOrdersSnapshot(out var orderAId, out var orderBId, out var legacyOrderId);
        var reader = new FakeOrderReader(snapshot);
        var currentUser = new FakeCurrentUser(AdminUserId);
        var access = new FakeRegionAccess(ShippingRegionAccessScope.Unrestricted);

        var listHandler = new GetAdminOrdersQueryHandler(reader, currentUser, access);
        var page = await listHandler.Handle(new GetAdminOrdersQuery(new AdminOrderFilter()), CancellationToken.None);

        page.TotalCount.Should().Be(3);
        page.Items.Select(i => i.OrderId).Should().BeEquivalentTo([orderAId, orderBId, legacyOrderId]);
    }

    [Fact]
    public async Task RestrictedOperator_DetailsAndReceipt_RejectsOtherRegionAndLegacyOrders()
    {
        var snapshot = BuildOrdersSnapshot(out _, out var orderBId, out var legacyOrderId);
        var reader = new FakeOrderReader(snapshot);
        var currentUser = new FakeCurrentUser(OperatorUserId);
        var access = new FakeRegionAccess(new ShippingRegionAccessScope(true, new HashSet<Guid> { RegionAId }));

        var detailsHandler = new GetAdminOrderQueryHandler(reader, currentUser, access);
        var receiptHandler = new GetAdminOrderReceiptQueryHandler(reader, currentUser, access);

        await FluentActions.Awaiting(() => detailsHandler.Handle(new GetAdminOrderQuery(orderBId), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => detailsHandler.Handle(new GetAdminOrderQuery(legacyOrderId), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => receiptHandler.Handle(new GetAdminOrderReceiptQuery(orderBId), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => receiptHandler.Handle(new GetAdminOrderReceiptQuery(legacyOrderId), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
    }

    [Fact]
    public async Task RestrictedOperator_ShippingCommands_RejectsOtherRegionAndLegacy()
    {
        var cartB = Guid.Parse("d1000000-0000-0000-0000-000000000002");
        var purchaseB = Guid.Parse("e1000000-0000-0000-0000-000000000002");
        var store = new FakeDeliveryStore(cartB, RegionBId);
        var access = new FakeRegionAccess(new ShippingRegionAccessScope(true, new HashSet<Guid> { RegionAId }));
        var currentUser = new FakeCurrentUser(OperatorUserId);

        var createShipment = new CreatePhysicalShipmentCommandHandler(null!, store, [], null!, regionAccess: access);
        var updateDelivery = new UpdatePhysicalDeliveryStatusCommandHandler(null!, store, null!, regionAccess: access);
        var refreshShipment = new RefreshPhysicalShipmentCommandHandler(null!, store, [], null!, regionAccess: access);
        var resolveReturn = new ResolveCarrierReturnCommandHandler(null!, store, null!, currentUser, regionAccess: access);
        var resolveAlert = new ResolveCarrierAlertCommandHandler(null!, store, null!, currentUser, regionAccess: access);
        var manualCost = new RecordManualCarrierCostCommandHandler(store, access);

        await FluentActions.Awaiting(() => createShipment.Handle(new CreatePhysicalShipmentCommand(cartB, null, null), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => updateDelivery.Handle(new UpdatePhysicalDeliveryStatusCommand(purchaseB, "Shipped", "1234567890", null, null), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => refreshShipment.Handle(new RefreshPhysicalShipmentCommand(purchaseB), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => resolveReturn.Handle(new ResolveCarrierReturnCommand(purchaseB, nameof(CarrierReturnResolution.DeliveryConfirmed), "ok"), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => resolveAlert.Handle(new ResolveCarrierAlertCommand(purchaseB, nameof(CarrierReturnResolution.DeliveryConfirmed), "ok"), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => manualCost.Handle(new RecordManualCarrierCostCommand(cartB, 10000), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
    }

    [Fact]
    public async Task RestrictedOperator_CannotManageRegionOperators()
    {
        var store = new FakeOperatorStore();
        var access = new FakeRegionAccess(new ShippingRegionAccessScope(true, new HashSet<Guid> { RegionAId }));

        var listHandler = new ListShippingRegionOperatorsQueryHandler(store, access);
        var assignHandler = new AssignShippingRegionOperatorCommandHandler(store, access);
        var removeHandler = new RemoveShippingRegionOperatorCommandHandler(store, access);
        var candidatesHandler = new ListShippingRegionOperatorCandidatesQueryHandler(store, access);

        await FluentActions.Awaiting(() => listHandler.Handle(new ListShippingRegionOperatorsQuery(RegionAId), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => assignHandler.Handle(new AssignShippingRegionOperatorCommand(RegionAId, OperatorUserId), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => removeHandler.Handle(new RemoveShippingRegionOperatorCommand(RegionAId, OperatorUserId), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
        await FluentActions.Awaiting(() => candidatesHandler.Handle(new ListShippingRegionOperatorCandidatesQuery(), CancellationToken.None))
            .Should().ThrowAsync<ForbiddenAccessException>();
    }

    [Fact]
    public void AssignAndRemoveValidators_RejectEmptyGuids()
    {
        var assignValidator = new AssignShippingRegionOperatorCommandValidator();
        assignValidator.Validate(new AssignShippingRegionOperatorCommand(Guid.Empty, OperatorUserId)).IsValid.Should().BeFalse();
        assignValidator.Validate(new AssignShippingRegionOperatorCommand(RegionAId, Guid.Empty)).IsValid.Should().BeFalse();
        assignValidator.Validate(new AssignShippingRegionOperatorCommand(RegionAId, OperatorUserId)).IsValid.Should().BeTrue();

        var removeValidator = new RemoveShippingRegionOperatorCommandValidator();
        removeValidator.Validate(new RemoveShippingRegionOperatorCommand(Guid.Empty, OperatorUserId)).IsValid.Should().BeFalse();
        removeValidator.Validate(new RemoveShippingRegionOperatorCommand(RegionAId, Guid.Empty)).IsValid.Should().BeFalse();
        removeValidator.Validate(new RemoveShippingRegionOperatorCommand(RegionAId, OperatorUserId)).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task AssignOperator_HandlesNotFoundAndDuplicate()
    {
        var store = new FakeOperatorStore { RegionExists = false };
        var access = new FakeRegionAccess(ShippingRegionAccessScope.Unrestricted);
        var handler = new AssignShippingRegionOperatorCommandHandler(store, access);

        var missingRegion = await handler.Handle(new AssignShippingRegionOperatorCommand(RegionAId, OperatorUserId), CancellationToken.None);
        missingRegion.IsSuccess.Should().BeFalse();
        missingRegion.ErrorCode.Should().Be(ShippingOriginErrorCodes.RegionNotFound);

        store.RegionExists = true;
        store.ExistingUser = null;
        var missingUser = await handler.Handle(new AssignShippingRegionOperatorCommand(RegionAId, OperatorUserId), CancellationToken.None);
        missingUser.IsSuccess.Should().BeFalse();
        missingUser.ErrorCode.Should().Be(ShippingOriginErrorCodes.OperatorUserNotFound);

        var user = (User)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(User));
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, new UserId(OperatorUserId));
        typeof(User).GetProperty(nameof(User.ExternalUserId))!.SetValue(user, "ext-op");
        typeof(User).GetProperty(nameof(User.IsActive))!.SetValue(user, true);
        store.ExistingUser = user;
        store.Assignment = ShippingRegionOperator.Create(new ShippingRegionId(RegionAId), new UserId(OperatorUserId), FinancialScope.TarheElahi, DateTime.UtcNow);

        var duplicate = await handler.Handle(new AssignShippingRegionOperatorCommand(RegionAId, OperatorUserId), CancellationToken.None);
        duplicate.IsSuccess.Should().BeFalse();
        duplicate.ErrorCode.Should().Be(ShippingOriginErrorCodes.OperatorAlreadyAssigned);
    }

    [Fact]
    public async Task RevokedAssignmentCanBeReactivatedWithoutCreatingAnotherRow()
    {
        var user = (User)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(User));
        typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, new UserId(OperatorUserId));
        typeof(User).GetProperty(nameof(User.ExternalUserId))!.SetValue(user, "ext-op");
        var store = new FakeOperatorStore { ExistingUser = user };
        var access = new FakeRegionAccess(ShippingRegionAccessScope.Unrestricted);
        var assign = new AssignShippingRegionOperatorCommandHandler(store, access);
        var remove = new RemoveShippingRegionOperatorCommandHandler(store, access);

        (await assign.Handle(new(RegionAId, OperatorUserId), CancellationToken.None)).IsSuccess.Should().BeTrue();
        var assignment = store.Assignment!;
        (await remove.Handle(new(RegionAId, OperatorUserId), CancellationToken.None)).IsSuccess.Should().BeTrue();
        assignment.IsActive.Should().BeFalse();
        (await remove.Handle(new(RegionAId, OperatorUserId), CancellationToken.None)).IsSuccess.Should().BeFalse();
        (await assign.Handle(new(RegionAId, OperatorUserId), CancellationToken.None)).IsSuccess.Should().BeTrue();
        store.Assignment.Should().BeSameAs(assignment);
        assignment.IsActive.Should().BeTrue();
    }

    private sealed class FakeCurrentUser(Guid userId) : ICurrentUserService
    {
        public Guid? UserId { get; } = userId;
    }

    private sealed class FakeRegionAccess(ShippingRegionAccessScope scope) : IShippingRegionAccessService
    {
        public Task<ShippingRegionAccessScope> GetScopeAsync(CancellationToken ct) => Task.FromResult(scope);

        public Task EnsureCanAccessRegionAsync(Guid? regionId, CancellationToken ct)
        {
            if (!scope.CanAccessRegion(regionId))
            {
                throw new ForbiddenAccessException("Denied", ShippingOriginErrorCodes.RegionAccessDenied);
            }

            return Task.CompletedTask;
        }

        public Task EnsureUnrestrictedAsync(CancellationToken ct)
        {
            if (scope.IsRestricted)
            {
                throw new ForbiddenAccessException("Forbidden", ShippingOriginErrorCodes.RegionManagementForbidden);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class FakeOrderReader(OrderSnapshot snapshot) : IOrderReader
    {
        public Task<OrderSnapshot> ReadAsync(Guid? buyerId, string? buyerExternalUserId, string scopeId, CancellationToken ct) =>
            Task.FromResult(snapshot);

        public Task<IReadOnlyList<OrderPurchaseLedgerDebit>> ReadPurchaseLedgerDebitsAsync(
            string scopeId, Guid buyerId, IReadOnlyCollection<string> referenceIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OrderPurchaseLedgerDebit>>([]);
    }

    private sealed class FakeDeliveryStore(Guid cartId, Guid? regionId) : IPhysicalDeliveryStore
    {
        public Task<PhysicalPurchaseOwner?> FindOwnerAsync(Guid purchaseId, CancellationToken ct) =>
            Task.FromResult<PhysicalPurchaseOwner?>(new PhysicalPurchaseOwner(Guid.NewGuid(), cartId));

        public Task<PhysicalPurchaseOwner?> FindCartOwnerAsync(Guid id, CancellationToken ct) =>
            Task.FromResult<PhysicalPurchaseOwner?>(new PhysicalPurchaseOwner(Guid.NewGuid(), id));

        public Task<Guid?> GetCartShippingRegionIdAsync(Guid id, CancellationToken ct) =>
            Task.FromResult(regionId);

        public Task<IReadOnlyList<PhysicalProductPurchase>> GetPurchasesAsync(Guid id, CancellationToken ct) =>
            throw new InvalidOperationException("Should not be called after region denial.");

        public Task<ShippingAddress?> GetCartShippingAddressAsync(Guid id, CancellationToken ct) =>
            throw new InvalidOperationException("Should not be called after region denial.");

        public Task<string?> GetCartShippingOriginIdAsync(Guid id, CancellationToken ct) =>
            throw new InvalidOperationException("Should not be called after region denial.");

        public Task<int?> GetCartShippingOriginCityIdAsync(Guid id, CancellationToken ct) =>
            throw new InvalidOperationException("Should not be called after region denial.");

        public Task<IReadOnlyList<PhysicalDeliveryCandidate>> GetShippedAsync(
            DateTime shippedAtOrBeforeUtc, IReadOnlyCollection<string> providers, int limit, bool excludeOpenCarrierAlerts, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PhysicalDeliveryCandidate>>([]);

        public Task<IReadOnlyList<PhysicalDeliveryCandidate>> GetPreparingWithCarrierReferenceAsync(
            IReadOnlyCollection<string> providers, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PhysicalDeliveryCandidate>>([]);

        public Task<T> ExecuteLockedAsync<T>(Guid buyerId, Guid id, Func<Task<T>> work, CancellationToken ct) => work();
    }

    private sealed class FakeOperatorStore : IShippingRegionOperatorStore
    {
        public bool RegionExists { get; set; } = true;
        public User? ExistingUser { get; set; }
        public ShippingRegionOperator? Assignment { get; set; }

        public Task<bool> RegionExistsAsync(ShippingRegionId regionId, string sellerId, CancellationToken ct) =>
            Task.FromResult(RegionExists);

        public Task<User?> GetUserAsync(UserId userId, CancellationToken ct) =>
            Task.FromResult(ExistingUser);

        public Task<ShippingRegionOperator?> GetAssignmentAsync(ShippingRegionId regionId, UserId userId, CancellationToken ct) =>
            Task.FromResult(Assignment);

        public Task<IReadOnlyList<ShippingRegionOperatorResponse>> ListOperatorsAsync(ShippingRegionId regionId, string sellerId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ShippingRegionOperatorResponse>>([]);

        public Task<IReadOnlyList<ShippingRegionOperatorCandidateResponse>> ListCandidatesAsync(string? search, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<ShippingRegionOperatorCandidateResponse>>([]);

        public void Add(ShippingRegionOperator assignment) => Assignment = assignment;

        public Task<ShippingRegionOperatorSaveResult> SaveChangesAsync(CancellationToken ct) =>
            Task.FromResult(ShippingRegionOperatorSaveResult.Saved);
    }
}
