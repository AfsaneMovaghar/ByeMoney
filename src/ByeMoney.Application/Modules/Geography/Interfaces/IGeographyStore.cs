using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;

namespace ByeMoney.Application.Modules.Geography.Interfaces;

public enum GeographySaveResult
{
    Saved,
    DuplicatePostexCode
}

public interface IGeographyStore
{
    Task<IReadOnlyList<Province>> GetAllProvincesAsync(CancellationToken ct);

    Task<IReadOnlyList<City>> GetAllCitiesAsync(CancellationToken ct);

    void AddProvince(Province province);

    void AddCity(City city);

    Task<Result<T>> ExecuteSerializableAsync<T>(
        Func<Task<Result<T>>> operation,
        CancellationToken ct);

    Task<GeographySaveResult> SaveChangesAsync(CancellationToken ct);
}
