using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrderCounts;

public sealed record GetAdminOrderCountsQuery(AdminOrderFilter Filter)
    : IRequest<AdminOrderCounts>;
