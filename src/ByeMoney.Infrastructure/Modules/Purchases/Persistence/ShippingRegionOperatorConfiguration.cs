using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class ShippingRegionOperatorConfiguration : IEntityTypeConfiguration<ShippingRegionOperator>
{
    public void Configure(EntityTypeBuilder<ShippingRegionOperator> builder)
    {
        builder.ToTable("ShippingRegionOperators", table =>
        {
            table.HasCheckConstraint("CK_ShippingRegionOperators_SellerId", FinancialScope.Check("SellerId"));
        });

        builder.HasKey(x => new { x.RegionId, x.UserId });

        builder.Property(x => x.RegionId)
            .HasConversion(id => id.Value, value => new ShippingRegionId(value))
            .IsRequired();

        builder.Property(x => x.UserId)
            .HasConversion(id => id.Value, value => new UserId(value))
            .IsRequired();

        builder.Property(x => x.SellerId)
            .HasMaxLength(FinancialScope.MaxLength)
            .IsRequired();

        builder.Property(x => x.AssignedAtUtc)
            .IsRequired();

        builder.Property(x => x.IsActive)
            .HasDefaultValue(true)
            .IsRequired();

        builder.HasIndex(x => new { x.UserId, x.SellerId })
            .HasDatabaseName("IX_ShippingRegionOperators_UserId_SellerId");

        builder.HasOne<ShippingRegion>()
            .WithMany()
            .HasForeignKey(x => new { x.RegionId, x.SellerId })
            .HasPrincipalKey(r => new { r.Id, r.SellerId })
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne<User>()
            .WithMany()
            .HasForeignKey(x => x.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
