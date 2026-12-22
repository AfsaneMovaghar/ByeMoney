using ByeMoney.Application.Modules.Geography.DTOs;

namespace ByeMoney.Application.Modules.Geography.Interfaces;

public interface IPostexLocalityClient
{
    bool IsConfigured { get; }

    Task<PostexLocalityFetchResult> FetchAllLocalitiesAsync(CancellationToken ct);
}
