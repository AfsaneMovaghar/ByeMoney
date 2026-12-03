using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetActiveCart;

public sealed record GetActiveCartQuery() : IRequest<CartResponse?>;
