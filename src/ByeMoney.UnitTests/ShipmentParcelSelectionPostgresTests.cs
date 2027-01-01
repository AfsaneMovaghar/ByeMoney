using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace ByeMoney.UnitTests;

public sealed partial class CartPostgresTests
{
    [CartPostgresFact]
    public async Task ShipmentParcelSelectionMigrationRoundTripsAndPreservesExistingCart()
    {
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId,
            Array.Empty<CartItemInput>(), null, FinancialScope.TarheElahi);
        var selection = new ShipmentParcelSelection(new string('A', 64), 5, 750, 6, 1250,
            PhysicalProductPurchase.PostexProvider, AttemptId: Guid.NewGuid());
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        db.Add(cart);
        await db.SaveChangesAsync();
        cart.SetShipmentParcelSelection(selection);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var stored = await db.Set<Cart>().SingleAsync(c => c.Id == cart.Id);
        stored.ShipmentParcelSelection.Should().Be(selection);
        stored.ShippingAmountInNoor.Should().Be(0);
        db.ChangeTracker.Clear();

        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261231113000_AddLastEditedByAdminUserIdToCart");
        await migrator.MigrateAsync();
        var restored = await db.Set<Cart>().SingleAsync(c => c.Id == cart.Id);
        restored.ShipmentParcelSelection.Should().BeNull();
        restored.ShippingAmountInNoor.Should().Be(0);
    }
}
