using ByeMoney.Domain.Modules.Wallet;
using FluentValidation;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetPhysicalOrderMarginsReport;

public sealed class GetPhysicalOrderMarginsReportQueryValidator
    : AbstractValidator<GetPhysicalOrderMarginsReportQuery>
{
    public GetPhysicalOrderMarginsReportQueryValidator()
    {
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.Filter).NotNull();
        RuleFor(x => x.Filter.Page).GreaterThanOrEqualTo(1);
        RuleFor(x => x.Filter.PageSize).InclusiveBetween(1, 100);
        RuleFor(x => x.Filter)
            .Must(f => !f.FromUtc.HasValue || !f.ToUtc.HasValue || f.FromUtc.Value < f.ToUtc.Value)
            .WithMessage("fromUtc must be earlier than toUtc.");
        RuleFor(x => x.Filter.ScopeId)
            .Must(s => string.IsNullOrWhiteSpace(s) ||
                       s.Trim() is FinancialScope.TarheElahi or FinancialScope.BuyMoney)
            .WithMessage("Invalid scopeId.");
    }
}
