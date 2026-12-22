using ByeMoney.Domain.Modules.Geography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ByeMoney.Infrastructure.Modules.Geography.Persistence;

public sealed class CityConfiguration : IEntityTypeConfiguration<City>
{
    public void Configure(EntityTypeBuilder<City> builder)
    {
        builder.ToTable("Cities", table =>
        {
            table.HasCheckConstraint(
                "CK_Cities_Name_NotBlank",
                "btrim(\"Name\") <> ''");
            table.HasCheckConstraint(
                "CK_Cities_PostexCode_Positive",
                "\"PostexCode\" >= 1");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasConversion(id => id.Value, value => new CityId(value))
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.ProvinceId)
            .HasConversion(id => id.Value, value => new ProvinceId(value))
            .IsRequired();

        builder.Property(x => x.Name)
            .HasMaxLength(City.NameMaxLength)
            .IsRequired();

        builder.Property(x => x.PostexCode)
            .IsRequired();

        builder.Property(x => x.CreatedAtUtc)
            .IsRequired();

        builder.Property(x => x.UpdatedAt);

        builder.HasOne<Province>()
            .WithMany()
            .HasForeignKey(x => x.ProvinceId)
            .HasConstraintName("FK_Cities_Provinces_ProvinceId")
            .IsRequired()
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.PostexCode)
            .HasDatabaseName("IX_Cities_PostexCode")
            .IsUnique();

        builder.HasIndex(x => x.ProvinceId)
            .HasDatabaseName("IX_Cities_ProvinceId");
    }
}
