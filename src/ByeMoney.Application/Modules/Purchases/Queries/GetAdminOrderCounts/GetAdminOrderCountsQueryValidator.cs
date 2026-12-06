using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Validators;
using ByeMoney.Application.Resources;
using FluentValidation;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrderCounts;

public sealed class GetAdminOrderCountsQueryValidator : AbstractValidator<GetAdminOrderCountsQuery>
{
    public GetAdminOrderCountsQueryValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        RuleFor(query => query.Filter).NotNull().WithMessage(PurchaseHistoryErrors.InvalidFilter)
            .DependentRules(() =>
            {
                RuleFor(query => new OrderFilter(
                        1, 1, query.Filter.FromUtc, query.Filter.ToUtc, null, null, query.Filter.SourceType))
                    .SetValidator(new OrderFilterValidator());
                RuleFor(query => query.Filter.BuyerExternalUserId)
                    .Must(value => value is null || !string.IsNullOrWhiteSpace(value))
                    .WithMessage(PurchaseHistoryErrors.InvalidBuyer)
                    .MaximumLength(100).WithMessage(PurchaseHistoryErrors.InvalidBuyer);
                RuleFor(query => query.Filter.OrderSearch)
                    .MaximumLength(100).WithMessage(PurchaseHistoryErrors.InvalidFilter);
                RuleFor(query => query.Filter.Search)
                    .MaximumLength(100).WithMessage(PurchaseHistoryErrors.InvalidFilter);
            });
    }
}
