using System.Text;
using ByeMoney.API.Authentication;
using ByeMoney.API.Authorization;
using ByeMoney.API.Constants;
using ByeMoney.API.Resources;
using ByeMoney.API.Services;
using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Wallet.DTOs;
using ByeMoney.Domain.Modules.Identity.Constants;
using ByeMoney.Domain.Modules.Identity.Permissions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi;

namespace ByeMoney.API;

public static class DependencyInjection
{
    public static IServiceCollection AddPresentationServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var allowedOrigins = configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];

        services.AddSingleton(configuration.GetSection(GiftSettings.SectionName).Get<GiftSettings>() ?? new GiftSettings());

        services.AddCors(options =>
        {
            options.AddPolicy(CorsPolicies.TarhElahi, policy =>
            {
                if (allowedOrigins.Length > 0)
                {
                    policy.WithOrigins(allowedOrigins);
                }
                else
                {
                    policy.AllowAnyOrigin();
                }

                policy.AllowAnyHeader()
                      .AllowAnyMethod();
            });
        });

        var strapiJwtSecret = configuration["Strapi:JwtSecret"];
        if (string.IsNullOrEmpty(strapiJwtSecret))
        {
            throw new InvalidOperationException(ApiErrors.Auth_JwtSecretMissing);
        }

        var strapiJwtIssuer = configuration["Strapi:JwtIssuer"];
        if (string.IsNullOrEmpty(strapiJwtIssuer))
        {
            throw new InvalidOperationException(ApiErrors.Auth_JwtIssuerMissing);
        }

        var strapiJwtAudience = configuration["Strapi:JwtAudience"];
        if (string.IsNullOrEmpty(strapiJwtAudience))
        {
            throw new InvalidOperationException(ApiErrors.Auth_JwtAudienceMissing);
        }

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(options =>
            {
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = strapiJwtIssuer,
                    ValidateAudience = true,
                    ValidAudience = strapiJwtAudience,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(strapiJwtSecret)),
                    ClockSkew = TimeSpan.FromMinutes(2),
                    NameClaimType = AppClaimTypes.StrapiId
                };
            });

        services.AddHttpContextAccessor();
        services.AddScoped<GatewayResultKeyFilter>();
        services.AddScoped<StrapiServiceKeyFilter>();
        services.AddScoped<ICurrentUserService, CurrentUserService>();
        services.AddScoped<IClaimsTransformation, RbacClaimsTransformation>();
        services.AddSingleton<IAuthorizationHandler, PermissionAuthorizationHandler>();

        services.AddAuthorization(options =>
        {
            options.AddPolicy(PolicyNames.RequirePurchasesView, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.Requirements.Add(new PermissionRequirement(Permissions.Purchases.View));
            });

            options.AddPolicy(PolicyNames.RequirePurchasesSettle, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.Requirements.Add(new PermissionRequirement(Permissions.Purchases.Settle));
            });

            options.AddPolicy(PolicyNames.RequireNoorInject, policy =>
                policy.Requirements.Add(new PermissionRequirement(Permissions.Noor.Inject)));

            options.AddPolicy(PolicyNames.RequireNoorGift, policy =>
                policy.Requirements.Add(new PermissionRequirement(Permissions.Noor.Gift)));

            options.AddPolicy(PolicyNames.RequireNoorWithdraw, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.Requirements.Add(new PermissionRequirement(Permissions.Noor.Withdraw));
            });

            options.AddPolicy(PolicyNames.RequireTopUpReview, policy =>
                policy.Requirements.Add(new PermissionRequirement(Permissions.TopUp.Review)));

            options.AddPolicy(PolicyNames.RequireCoursesManage, policy =>
                policy.Requirements.Add(new PermissionRequirement(Permissions.Courses.Manage)));

            options.AddPolicy(PolicyNames.RequireWalletView, policy =>
                policy.Requirements.Add(new PermissionRequirement(Permissions.Wallet.View)));

            options.AddPolicy(PolicyNames.RequireFinancialReportsView, policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.Requirements.Add(new PermissionRequirement(Permissions.Reports.FinancialView));
            });
        });

        services.AddControllers();
        services.AddEndpointsApiExplorer();
        services.AddSwaggerGen(options =>
        {
            options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
            {
                Name = "Authorization",
                Description = "JWT Authorization header. Enter: **Bearer {token}**",
                In = ParameterLocation.Header,
                Type = SecuritySchemeType.Http,
                Scheme = "Bearer",
                BearerFormat = "JWT"
            });

            options.AddSecurityRequirement(document => new OpenApiSecurityRequirement
            {
                [new OpenApiSecuritySchemeReference("Bearer", document)] = []
            });
        });

        return services;
    }
}

