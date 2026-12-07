using ByeMoney.Application.Modules.Wallet.Transactions.DTOs;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using FluentValidation;

namespace ByeMoney.Application.Modules.Wallet.Queries.GetAdminLedgerTransactions;

public sealed class GetAdminLedgerTransactionsQueryValidator : AbstractValidator<GetAdminLedgerTransactionsQuery>
{
    public const int MaxPageSize = 100;
    public const int MaxExternalUserIdLength = 100;

    private static readonly string[] ValidTypes = Enum.GetNames<LedgerReferenceType>();
    private static readonly string[] ValidDirections = Enum.GetNames<LedgerTransactionDirection>();

    public GetAdminLedgerTransactionsQueryValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.Filter)
            .NotNull()
            .WithMessage(ApplicationErrors.Wallet_InvalidTransactionPage)
            .SetValidator(new AdminLedgerTransactionsFilterValidator());
    }

    private sealed class AdminLedgerTransactionsFilterValidator : AbstractValidator<AdminLedgerTransactionsFilter>
    {
        public AdminLedgerTransactionsFilterValidator()
        {
            RuleLevelCascadeMode = CascadeMode.Stop;

            RuleFor(x => x.PageSize)
                .InclusiveBetween(1, MaxPageSize)
                .WithMessage(ApplicationErrors.Wallet_InvalidTransactionPage);

            RuleFor(x => x.Page)
                .GreaterThan(0)
                .WithMessage(ApplicationErrors.Wallet_InvalidTransactionPage)
                .Must((filter, page) => filter.PageSize is >= 1 and <= MaxPageSize && page <= int.MaxValue / filter.PageSize)
                .WithMessage(ApplicationErrors.Wallet_InvalidTransactionPage);

            RuleFor(x => x.UserExternalId)
                .Must(value => value is null || !string.IsNullOrWhiteSpace(value))
                .WithMessage(ApplicationErrors.Wallet_InvalidUserExternalId)
                .MaximumLength(MaxExternalUserIdLength)
                .WithMessage(ApplicationErrors.Wallet_InvalidUserExternalId);

            RuleFor(x => x.Type)
                .Must(value => value is null || ValidTypes.Any(name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase)))
                .WithMessage(ApplicationErrors.Wallet_InvalidTransactionType);

            RuleFor(x => x.Direction)
                .Must(value => value is null || ValidDirections.Any(name => string.Equals(name, value, StringComparison.OrdinalIgnoreCase)))
                .WithMessage(ApplicationErrors.Wallet_InvalidTransactionDirection);

            RuleFor(x => x.ToUtc)
                .Must((filter, end) => !end.HasValue || !filter.FromUtc.HasValue || end.Value.UtcDateTime > filter.FromUtc.Value.UtcDateTime)
                .WithMessage(ApplicationErrors.Wallet_InvalidTransactionDateRange);
        }
    }
}
