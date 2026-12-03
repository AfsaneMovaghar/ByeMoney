using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Resources;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetActiveCart;

public sealed class GetActiveCartQueryHandler(CartService service, ICurrentUserService currentUser) :
    IRequestHandler<GetActiveCartQuery, CartResponse?>
{
    private Guid Buyer => currentUser.UserId ?? throw new UnauthorizedAccessException(ApplicationErrors.Wallet_UserNotAuthenticated);

    public Task<CartResponse?> Handle(GetActiveCartQuery request, CancellationToken ct) =>
        service.GetActiveAsync(Buyer, ct);
}
