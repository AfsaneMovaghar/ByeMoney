using ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;
using ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;
using ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Clients;
using ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Configuration;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace ByeMoney.Infrastructure.Modules.TarhElahiIntegration;

public static class AddTarhElahiIntegrationModule
{
    public static IServiceCollection AddTarhElahiIntegration(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = configuration
            .GetSection(TarhElahiOptions.SectionName)
            .Get<TarhElahiOptions>() ?? new TarhElahiOptions();

        services.AddSingleton(new ByeMoney.Application.Modules.Purchases.Carts.Services.ShippingFactsOptions(
            configuration.GetValue<bool>("TarhElahi:UseShippingFacts")));

        // Support BYEMONEY_SERVICE_KEY environment variable override/fallback
        var envServiceKey = configuration["BYEMONEY_SERVICE_KEY"];
        if (!string.IsNullOrWhiteSpace(envServiceKey))
        {
            options.ServiceKey = envServiceKey;
        }

        services.AddHttpClient<ITarhElahiIntegrationClient, TarhElahiIntegrationClient>(client =>
        {
            if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            {
                var baseUrl = options.BaseUrl.Trim().TrimEnd('/') + "/";
                client.BaseAddress = new Uri(baseUrl);
            }

            if (!string.IsNullOrWhiteSpace(options.ServiceKey))
            {
                client.DefaultRequestHeaders.Remove("X-Service-Key");
                client.DefaultRequestHeaders.Add("X-Service-Key", options.ServiceKey.Trim());
            }

            var timeoutSeconds = options.TimeoutSeconds > 0 ? options.TimeoutSeconds : 10;
            client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
        });

        services.AddHttpClient<ByeMoney.Application.Modules.Purchases.Carts.Interfaces.ICartPricingClient, CartPricingClient>(client =>
        {
            if (!string.IsNullOrWhiteSpace(options.BaseUrl)) client.BaseAddress = new Uri(options.BaseUrl.Trim().TrimEnd('/') + "/");
            if (!string.IsNullOrWhiteSpace(options.ServiceKey)) client.DefaultRequestHeaders.Add("X-Service-Key", options.ServiceKey.Trim());
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds > 0 ? options.TimeoutSeconds : 10);
        });

        services.AddHttpClient<ByeMoney.Application.Modules.Purchases.Carts.Interfaces.ICartFactsClient, CartFactsClient>(client =>
        {
            if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            {
                client.BaseAddress = new Uri(options.BaseUrl.Trim().TrimEnd('/') + "/");
            }

            if (!string.IsNullOrWhiteSpace(options.ServiceKey))
            {
                client.DefaultRequestHeaders.Add("X-Service-Key", options.ServiceKey.Trim());
            }

            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds > 0 ? options.TimeoutSeconds : 10);
        });

        services.AddHttpClient<ByeMoney.Application.Modules.Purchases.Carts.Services.IBatchReservations, BatchReservations>(client =>
        {
            if (!string.IsNullOrWhiteSpace(options.BaseUrl)) client.BaseAddress = new Uri(options.BaseUrl.Trim().TrimEnd('/') + "/");
            if (!string.IsNullOrWhiteSpace(options.ServiceKey)) client.DefaultRequestHeaders.Add("X-Service-Key", options.ServiceKey.Trim());
            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds > 0 ? options.TimeoutSeconds : 10);
        });

        services.AddHttpClient<IShippingCollectionReader, ShippingCollectionClient>(client =>
        {
            if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            {
                client.BaseAddress = new Uri(options.BaseUrl.Trim().TrimEnd('/') + "/");
            }

            if (!string.IsNullOrWhiteSpace(options.ServiceKey))
            {
                client.DefaultRequestHeaders.Add("X-Service-Key", options.ServiceKey.Trim());
            }

            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds > 0 ? options.TimeoutSeconds : 10);
        });

        services.AddHttpClient<IDeliveryCityCodeReader, DeliveryCityCodeClient>(client =>
        {
            if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            {
                client.BaseAddress = new Uri(options.BaseUrl.Trim().TrimEnd('/') + "/");
            }

            if (!string.IsNullOrWhiteSpace(options.ServiceKey))
            {
                client.DefaultRequestHeaders.Add("X-Service-Key", options.ServiceKey.Trim());
            }

            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds > 0 ? options.TimeoutSeconds : 10);
        });

        services.AddHttpClient<ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces.IPhysicalStockClient, PhysicalStockClient>(client =>
        {
            if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            {
                client.BaseAddress = new Uri(options.BaseUrl.Trim().TrimEnd('/') + "/");
            }

            if (!string.IsNullOrWhiteSpace(options.ServiceKey))
            {
                client.DefaultRequestHeaders.Add("X-Service-Key", options.ServiceKey.Trim());
            }

            client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds > 0 ? options.TimeoutSeconds : 10);
        });

        services.AddHttpClient<ITarhElahiNotificationClient, TarhElahiNotificationClient>(client =>
        {
            if (!string.IsNullOrWhiteSpace(options.BaseUrl))
            {
                client.BaseAddress = new Uri(options.BaseUrl.Trim().TrimEnd('/') + "/");
            }

            if (!string.IsNullOrWhiteSpace(options.ServiceKey))
            {
                client.DefaultRequestHeaders.Add("X-Service-Key", options.ServiceKey.Trim());
            }

            client.Timeout = TimeSpan.FromSeconds(Math.Min(options.TimeoutSeconds > 0 ? options.TimeoutSeconds : 5, 5));
        });

        return services;
    }
}
