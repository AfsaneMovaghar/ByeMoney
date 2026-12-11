using ByeMoney.Application.Modules.Purchases.Reports.DTOs;

namespace ByeMoney.Application.Modules.Purchases.Reports.Interfaces;

public interface IPhysicalOrderMarginsReportReader
{
    Task<PhysicalOrderMarginsReport> GetAsync(PhysicalOrderMarginsFilter filter, CancellationToken ct);
}
