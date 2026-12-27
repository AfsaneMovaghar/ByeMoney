using System.Text.Json;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

internal sealed class CheckoutBatchConfiguration : IEntityTypeConfiguration<CheckoutBatch>
{
    public void Configure(EntityTypeBuilder<CheckoutBatch> builder)
    {
        builder.ToTable("CheckoutBatches", table =>
        {
            table.HasCheckConstraint("CK_CheckoutBatches_ScopeId", FinancialScope.Check());
            table.HasCheckConstraint("CK_CheckoutBatches_PaymentOperation",
                "(\"Status\" = 'Paid' AND \"PaymentOperationId\" IS NOT NULL AND \"PaymentOperationId\" = \"Id\") OR " +
                "(\"Status\" <> 'Paid' AND \"PaymentOperationId\" IS NULL)");
            table.HasCheckConstraint("CK_CheckoutBatches_QuoteVersion",
                "\"Status\" NOT IN ('Ready', 'AwaitingTopUp', 'Finalizing', 'Paid') OR \"QuoteVersion\" IS NOT NULL");
        });
        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.Id, x.BuyerId, x.ScopeId });
        builder.Property(x => x.BuyerId).HasConversion(id => id.Value, value => new UserId(value));
        builder.HasOne<User>().WithMany().HasForeignKey(x => x.BuyerId).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.BuyerExternalUserId).HasMaxLength(100);
        builder.Property(x => x.ScopeId).HasMaxLength(FinancialScope.MaxLength);
        builder.Property(x => x.CouponCode).HasMaxLength(100);
        builder.Property(x => x.UseShippingFacts).HasDefaultValue(false);
        builder.Property(x => x.ReasonCode).HasMaxLength(100);
        builder.Property(x => x.LastRecoveryErrorCode).HasMaxLength(100);
        builder.Property(x => x.Status).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.SyncStatus).HasConversion<string>().HasMaxLength(30);
        builder.Property(x => x.Version).IsRowVersion();
        builder.Ignore(x => x.IsActive);
        builder.Ignore(x => x.Selection);

        // انتخاب و پیشنهاد بعد از ثبت تغییر نمی‌کنند. آرایه‌ها فقط از طریق فیلد در EF خوانده می‌شوند.
        builder.Property<CartItemInput[]>("_selection").HasColumnName("Selection")
            .HasConversion(value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
                value => JsonSerializer.Deserialize<CartItemInput[]>(value, (JsonSerializerOptions?)null)!)
            .HasColumnType("jsonb");
        builder.Property(x => x.ShippingAddress)
            .HasConversion(value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
                value => JsonSerializer.Deserialize<ShippingAddress>(value, (JsonSerializerOptions?)null))
            .HasColumnType("jsonb");
        builder.OwnsOne(x => x.Totals, ConfigureTotals);
        builder.HasMany(x => x.Groups).WithOne().HasForeignKey(x => x.CheckoutBatchId);
        builder.Navigation(x => x.Groups).HasField("_groups").UsePropertyAccessMode(PropertyAccessMode.Field);

        builder.HasIndex(x => x.PaymentOperationId).IsUnique();
        builder.HasIndex(x => new { x.BuyerId, x.ScopeId })
            .HasDatabaseName("IX_CheckoutBatches_Active_BuyerId_ScopeId")
            .IsUnique()
            .HasFilter("\"Status\" IN ('Preparing', 'Ready', 'AwaitingTopUp', 'Finalizing')");
        builder.HasIndex(x => new { x.NextAttemptAtUtc, x.UpdatedAtUtc });
    }

    internal static void ConfigureTotals<TEntity>(OwnedNavigationBuilder<TEntity, CheckoutBatchTotals> totals)
        where TEntity : class
    {
        totals.Property(x => x.OriginalTotalInNoor).HasPrecision(18, 0);
        totals.Property(x => x.ItemDiscountInNoor).HasPrecision(18, 0);
        totals.Property(x => x.CouponDiscountInNoor).HasPrecision(18, 0);
        totals.Property(x => x.ShippingAmountInNoor).HasPrecision(18, 0);
        totals.Property(x => x.PriceInNoor).HasPrecision(18, 0);
    }
}

internal sealed class CheckoutBatchGroupConfiguration : IEntityTypeConfiguration<CheckoutBatchGroup>
{
    public void Configure(EntityTypeBuilder<CheckoutBatchGroup> builder)
    {
        builder.ToTable("CheckoutBatchGroups");
        builder.HasKey(x => x.CartId);
        builder.Property(x => x.CartId).ValueGeneratedNever();
        builder.HasAlternateKey(x => new { x.CheckoutBatchId, x.CartId, x.ReservationId });
        builder.HasIndex(x => new { x.CheckoutBatchId, x.GroupKey }).IsUnique();
        builder.HasIndex(x => x.ReservationId).IsUnique();
        builder.Property(x => x.GroupKey).HasMaxLength(Cart.ShippingOriginIdMaxLength + "origin:".Length);
        builder.Property(x => x.ShippingOriginId).HasMaxLength(Cart.ShippingOriginIdMaxLength);
        builder.Property(x => x.ShippingOriginLabel).HasMaxLength(Cart.ShippingOriginLabelMaxLength);
        builder.Property(x => x.ShippingRuleLabel).HasMaxLength(200);
        builder.Property(x => x.PackagingAmountInNoor).HasPrecision(18, 0);
        builder.Property(x => x.EstimatedCarrierCostIrr).HasPrecision(18, 0);
        builder.Property(x => x.ShippingSnapshot)
            .HasConversion(
                value => value == null ? null : JsonSerializer.Serialize(value, CartConfiguration.ShippingSnapshotJsonOptions),
                value => string.IsNullOrEmpty(value) ? null : JsonSerializer.Deserialize<CartShippingSnapshot>(value, CartConfiguration.ShippingSnapshotJsonOptions))
            .HasColumnType("jsonb");
        builder.OwnsOne(x => x.Totals, CheckoutBatchConfiguration.ConfigureTotals);
        builder.Navigation(x => x.Totals).IsRequired();
        builder.Ignore(x => x.Items);
        builder.Property<CartQuoteItem[]>("_items").HasColumnName("Items")
            .HasConversion(value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
                value => JsonSerializer.Deserialize<CartQuoteItem[]>(value, (JsonSerializerOptions?)null)!)
            .HasColumnType("jsonb");
    }
}
