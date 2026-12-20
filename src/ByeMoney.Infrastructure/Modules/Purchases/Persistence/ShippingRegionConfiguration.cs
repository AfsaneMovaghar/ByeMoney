using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class ShippingRegionConfiguration : IEntityTypeConfiguration<ShippingRegion>
{
    public static readonly DateTime SeedTimestampUtc = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public static readonly ShippingRegionId NorthRegionId = new(Guid.Parse("c2200001-0000-0000-0000-000000000001"));
    public static readonly ShippingRegionId SouthRegionId = new(Guid.Parse("c2200001-0000-0000-0000-000000000002"));
    public static readonly ShippingRegionId EastRegionId = new(Guid.Parse("c2200001-0000-0000-0000-000000000003"));
    public static readonly ShippingRegionId WestRegionId = new(Guid.Parse("c2200001-0000-0000-0000-000000000004"));

    public void Configure(EntityTypeBuilder<ShippingRegion> builder)
    {
        builder.ToTable("ShippingRegions", table =>
        {
            table.HasCheckConstraint("CK_ShippingRegions_SellerId", FinancialScope.Check("SellerId"));
            table.HasCheckConstraint(
                "CK_ShippingRegions_Code_Format",
                $"\"Code\" ~ '{ShippingSlugRule.Pattern}'");
            table.HasCheckConstraint(
                "CK_ShippingRegions_DisplayName_NotBlank",
                "btrim(\"DisplayName\") <> ''");
        });

        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.Id, x.SellerId });

        builder.Property(x => x.Id)
            .HasConversion(id => id.Value, value => new ShippingRegionId(value))
            .IsRequired();

        builder.Property(x => x.SellerId)
            .HasMaxLength(FinancialScope.MaxLength)
            .IsRequired();

        builder.Property(x => x.Code)
            .HasMaxLength(ShippingRegion.CodeMaxLength)
            .IsRequired();

        builder.Property(x => x.DisplayName)
            .HasMaxLength(ShippingRegion.DisplayNameMaxLength)
            .IsRequired();

        builder.Property(x => x.IsActive)
            .HasDefaultValue(true)
            .IsRequired();

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAt);

        builder.HasIndex(x => new { x.SellerId, x.Code })
            .HasDatabaseName("IX_ShippingRegions_SellerId_Code")
            .IsUnique();

        // چهار منطقه فقط دادهٔ آغازین فروشگاه فعلی هستند و قاعدهٔ سراسری سیستم نیستند.
        builder.HasData(
            new
            {
                Id = NorthRegionId,
                SellerId = FinancialScope.TarheElahi,
                Code = "north",
                DisplayName = "شمال",
                IsActive = true,
                CreatedAtUtc = SeedTimestampUtc,
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = SouthRegionId,
                SellerId = FinancialScope.TarheElahi,
                Code = "south",
                DisplayName = "جنوب",
                IsActive = true,
                CreatedAtUtc = SeedTimestampUtc,
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = EastRegionId,
                SellerId = FinancialScope.TarheElahi,
                Code = "east",
                DisplayName = "شرق",
                IsActive = true,
                CreatedAtUtc = SeedTimestampUtc,
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = WestRegionId,
                SellerId = FinancialScope.TarheElahi,
                Code = "west",
                DisplayName = "غرب",
                IsActive = true,
                CreatedAtUtc = SeedTimestampUtc,
                UpdatedAt = (DateTime?)null
            });
    }
}
