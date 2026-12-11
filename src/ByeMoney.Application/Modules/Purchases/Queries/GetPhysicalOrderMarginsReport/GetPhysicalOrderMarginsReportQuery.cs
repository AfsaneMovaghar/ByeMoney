using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetPhysicalOrderMarginsReport;

public sealed record GetPhysicalOrderMarginsReportQuery(PhysicalOrderMarginsFilter Filter)
    : IRequest<PhysicalOrderMarginsReport>;
