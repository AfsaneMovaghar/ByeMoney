using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Domain.Common.Generic;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetActiveCart;

public sealed record GetActiveCartQuery() : IRequest<Result<CartResponse?>>;
