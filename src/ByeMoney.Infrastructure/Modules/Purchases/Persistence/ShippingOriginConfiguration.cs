using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class ShippingOriginConfiguration : IEntityTypeConfiguration<ShippingOrigin>
{
    public void Configure(EntityTypeBuilder<ShippingOrigin> builder)
    {
        builder.ToTable("ShippingOrigins", table =>
        {
            table.HasCheckConstraint("CK_ShippingOrigins_SellerId", FinancialScope.Check("SellerId"));
            table.HasCheckConstraint(
                "CK_ShippingOrigins_ActiveSender",
                $"""
                NOT "IsActive" OR (
                    "SenderFirstName" IS NOT NULL
                    AND btrim("SenderMobileNo") <> '{ShippingSenderProfile.SampleMobileNo}'
                    AND btrim("SenderTelephoneNo") <> '{ShippingSenderProfile.SampleTelephoneNo}'
                    AND btrim("SenderAddress") NOT IN ('{ShippingSenderProfile.SampleAddressRamsar}', '{ShippingSenderProfile.SampleAddressTabriz}')
                    AND btrim("SenderAddress") <> btrim("SenderCityName"))
                """);
            table.HasCheckConstraint(
                "CK_ShippingOrigins_OriginId_Format",
                $"\"OriginId\" ~ '{ShippingSlugRule.Pattern}'");
            table.HasCheckConstraint(
                "CK_ShippingOrigins_DisplayName_NotBlank",
                "btrim(\"DisplayName\") <> ''");
            table.HasCheckConstraint(
                "CK_ShippingOrigins_TarheElahiRegionRequired",
                $"\"SellerId\" <> '{FinancialScope.TarheElahi}' OR \"RegionId\" IS NOT NULL");
            table.HasCheckConstraint(
                "CK_ShippingOrigins_SenderProfile",
                """
                ("SenderFirstName" IS NULL AND "SenderLastName" IS NULL AND "SenderMobileNo" IS NULL AND "SenderTelephoneNo" IS NULL AND "SenderCompanyName" IS NULL AND "SenderNationalCode" IS NULL AND "SenderAddress" IS NULL AND "SenderCityId" IS NULL AND "SenderCityName" IS NULL AND "SenderInternalCityId" IS NULL AND "SenderPostCode" IS NULL AND "SenderLat" IS NULL AND "SenderLon" IS NULL)
                OR
                ("SenderFirstName" IS NOT NULL AND btrim("SenderFirstName") <> ''
                 AND "SenderLastName" IS NOT NULL AND btrim("SenderLastName") <> ''
                 AND "SenderMobileNo" IS NOT NULL AND btrim("SenderMobileNo") <> ''
                 AND "SenderTelephoneNo" IS NOT NULL AND btrim("SenderTelephoneNo") <> ''
                 AND "SenderAddress" IS NOT NULL AND btrim("SenderAddress") <> ''
                 AND "SenderCityId" IS NOT NULL AND "SenderCityId" >= 1
                 AND "SenderCityName" IS NOT NULL AND btrim("SenderCityName") <> ''
                 AND (("SenderLat" IS NULL AND "SenderLon" IS NULL)
                      OR ("SenderLat" IS NOT NULL AND "SenderLon" IS NOT NULL
                          AND "SenderLat" >= -90 AND "SenderLat" <= 90
                          AND "SenderLon" >= -180 AND "SenderLon" <= 180)))
                """);
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasConversion(id => id.Value, value => new ShippingOriginId(value))
            .IsRequired();

        builder.Property(x => x.OriginId)
            .HasMaxLength(ShippingOrigin.OriginIdMaxLength)
            .IsRequired();

        builder.Property(x => x.SellerId)
            .HasMaxLength(FinancialScope.MaxLength)
            .IsRequired();

        builder.Property(x => x.DisplayName)
            .HasMaxLength(ShippingOrigin.DisplayNameMaxLength)
            .IsRequired();

        builder.Property(x => x.RegionId)
            .HasConversion(
                id => id.HasValue ? id.Value.Value : (Guid?)null,
                value => value.HasValue ? new ShippingRegionId(value.Value) : null);

        builder.Property(x => x.IsActive)
            .HasDefaultValue(false)
            .IsRequired();

        builder.Property(x => x.CreatedAtUtc).IsRequired();
        builder.Property(x => x.UpdatedAt);

        builder.Ignore(x => x.HasSenderProfile);

        builder.OwnsOne(x => x.SenderProfile, sender =>
        {
            sender.Ignore(s => s.HasPickupCoordinates);
            sender.Property(s => s.FirstName)
                .HasColumnName("SenderFirstName")
                .HasMaxLength(ShippingSenderProfile.NameMaxLength);
            sender.Property(s => s.LastName)
                .HasColumnName("SenderLastName")
                .HasMaxLength(ShippingSenderProfile.NameMaxLength);
            sender.Property(s => s.MobileNo)
                .HasColumnName("SenderMobileNo")
                .HasMaxLength(ShippingSenderProfile.PhoneMaxLength);
            sender.Property(s => s.TelephoneNo)
                .HasColumnName("SenderTelephoneNo")
                .HasMaxLength(ShippingSenderProfile.PhoneMaxLength);
            sender.Property(s => s.CompanyName)
                .HasColumnName("SenderCompanyName")
                .HasMaxLength(ShippingSenderProfile.CompanyNameMaxLength);
            sender.Property(s => s.NationalCode)
                .HasColumnName("SenderNationalCode")
                .HasMaxLength(ShippingSenderProfile.NationalCodeMaxLength);
            sender.Property(s => s.Address)
                .HasColumnName("SenderAddress")
                .HasMaxLength(ShippingSenderProfile.AddressMaxLength);
            sender.Property(s => s.CityId)
                .HasColumnName("SenderCityId");
            sender.Property(s => s.CityName)
                .HasColumnName("SenderCityName")
                .HasMaxLength(ShippingSenderProfile.CityNameMaxLength);
            sender.Property(s => s.InternalCityId)
                .HasColumnName("SenderInternalCityId")
                .HasConversion(
                    id => id.HasValue ? id.Value.Value : (Guid?)null,
                    value => value.HasValue ? new CityId(value.Value) : null);
            sender.HasOne<City>()
                .WithMany()
                .HasForeignKey(s => s.InternalCityId)
                .HasConstraintName("FK_ShippingOrigins_Cities_SenderInternalCityId")
                .IsRequired(false)
                .OnDelete(DeleteBehavior.Restrict);
            sender.HasIndex(s => s.InternalCityId)
                .HasDatabaseName("IX_ShippingOrigins_SenderInternalCityId");
            sender.Property(s => s.PostCode)
                .HasColumnName("SenderPostCode")
                .HasMaxLength(ShippingSenderProfile.PostCodeMaxLength);
            sender.Property(s => s.Lat)
                .HasColumnName("SenderLat");
            sender.Property(s => s.Lon)
                .HasColumnName("SenderLon");
        });

        // کلید خارجی ترکیبی مانع انتساب مبدأ به منطقهٔ متعلق به مالک دیگر در سطح دیتابیس می‌شود.
        // با MATCH SIMPLE در PostgreSQL، نبود منطقه برای فروشندگان آینده مجاز می‌ماند.
        builder.HasOne<ShippingRegion>()
            .WithMany()
            .HasForeignKey(x => new { x.RegionId, x.SellerId })
            .HasPrincipalKey(x => new { x.Id, x.SellerId })
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.OriginId)
            .HasDatabaseName("IX_ShippingOrigins_OriginId")
            .IsUnique();

        builder.HasIndex(x => new { x.SellerId, x.IsActive })
            .HasDatabaseName("IX_ShippingOrigins_SellerId_IsActive");
    }
}
