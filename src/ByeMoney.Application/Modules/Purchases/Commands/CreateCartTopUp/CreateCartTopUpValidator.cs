using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using FluentValidation;

namespace ByeMoney.Application.Modules.Purchases.Commands.CreateCartTopUp;

public sealed class CreateCartTopUpValidator : AbstractValidator<CreateCartTopUpCommand>
{
    public CreateCartTopUpValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.CartId)
            .NotEmpty()
            .WithMessage(CartErrors.Invalid);

        RuleFor(x => x.ExpectedReservationId)
            .NotEmpty()
            .When(x => x.ExpectedReservationId.HasValue)
            .WithMessage(CartErrors.Invalid);

        RuleFor(x => x.ExpectedTotalInNoor)
            .Must(value => value is null || (value.Value >= 0m && decimal.Truncate(value.Value) == value.Value))
            .WithMessage(CartErrors.Invalid);
    }
}
