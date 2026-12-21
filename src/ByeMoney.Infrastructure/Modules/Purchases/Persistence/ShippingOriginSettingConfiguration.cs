using ByeMoney.Domain.Modules.Purchases;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class ShippingOriginSettingConfiguration : IEntityTypeConfiguration<ShippingOriginSetting>
{
    public void Configure(EntityTypeBuilder<ShippingOriginSetting> builder)
    {
        builder.ToTable("ShippingOriginSettings", table =>
        {
            table.HasCheckConstraint(
                "CK_ShippingOriginSettings_CostMode",
                "\"CostMode\" IN ('Fixed', 'Postex')");
            table.HasCheckConstraint(
                "CK_ShippingOriginSettings_PackagingMode",
                "\"PackagingMode\" IN ('Manual', 'Postex')");
            table.HasCheckConstraint(
                "CK_ShippingOriginSettings_CollectionType",
                $"\"CollectionType\" IN ('{ShippingCollectionTypeCodes.PickUp}', '{ShippingCollectionTypeCodes.CourierDropOff}', '{ShippingCollectionTypeCodes.PostexDropOff}')");
            table.HasCheckConstraint(
                "CK_ShippingOriginSettings_FixedAmount",
                "\"FixedAmountInNoor\" IS NULL OR \"FixedAmountInNoor\" >= 0");
            table.HasCheckConstraint(
                "CK_ShippingOriginSettings_FixedModeRequiresAmount",
                "\"CostMode\" <> 'Fixed' OR \"FixedAmountInNoor\" IS NOT NULL");
            table.HasCheckConstraint(
                "CK_ShippingOriginSettings_FreeThreshold",
                "\"FreeShippingThresholdInNoor\" IS NULL OR \"FreeShippingThresholdInNoor\" >= 0");
            table.HasCheckConstraint(
                "CK_ShippingOriginSettings_PackagingAmount",
                "\"PackagingAmountInNoor\" >= 0");
            table.HasCheckConstraint(
                "CK_ShippingOriginSettings_CourierCode",
                $"\"CourierCode\" ~ '{ShippingDispatchCodeRule.Pattern}'");
            table.HasCheckConstraint(
                "CK_ShippingOriginSettings_ServiceType",
                $"\"ServiceType\" ~ '{ShippingDispatchCodeRule.Pattern}'");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("ShippingOriginId")
            .HasConversion(id => id.Value, value => new ShippingOriginId(value))
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.CostMode)
            .HasConversion<string>()
            .HasMaxLength(ShippingOriginSetting.CostModeMaxLength)
            .IsRequired();

        builder.Property(x => x.FixedAmountInNoor)
            .HasPrecision(18, 0);

        builder.Property(x => x.FreeShippingThresholdInNoor)
            .HasPrecision(18, 0);

        builder.Property(x => x.PackagingMode)
            .HasConversion<string>()
            .HasMaxLength(ShippingOriginSetting.PackagingModeMaxLength)
            .IsRequired();

        builder.Property(x => x.PackagingAmountInNoor)
            .HasPrecision(18, 0)
            .HasDefaultValue(0m)
            .IsRequired();

        builder.Property(x => x.CollectionType)
            .HasConversion(
                value => ShippingCollectionTypeCodes.ToCode(value),
                code => ShippingCollectionTypeCodes.FromCode(code))
            .HasMaxLength(ShippingOriginSetting.CollectionTypeMaxLength)
            .IsRequired();

        builder.Property(x => x.CourierCode)
            .HasMaxLength(ShippingOriginSetting.DispatchCodeMaxLength)
            .IsRequired();

        builder.Property(x => x.ServiceType)
            .HasMaxLength(ShippingOriginSetting.DispatchCodeMaxLength)
            .IsRequired();

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAt);

        builder.HasOne<ShippingOrigin>()
            .WithOne()
            .HasForeignKey<ShippingOriginSetting>(x => x.Id)
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);
    }
}
