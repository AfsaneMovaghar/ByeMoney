using ByeMoney.Domain.Modules.Geography;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ByeMoney.Infrastructure.Modules.Geography.Persistence;

public sealed class ProvinceConfiguration : IEntityTypeConfiguration<Province>
{
    public void Configure(EntityTypeBuilder<Province> builder)
    {
        builder.ToTable("Provinces", table =>
        {
            table.HasCheckConstraint(
                "CK_Provinces_Name_NotBlank",
                "btrim(\"Name\") <> ''");
            table.HasCheckConstraint(
                "CK_Provinces_PostexCode_Positive",
                "\"PostexCode\" >= 1");
        });

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasConversion(id => id.Value, value => new ProvinceId(value))
            .ValueGeneratedNever()
            .IsRequired();

        builder.Property(x => x.Name)
            .HasMaxLength(Province.NameMaxLength)
            .IsRequired();

        builder.Property(x => x.PostexCode)
            .IsRequired();

        builder.Property(x => x.CreatedAtUtc)
            .IsRequired();

        builder.Property(x => x.UpdatedAt);

        builder.HasIndex(x => x.PostexCode)
            .HasDatabaseName("IX_Provinces_PostexCode")
            .IsUnique();
    }
}
