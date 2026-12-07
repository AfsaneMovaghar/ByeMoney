using ByeMoney.Domain.Modules.Identity.Permissions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace ByeMoney.Infrastructure.Modules.Identity.Persistence.Permission;

public class PermissionConfiguration : IEntityTypeConfiguration<Domain.Modules.Identity.Permissions.Permission>
{
    public static readonly PermissionId PurchasesViewPermissionId = new(Guid.Parse("66666666-6666-6666-6666-666666666666"));
    public static readonly PermissionId NoorInjectPermissionId = new(Guid.Parse("22222222-2222-2222-2222-222222222222"));
    public static readonly PermissionId NoorGiftPermissionId = new(Guid.Parse("77777777-7777-7777-7777-777777777777"));
    public static readonly PermissionId TopUpReviewPermissionId = new(Guid.Parse("33333333-3333-3333-3333-333333333333"));
    public static readonly PermissionId CoursesManagePermissionId = new(Guid.Parse("44444444-4444-4444-4444-444444444444"));
    public static readonly PermissionId WalletViewPermissionId = new(Guid.Parse("55555555-5555-5555-5555-555555555555"));
    public static readonly PermissionId PurchasesSettlePermissionId = new(Guid.Parse("99999999-9999-9999-9999-999999999999"));
    public static readonly PermissionId NoorWithdrawPermissionId = new(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"));
    public static readonly PermissionId ReportsFinancialViewPermissionId = new(Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"));

    public void Configure(EntityTypeBuilder<Domain.Modules.Identity.Permissions.Permission> builder)
    {
        builder.ToTable("Permissions");

        builder.HasKey(p => p.Id);

        builder.Property(p => p.Id)
            .HasConversion(
                id => id.Value,
                value => new PermissionId(value));

        builder.Property(p => p.Code)
            .HasMaxLength(100)
            .IsRequired();

        builder.Property(p => p.Description)
            .HasMaxLength(250);

        builder.HasIndex(p => p.Code)
            .IsUnique();

        builder.Property(p => p.CreatedAtUtc)
            .IsRequired();

        builder.HasData(
            new
            {
                Id = PurchasesViewPermissionId,
                Code = Permissions.Purchases.View,
                Description = "Permission to view course purchase history",
                CreatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = NoorInjectPermissionId,
                Code = Permissions.Noor.Inject,
                Description = "Permission to inject Noor currency",
                CreatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = NoorGiftPermissionId,
                Code = Permissions.Noor.Gift,
                Description = "Permission to grant gift Noor currency to users",
                CreatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = TopUpReviewPermissionId,
                Code = Permissions.TopUp.Review,
                Description = "Permission to review (confirm/reject) top-up requests",
                CreatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = CoursesManagePermissionId,
                Code = Permissions.Courses.Manage,
                Description = "Permission to manage courses and make purchases on behalf of users",
                CreatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = WalletViewPermissionId,
                Code = Permissions.Wallet.View,
                Description = "Permission to view batch wallet balances",
                CreatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = PurchasesSettlePermissionId,
                Code = Permissions.Purchases.Settle,
                Description = "Permission to close settlement periods of ByeMoney orders",
                CreatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = NoorWithdrawPermissionId,
                Code = Permissions.Noor.Withdraw,
                Description = "Permission to withdraw regular Noor and record the manual bank payment",
                CreatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = (DateTime?)null
            },
            new
            {
                Id = ReportsFinancialViewPermissionId,
                Code = Permissions.Reports.FinancialView,
                Description = "Permission to view raw financial sales and supply cost reports",
                CreatedAtUtc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                UpdatedAt = (DateTime?)null
            });
    }
}

