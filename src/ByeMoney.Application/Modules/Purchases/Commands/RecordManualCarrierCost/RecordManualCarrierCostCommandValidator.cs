using ByeMoney.Application.Resources;
using FluentValidation;

namespace ByeMoney.Application.Modules.Purchases.Commands.RecordManualCarrierCost;

public sealed class RecordManualCarrierCostCommandValidator : AbstractValidator<RecordManualCarrierCostCommand>
{
    // سقف تبدیل دقیق تومان به ریال در اعداد صحیح قابل نمایش در پنل.
    private const decimal MaxWholeToman = 900_719_925_474_099m;

    public RecordManualCarrierCostCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;

        RuleFor(command => command.CartId)
            .NotEmpty()
            .WithMessage(OrderErrors.InvalidCartId);

        RuleFor(command => command.ActualCarrierCostInToman)
            .Must(amount => amount is >= 0m and <= MaxWholeToman && decimal.Truncate(amount.Value) == amount.Value)
            .WithMessage(OrderErrors.InvalidManualCarrierCost);
    }
}
