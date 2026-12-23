namespace ByeMoney.Application.Modules.Geography.DTOs;

public sealed record GeographyProvinceDto(
    Guid Id,
    int PostexCode,
    string Name);

public sealed record GeographyCityDto(
    Guid Id,
    Guid ProvinceId,
    int ProvincePostexCode,
    int PostexCode,
    string Name);

public sealed record GeographyDatasetDto(
    string SchemaVersion,
    DateTime GeneratedAtUtc,
    string DatasetFingerprint,
    int ProvinceCount,
    int CityCount,
    IReadOnlyList<GeographyProvinceDto> Provinces,
    IReadOnlyList<GeographyCityDto> Cities);
