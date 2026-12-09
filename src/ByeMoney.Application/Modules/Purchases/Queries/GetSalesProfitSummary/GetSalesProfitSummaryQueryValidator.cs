using ByeMoney.Application.Modules.Purchases.Reports;
using ByeMoney.Domain.Modules.Wallet;
using FluentValidation;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetSalesProfitSummary;

public sealed class GetSalesProfitSummaryQueryValidator
    : AbstractValidator<GetSalesProfitSummaryQuery>
{
    public GetSalesProfitSummaryQueryValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.Filter).NotNull();
        RuleFor(x => x.Filter.FromUtc)
            .Must(value => value > DateTime.MinValue)
            .WithMessage("fromUtc is required.");
        RuleFor(x => x.Filter.ToUtc)
            .Must(value => value > DateTime.MinValue)
            .WithMessage("toUtc is required.");
        RuleFor(x => x.Filter)
            .Must(filter => filter.FromUtc < filter.ToUtc)
            .WithMessage("fromUtc must be earlier than toUtc.");
        RuleFor(x => x.Filter)
            .Must(filter => filter.ToUtc - filter.FromUtc <= TimeSpan.FromDays(SalesProfitSummaryLimits.MaxRangeDays))
            .WithMessage("The report range must be at most 370 days.");
        RuleFor(x => x.Filter.ScopeId)
            .Must(scopeId => string.IsNullOrWhiteSpace(scopeId) ||
                             scopeId.Trim() is FinancialScope.TarheElahi or FinancialScope.BuyMoney)
            .WithMessage("Invalid scopeId.");
    }
}
