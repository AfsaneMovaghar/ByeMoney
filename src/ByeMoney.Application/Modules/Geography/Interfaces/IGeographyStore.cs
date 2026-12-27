using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;

namespace ByeMoney.Application.Modules.Geography.Interfaces;

public enum GeographySaveResult
{
    Saved,
    DuplicatePostexCode
}

public sealed record GeographyDatasetSnapshot(
    IReadOnlyList<Province> Provinces,
    IReadOnlyList<City> Cities);

public interface IGeographyStore
{
    Task<IReadOnlyList<Province>> GetAllProvincesAsync(CancellationToken ct);

    Task<IReadOnlyList<City>> GetAllCitiesAsync(CancellationToken ct);

    Task<IReadOnlyList<Province>> GetAllProvincesReadOnlyAsync(CancellationToken ct);

    Task<Province?> GetProvinceByIdReadOnlyAsync(ProvinceId provinceId, CancellationToken ct);

    Task<City?> GetCityByIdReadOnlyAsync(CityId cityId, CancellationToken ct);

    Task<IReadOnlyList<City>> GetCitiesByProvinceIdReadOnlyAsync(ProvinceId provinceId, CancellationToken ct);

    Task<IReadOnlyList<City>> GetCitiesByIdsReadOnlyAsync(IReadOnlyCollection<CityId> cityIds, CancellationToken ct);

    Task<IReadOnlyList<Province>> GetProvincesByIdsReadOnlyAsync(IReadOnlyCollection<ProvinceId> provinceIds, CancellationToken ct);

    Task<IReadOnlyList<City>> GetAllCitiesReadOnlyAsync(CancellationToken ct);

    Task<GeographyDatasetSnapshot> GetDatasetSnapshotAsync(CancellationToken ct);

    void AddProvince(Province province);

    void AddCity(City city);

    Task<Result<T>> ExecuteSerializableAsync<T>(
        Func<Task<Result<T>>> operation,
        CancellationToken ct);

    Task<GeographySaveResult> SaveChangesAsync(CancellationToken ct);
}
