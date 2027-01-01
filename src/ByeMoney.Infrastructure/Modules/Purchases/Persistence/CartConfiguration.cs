using System.Text.Json;
using System.Text.Json.Serialization;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class CartConfiguration : IEntityTypeConfiguration<Cart>
{
    internal static readonly JsonSerializerOptions ShippingSnapshotJsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public void Configure(EntityTypeBuilder<Cart> b)
    {
        b.ToTable("Carts", table =>
        {
            table.HasCheckConstraint("CK_Carts_Discounts",
                "\"ItemDiscountInNoor\" >= 0 AND \"CouponDiscountInNoor\" >= 0 AND \"ShippingAmountInNoor\" >= 0 AND trunc(\"ItemDiscountInNoor\") = \"ItemDiscountInNoor\" AND trunc(\"CouponDiscountInNoor\") = \"CouponDiscountInNoor\" AND trunc(\"ShippingAmountInNoor\") = \"ShippingAmountInNoor\"");
            table.HasCheckConstraint("CK_Carts_ScopeId", FinancialScope.Check());
            table.HasCheckConstraint("CK_Carts_BatchChild",
                "\"CheckoutBatchId\" IS NULL OR (\"Status\" = 'Paid' AND \"TopUpRequestId\" IS NULL AND \"CreatedByAdminUserId\" IS NULL AND \"AdminFreeReason\" IS NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.ScopeId).HasMaxLength(FinancialScope.MaxLength).IsRequired();
        b.Property(x => x.BuyerExternalUserId).HasMaxLength(100);
        b.Property(x => x.CouponCode).HasMaxLength(100);
        b.Property(x => x.LastSyncErrorCode).HasMaxLength(100);
        b.Property(x => x.RequestedItemSignatures).HasColumnType("text[]");
        b.Property(x => x.FactsSelection)
            .HasConversion(value => System.Text.Json.JsonSerializer.Serialize(value, (System.Text.Json.JsonSerializerOptions?)null),
                value => System.Text.Json.JsonSerializer.Deserialize<CartItemInput[]>(value, (System.Text.Json.JsonSerializerOptions?)null))
            .HasColumnType("jsonb");
        b.Property(x => x.ShippingAmountInNoor).HasPrecision(18, 4).HasDefaultValue(0m);
        b.Property(x => x.PackagingAmountInNoor).HasPrecision(18, 4);
        b.Property(x => x.RequestPostexPackaging).HasDefaultValue(false);
        b.Property(x => x.EstimatedCarrierCostIrr).HasPrecision(18, 0);
        b.Property(x => x.ActualCarrierCostIrr).HasPrecision(18, 0);
        b.Property(x => x.ActualCarrierCostCurrency).HasMaxLength(10);
        b.Property(x => x.ActualCarrierCostRecordedAtUtc);
        b.Property(x => x.CancelledPostexParcelId).HasMaxLength(PhysicalProductPurchase.ProviderParcelIdMaxLength);
        b.Property(x => x.ShipmentParcelSelection)
            .HasConversion(
                value => JsonSerializer.Serialize(value, ShippingSnapshotJsonOptions),
                value => JsonSerializer.Deserialize<ShipmentParcelSelection>(value, ShippingSnapshotJsonOptions))
            .HasColumnType("jsonb");
        b.Property(x => x.CancelledPostexShipment)
            .HasConversion(
                value => JsonSerializer.Serialize(value, ShippingSnapshotJsonOptions),
                value => JsonSerializer.Deserialize<CancelledPostexShipment>(value, ShippingSnapshotJsonOptions))
            .HasColumnType("jsonb");
        b.Property(x => x.ShippingRuleLabel).HasMaxLength(200);
        b.Property(x => x.ShippingOriginId).HasMaxLength(Cart.ShippingOriginIdMaxLength);
        b.Property(x => x.ShippingOriginLabel).HasMaxLength(Cart.ShippingOriginLabelMaxLength);
        b.Property(x => x.ShippingSnapshot)
            .HasConversion(
                value => value == null ? null : JsonSerializer.Serialize(value, ShippingSnapshotJsonOptions),
                value => string.IsNullOrEmpty(value) ? null : JsonSerializer.Deserialize<CartShippingSnapshot>(value, ShippingSnapshotJsonOptions))
            .HasColumnType("jsonb");
        b.Property(x => x.AdminFreeReason).HasMaxLength(Cart.AdminFreeReasonMaxLength);
        b.Ignore(x => x.IsAdminFree);
        b.OwnsOne(x => x.ShippingAddress, address =>
        {
            address.Property(x => x.Version).HasMaxLength(ShippingAddress.VersionMaxLength);
            address.Property(x => x.Province).HasMaxLength(ShippingAddress.ProvinceMaxLength);
            address.Property(x => x.City).HasMaxLength(ShippingAddress.CityMaxLength);
            address.Property(x => x.PostalCode).HasMaxLength(ShippingAddress.PostalCodeMaxLength);
            address.Property(x => x.FullAddress).HasMaxLength(ShippingAddress.FullAddressMaxLength);
            address.Property(x => x.RecipientName).HasMaxLength(ShippingAddress.RecipientNameMaxLength);
            address.Property(x => x.RecipientPhone).HasMaxLength(ShippingAddress.RecipientPhoneMaxLength);
            address.Property(x => x.CityDocumentId).HasMaxLength(ShippingAddress.CityDocumentIdMaxLength);
        });
        b.OwnsMany(x => x.Items, items =>
        {
            items.ToTable("CartItems", table =>
            {
                table.HasCheckConstraint("CK_CartItems_NonNegativeAmounts",
                    "\"PriceInNoor\" >= 0");
                table.HasCheckConstraint("CK_CartItems_WholeNoorAmounts",
                    "trunc(\"PriceInNoor\") = \"PriceInNoor\"");
                table.HasCheckConstraint("CK_CartItems_Quantity",
                    "\"Quantity\" >= 1");
                table.HasCheckConstraint("CK_CartItems_Allocation",
                    "\"AllocatedAmountInNoor\" >= 0 AND trunc(\"AllocatedAmountInNoor\") = \"AllocatedAmountInNoor\" AND \"AllocatedAmountInNoor\" <= \"Quantity\" * \"PriceInNoor\"");
                table.HasCheckConstraint("CK_CartItems_ParcelFacts",
                    "(\"ParcelWeightGrams\" IS NULL AND \"ParcelLengthCm\" IS NULL AND \"ParcelWidthCm\" IS NULL AND \"ParcelHeightCm\" IS NULL AND \"ParcelDeclaredValueIrr\" IS NULL AND \"ParcelIsFragile\" IS NULL AND \"ParcelBoxTypeId\" IS NULL) OR (\"ParcelWeightGrams\" > 0 AND \"ParcelLengthCm\" > 0 AND \"ParcelWidthCm\" > 0 AND \"ParcelHeightCm\" > 0 AND \"ParcelDeclaredValueIrr\" >= 0 AND \"ParcelIsFragile\" IS NOT NULL AND \"ParcelBoxTypeId\" >= 1 AND \"ParcelBoxTypeId\" <= 12)");
            });
            items.WithOwner().HasForeignKey("CartId");
            items.HasKey("CartId", nameof(CartItem.ExternalItemId), nameof(CartItem.ItemType));
            items.Property(x => x.ExternalItemId).HasMaxLength(100);
            items.Property(x => x.ItemType)
                .HasConversion<string>()
                .HasMaxLength(30)
                .HasDefaultValue(ProductItemType.Course)
                .ValueGeneratedNever();
            items.Property(x => x.ParentExternalId).HasMaxLength(100);
            items.Property(x => x.Title).HasMaxLength(255).IsRequired();
            items.Property(x => x.PriceInNoor).HasPrecision(18, 4);
            items.Property(x => x.AllocatedAmountInNoor).HasPrecision(18, 4);
            items.Property(x => x.ItemDiscountInNoor).HasPrecision(18, 4).HasDefaultValue(0m);
            items.Property(x => x.CouponDiscountInNoor).HasPrecision(18, 4).HasDefaultValue(0m);
            items.Property(x => x.UnitSupplyCostAmount).HasPrecision(18, 4);
            items.Property(x => x.UnitSupplyCostCurrency).HasMaxLength(10);
            items.Property(x => x.Quantity).HasDefaultValue(1).IsRequired();
            items.OwnsOne(x => x.Parcel, parcel =>
            {
                parcel.Property(x => x.WeightGrams).HasColumnName("ParcelWeightGrams");
                parcel.Property(x => x.LengthCm).HasColumnName("ParcelLengthCm");
                parcel.Property(x => x.WidthCm).HasColumnName("ParcelWidthCm");
                parcel.Property(x => x.HeightCm).HasColumnName("ParcelHeightCm");
                parcel.Property(x => x.DeclaredValueIrr).HasColumnName("ParcelDeclaredValueIrr");
                parcel.Property(x => x.IsFragile).HasColumnName("ParcelIsFragile");
                parcel.Property(x => x.BoxTypeId).HasColumnName("ParcelBoxTypeId");
            });
        });
        b.Navigation(x => x.Items).HasField("_items").UsePropertyAccessMode(PropertyAccessMode.Field);
        b.Property(x => x.ItemDiscountInNoor).HasPrecision(18, 4);
        b.Property(x => x.CouponDiscountInNoor).HasPrecision(18, 4);
        b.Property(x => x.SalesSnapshotVersion).HasDefaultValue(0);
        b.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        b.Ignore(x => x.Total);
        b.Ignore(x => x.OriginalTotal);
        b.HasIndex(x => new { x.Synchronized, x.UpdatedAtUtc });
        b.HasIndex(x => x.TopUpRequestId).IsUnique();
        b.HasIndex(x => x.BuyerId);
        b.HasIndex(x => new { x.BuyerId, x.ScopeId })
            .HasDatabaseName("IX_Carts_Active_BuyerId_ScopeId")
            .IsUnique()
            .HasFilter("\"Status\" IN ('Preparing', 'Ready', 'AwaitingTopUp') AND \"CreatedByAdminUserId\" IS NULL");
        b.HasOne<CheckoutBatch>()
            .WithMany()
            .HasForeignKey(x => new { x.CheckoutBatchId, x.BuyerId, x.ScopeId })
            .HasPrincipalKey(x => new { x.Id, x.BuyerId, x.ScopeId })
            .OnDelete(DeleteBehavior.Restrict);
        b.HasOne<CheckoutBatchGroup>()
            .WithOne()
            .HasForeignKey<Cart>(x => new { x.CheckoutBatchId, x.Id, x.ReservationId })
            .HasPrincipalKey<CheckoutBatchGroup>(x => new { x.CheckoutBatchId, x.CartId, x.ReservationId })
            .OnDelete(DeleteBehavior.Restrict);

        b.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.BuyerId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
