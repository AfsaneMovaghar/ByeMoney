using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Geography.Services;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Geography.Commands;

public sealed record SyncGeographyCommand(
    bool DryRun,
    string? ExpectedFingerprint,
    StrapiLocalitySnapshotDto? StrapiSnapshot) : IRequest<Result<SyncGeographyOutcomeDto>>;

public sealed class SyncGeographyCommandValidator : AbstractValidator<SyncGeographyCommand>
{
    public SyncGeographyCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        When(x => !string.IsNullOrWhiteSpace(x.ExpectedFingerprint), () =>
        {
            RuleFor(x => x.ExpectedFingerprint!)
                .Must(IsValidSha256Hex)
                .WithMessage(ApplicationErrors.GeographySync_InvalidFingerprint);
        });
    }

    private static bool IsValidSha256Hex(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length != 64)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            var isHex = (ch >= '0' && ch <= '9') ||
                        (ch >= 'a' && ch <= 'f') ||
                        (ch >= 'A' && ch <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }
}

public sealed class SyncGeographyCommandHandler(
    IPostexLocalityClient postexLocalityClient,
    IGeographyStore geographyStore,
    GeographyReconciliationService reconciliationService)
    : IRequestHandler<SyncGeographyCommand, Result<SyncGeographyOutcomeDto>>
{
    public async Task<Result<SyncGeographyOutcomeDto>> Handle(
        SyncGeographyCommand request,
        CancellationToken ct)
    {
        // دریافت و اعتبارسنجی کامل پاسخ پستکس کاملاً بیرون از تراکنش دیتابیس انجام می‌شود.
        var fetchResult = await postexLocalityClient.FetchAllLocalitiesAsync(ct);

        if (fetchResult.Outcome != PostexLocalityFetchOutcome.Succeeded || fetchResult.Provinces is null)
        {
            return MapFetchFailure(fetchResult.Outcome);
        }

        var incomingProvinces = fetchResult.Provinces;
        var fingerprint = GeographyDatasetFingerprint.Compute(incomingProvinces);

        if (!request.DryRun &&
            !string.IsNullOrWhiteSpace(request.ExpectedFingerprint) &&
            !string.Equals(
                request.ExpectedFingerprint.Trim(),
                fingerprint,
                StringComparison.OrdinalIgnoreCase))
        {
            return Result<SyncGeographyOutcomeDto>.Conflict(
                ApplicationErrors.GeographySync_DatasetChanged,
                GeographySyncErrorCodes.DatasetChanged);
        }

        var reconciliation = request.StrapiSnapshot is null
            ? null
            : reconciliationService.Reconcile(incomingProvinces, request.StrapiSnapshot);

        if (request.DryRun)
        {
            var existingProvinces = await geographyStore.GetAllProvincesAsync(ct);
            var existingCities = await geographyStore.GetAllCitiesAsync(ct);

            var plan = AnalyzeAgainstExisting(incomingProvinces, existingProvinces, existingCities);
            var dryRunReport = new SyncGeographyReportDto(
                DryRun: true,
                Applied: false,
                DatasetFingerprint: fingerprint,
                Provinces: plan.ProvinceCounts,
                Cities: plan.CityCounts,
                Issues: plan.Issues,
                StrapiReconciliation: reconciliation);

            return Result<SyncGeographyOutcomeDto>.Success(
                new SyncGeographyOutcomeDto(
                    IsBlocked: plan.HasBlockingIssues,
                    Report: dryRunReport));
        }

        return await geographyStore.ExecuteSerializableAsync(async () =>
        {
            var existingProvinces = await geographyStore.GetAllProvincesAsync(ct);
            var existingCities = await geographyStore.GetAllCitiesAsync(ct);

            var plan = AnalyzeAgainstExisting(incomingProvinces, existingProvinces, existingCities);
            if (plan.HasBlockingIssues)
            {
                var blockedReport = new SyncGeographyReportDto(
                    DryRun: false,
                    Applied: false,
                    DatasetFingerprint: fingerprint,
                    Provinces: plan.ProvinceCounts,
                    Cities: plan.CityCounts,
                    Issues: plan.Issues,
                    StrapiReconciliation: reconciliation);

                return Result<SyncGeographyOutcomeDto>.Success(
                    new SyncGeographyOutcomeDto(
                        IsBlocked: true,
                        Report: blockedReport));
            }

            ApplyPlan(incomingProvinces, existingProvinces, existingCities);

            var saveResult = await geographyStore.SaveChangesAsync(ct);
            if (saveResult == GeographySaveResult.DuplicatePostexCode)
            {
                return Result<SyncGeographyOutcomeDto>.Conflict(
                    ApplicationErrors.GeographySync_ConcurrentChange,
                    GeographySyncErrorCodes.ConcurrentChange);
            }

            var appliedReport = new SyncGeographyReportDto(
                DryRun: false,
                Applied: true,
                DatasetFingerprint: fingerprint,
                Provinces: plan.ProvinceCounts,
                Cities: plan.CityCounts,
                Issues: plan.Issues,
                StrapiReconciliation: reconciliation);

            return Result<SyncGeographyOutcomeDto>.Success(
                new SyncGeographyOutcomeDto(
                    IsBlocked: false,
                    Report: appliedReport));
        }, ct);
    }

    private void ApplyPlan(
        IReadOnlyList<PostexProvinceDto> incomingProvinces,
        IReadOnlyList<Province> existingProvinces,
        IReadOnlyList<City> existingCities)
    {
        var provinceByCode = existingProvinces.ToDictionary(p => p.PostexCode);
        var cityByCode = existingCities.ToDictionary(c => c.PostexCode);

        foreach (var incomingProvince in incomingProvinces.OrderBy(p => p.PostexCode))
        {
            Province province;
            if (provinceByCode.TryGetValue(incomingProvince.PostexCode, out var existingProvince))
            {
                province = existingProvince;
                if (!string.Equals(existingProvince.Name, incomingProvince.Name, StringComparison.Ordinal))
                {
                    existingProvince.UpdateName(incomingProvince.Name);
                }
            }
            else
            {
                province = Province.Create(
                    ProvinceId.New(),
                    incomingProvince.Name,
                    incomingProvince.PostexCode);
                geographyStore.AddProvince(province);
                provinceByCode[incomingProvince.PostexCode] = province;
            }

            foreach (var incomingCity in incomingProvince.Cities.OrderBy(c => c.PostexCode))
            {
                if (cityByCode.TryGetValue(incomingCity.PostexCode, out var existingCity))
                {
                    if (!string.Equals(existingCity.Name, incomingCity.Name, StringComparison.Ordinal))
                    {
                        existingCity.UpdateName(incomingCity.Name);
                    }
                }
                else
                {
                    var city = City.Create(
                        CityId.New(),
                        province.Id,
                        incomingCity.Name,
                        incomingCity.PostexCode);
                    geographyStore.AddCity(city);
                    cityByCode[incomingCity.PostexCode] = city;
                }
            }
        }
    }

    private static SyncPlan AnalyzeAgainstExisting(
        IReadOnlyList<PostexProvinceDto> incomingProvinces,
        IReadOnlyList<Province> existingProvinces,
        IReadOnlyList<City> existingCities)
    {
        var issues = new List<GeographyIssueDto>();

        var existingProvinceByCode = existingProvinces.ToDictionary(p => p.PostexCode);
        var existingProvinceCodeById = existingProvinces.ToDictionary(p => p.Id, p => p.PostexCode);
        var existingCityByCode = existingCities.ToDictionary(c => c.PostexCode);

        var incomingProvinceByCode = incomingProvinces.ToDictionary(p => p.PostexCode);
        var incomingCityByCode = new Dictionary<int, (PostexCityDto City, int ProvinceCode)>();
        foreach (var province in incomingProvinces)
        {
            foreach (var city in province.Cities)
            {
                incomingCityByCode[city.PostexCode] = (city, province.PostexCode);
            }
        }

        var provinceInserted = 0;
        var provinceUpdated = 0;
        var provinceUnchanged = 0;
        var provinceDiscrepancies = 0;

        var cityInserted = 0;
        var cityUpdated = 0;
        var cityUnchanged = 0;
        var cityDiscrepancies = 0;

        var newProvinces = new List<PostexProvinceDto>();
        foreach (var incomingProvince in incomingProvinces.OrderBy(p => p.PostexCode))
        {
            if (existingProvinceByCode.TryGetValue(incomingProvince.PostexCode, out var existingProvince))
            {
                if (string.Equals(existingProvince.Name, incomingProvince.Name, StringComparison.Ordinal))
                {
                    provinceUnchanged++;
                }
                else
                {
                    provinceUpdated++;
                }
            }
            else
            {
                provinceInserted++;
                newProvinces.Add(incomingProvince);
            }
        }

        var newCities = new List<(PostexCityDto City, int ProvinceCode)>();
        foreach (var incomingCityEntry in incomingCityByCode.Values.OrderBy(c => c.City.PostexCode))
        {
            var incomingCity = incomingCityEntry.City;
            var incomingProvinceCode = incomingCityEntry.ProvinceCode;

            if (existingCityByCode.TryGetValue(incomingCity.PostexCode, out var existingCity))
            {
                var existingProvinceCode = existingProvinceCodeById.GetValueOrDefault(existingCity.ProvinceId);
                if (existingProvinceCode != incomingProvinceCode)
                {
                    cityDiscrepancies++;
                    issues.Add(new GeographyIssueDto(
                        GeographyIssueCodes.CityProvinceMismatch,
                        GeographyEntityTypes.City,
                        incomingCity.PostexCode,
                        incomingCity.Name,
                        incomingProvinceCode,
                        existingProvinceCode,
                        null,
                        "استانِ این شهر با استان ثبت‌شده در بای‌مانی مغایرت دارد؛ تغییر خودکار استان مجاز نیست."));
                    continue;
                }

                if (string.Equals(existingCity.Name, incomingCity.Name, StringComparison.Ordinal))
                {
                    cityUnchanged++;
                }
                else
                {
                    cityUpdated++;
                }
            }
            else
            {
                cityInserted++;
                newCities.Add(incomingCityEntry);
            }
        }

        // تشخیص ناپدید شدن کدهای موجود و تغییر مشکوک کد (صرفاً برای گزارش و توقف، بدون تطبیق خودکار).
        var newProvinceByName = newProvinces
            .GroupBy(p => p.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.PostexCode).First(), StringComparer.Ordinal);

        foreach (var existingProvince in existingProvinces.OrderBy(p => p.PostexCode))
        {
            if (incomingProvinceByCode.ContainsKey(existingProvince.PostexCode))
            {
                continue;
            }

            provinceDiscrepancies++;
            if (newProvinceByName.TryGetValue(existingProvince.Name, out var candidate))
            {
                issues.Add(new GeographyIssueDto(
                    GeographyIssueCodes.SuspiciousProvinceCodeChange,
                    GeographyEntityTypes.Province,
                    existingProvince.PostexCode,
                    existingProvince.Name,
                    null,
                    null,
                    candidate.PostexCode,
                    "کد استان موجود در پاسخ تازه نیست و استان جدیدی با همان نام و کد متفاوت دیده شد."));
            }
            else
            {
                issues.Add(new GeographyIssueDto(
                    GeographyIssueCodes.MissingExistingProvince,
                    GeographyEntityTypes.Province,
                    existingProvince.PostexCode,
                    existingProvince.Name,
                    null,
                    null,
                    null,
                    "استان ثبت‌شده در بای‌مانی در پاسخ تازه وجود ندارد؛ حذف خودکار مجاز نیست."));
            }
        }

        var newCityByProvinceAndName = newCities
            .GroupBy(c => (c.ProvinceCode, c.City.Name))
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.City.PostexCode).First());

        foreach (var existingCity in existingCities.OrderBy(c => c.PostexCode))
        {
            if (incomingCityByCode.ContainsKey(existingCity.PostexCode))
            {
                continue;
            }

            var existingProvinceCode = existingProvinceCodeById.GetValueOrDefault(existingCity.ProvinceId);
            cityDiscrepancies++;

            if (newCityByProvinceAndName.TryGetValue((existingProvinceCode, existingCity.Name), out var candidate))
            {
                issues.Add(new GeographyIssueDto(
                    GeographyIssueCodes.SuspiciousCityCodeChange,
                    GeographyEntityTypes.City,
                    existingCity.PostexCode,
                    existingCity.Name,
                    existingProvinceCode,
                    null,
                    candidate.City.PostexCode,
                    "کد شهر موجود در پاسخ تازه نیست و شهر جدیدی با همان نام و استان و کد متفاوت دیده شد."));
            }
            else
            {
                issues.Add(new GeographyIssueDto(
                    GeographyIssueCodes.MissingExistingCity,
                    GeographyEntityTypes.City,
                    existingCity.PostexCode,
                    existingCity.Name,
                    existingProvinceCode,
                    null,
                    null,
                    "شهر ثبت‌شده در بای‌مانی در پاسخ تازه وجود ندارد؛ حذف خودکار مجاز نیست."));
            }
        }

        return new SyncPlan(
            new GeographyEntitySyncCounts(provinceInserted, provinceUpdated, provinceUnchanged, provinceDiscrepancies),
            new GeographyEntitySyncCounts(cityInserted, cityUpdated, cityUnchanged, cityDiscrepancies),
            issues,
            issues.Count > 0);
    }

    private static Result<SyncGeographyOutcomeDto> MapFetchFailure(PostexLocalityFetchOutcome outcome) =>
        outcome switch
        {
            PostexLocalityFetchOutcome.NotConfigured => Result<SyncGeographyOutcomeDto>.Failure(
                ApplicationErrors.GeographySync_NotConfigured,
                GeographySyncErrorCodes.NotConfigured),
            PostexLocalityFetchOutcome.Timeout => Result<SyncGeographyOutcomeDto>.Failure(
                ApplicationErrors.GeographySync_UpstreamTimeout,
                GeographySyncErrorCodes.UpstreamTimeout),
            PostexLocalityFetchOutcome.InvalidPayload => Result<SyncGeographyOutcomeDto>.Failure(
                ApplicationErrors.GeographySync_InvalidPayload,
                GeographySyncErrorCodes.InvalidPayload),
            _ => Result<SyncGeographyOutcomeDto>.Failure(
                ApplicationErrors.GeographySync_UpstreamFailed,
                GeographySyncErrorCodes.UpstreamFailed)
        };

    private sealed record SyncPlan(
        GeographyEntitySyncCounts ProvinceCounts,
        GeographyEntitySyncCounts CityCounts,
        IReadOnlyList<GeographyIssueDto> Issues,
        bool HasBlockingIssues);
}
