using ByeMoney.Application.Common.Behaviors;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Application.Modules.Wallet.Services;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace ByeMoney.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplicationServices(this IServiceCollection services)
    {
        services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly());
            cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
        });

        services.AddValidatorsFromAssembly(Assembly.GetExecutingAssembly());
        services.AddScoped<ByeMoney.Application.Modules.Purchases.Carts.Services.CartService>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.Carts.Services.ShippingQuoteService>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.Carts.Services.FactsCheckoutPricing>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.Carts.Services.CheckoutReplacementCoordinator>();
        services.AddScoped<ByeMoney.Application.Modules.Identity.Users.Services.UserProfileSyncService>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Services.PhysicalCancellationService>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Services.ClosedParcelRefundService>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Services.PhysicalRestockService>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.Settlements.Services.OrderSettlementCandidateService>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services.ShippingOriginImportService>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services.ShippingOriginSettingImportService>();
        services.AddScoped<ByeMoney.Application.Modules.Geography.Services.GeographyReconciliationService>();
        services.AddScoped<ByeMoney.Application.Modules.Wallet.Withdrawals.Services.NoorWithdrawalService>();
        ValidatorOptions.Global.DefaultRuleLevelCascadeMode = CascadeMode.Stop;
        ValidatorOptions.Global.DefaultClassLevelCascadeMode = CascadeMode.Stop;

        services.AddScoped<IUserWalletProvisioningService, UserWalletProvisioningService>();
        services.AddScoped<IWalletPostingService, WalletPostingService>();
        services.AddScoped<INoorCreditService, NoorCreditService>();
        services.AddScoped<IWelcomeGiftService, WelcomeGiftService>();
        services.AddScoped<ITopUpSettlementService, TopUpSettlementService>();
        services.AddScoped<IAdminAssistedTopUpService, AdminAssistedTopUpService>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.Interfaces.ICoursePurchaseNotifier, ByeMoney.Application.Modules.Purchases.Services.CoursePurchaseNotifier>();
        services.AddScoped<ByeMoney.Application.Modules.Purchases.Notifications.Interfaces.IOrderNotificationPublisher, ByeMoney.Application.Modules.Purchases.Notifications.Services.OrderNotificationPublisher>();

        return services;
    }
}

