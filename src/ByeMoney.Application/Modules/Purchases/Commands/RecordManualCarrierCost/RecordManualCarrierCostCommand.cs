using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Commands.RecordManualCarrierCost;

public sealed record RecordManualCarrierCostCommand(Guid CartId, decimal? ActualCarrierCostInToman) : IRequest;
