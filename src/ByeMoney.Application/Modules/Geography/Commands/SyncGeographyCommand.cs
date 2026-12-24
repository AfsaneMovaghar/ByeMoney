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
    StrapiLocalitySnapshotDto? StrapiSnapshot,
    GeographyReferenceCodesDto? ReferenceCodes = null) : IRequest<Result<SyncGeographyOutcomeDto>>;

public sealed class SyncGeographyCommandValidator : AbstractValidator<SyncGeographyCommand>
{
    public SyncGeographyCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        When(x => !string.IsNullOrWhiteSpace(x.ExpectedFingerprint), () =>
        {
            RuleFor(x => x.ExpectedFingerprint!)
                .Must(GeographyValidationHelper.IsValidSha256Hex)
                .WithMessage(ApplicationErrors.GeographySync_InvalidFingerprint);
        });

        When(x => x.ReferenceCodes?.ProvinceCodes is not null, () =>
        {
            RuleFor(x => x.ReferenceCodes!.ProvinceCodes!)
                .Must(codes => codes.All(c => c >= 1))
                .WithMessage(ApplicationErrors.GeographySync_InvalidReferenceCode)
                .Must(codes => codes.Distinct().Count() == codes.Count)
                .WithMessage(ApplicationErrors.GeographySync_DuplicateReferenceCode);
        });

        When(x => x.ReferenceCodes?.CityCodes is not null, () =>
        {
            RuleFor(x => x.ReferenceCodes!.CityCodes!)
                .Must(codes => codes.All(c => c >= 1))
                .WithMessage(ApplicationErrors.GeographySync_InvalidReferenceCode)
                .Must(codes => codes.Distinct().Count() == codes.Count)
                .WithMessage(ApplicationErrors.GeographySync_DuplicateReferenceCode);
        });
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
        var normalizedExpectedFingerprint = string.IsNullOrWhiteSpace(request.ExpectedFingerprint)
            ? null
            : request.ExpectedFingerprint.Trim();

        // برای جلوگیری از بازنویسی دادهٔ تازه با پاسخ دیررس پستکس در اجرای هم‌زمان،
        // پیش از تماس خارجی یک snapshot سازگار (بدون قفل نوشتن) گرفته می‌شود.
        GeographyDatasetSnapshot? preFetchSnapshot = request.DryRun
            ? null
            : await geographyStore.GetDatasetSnapshotAsync(ct);

        if (preFetchSnapshot is not null &&
            preFetchSnapshot.Provinces.Count == 0 &&
            preFetchSnapshot.Cities.Count == 0 &&
            normalizedExpectedFingerprint is null)
        {
            return Result<SyncGeographyOutcomeDto>.Conflict(
                ApplicationErrors.GeographySync_InitialFingerprintRequired,
                GeographySyncErrorCodes.InitialFingerprintRequired);
        }

        // دریافت و اعتبارسنجی کامل پاسخ پستکس کاملاً بیرون از تراکنش دیتابیس انجام می‌شود.
        var fetchResult = await postexLocalityClient.FetchAllLocalitiesAsync(ct);

        if (fetchResult.Outcome != PostexLocalityFetchOutcome.Succeeded || fetchResult.Provinces is null)
        {
            return MapFetchFailure(fetchResult);
        }

        var incomingProvinces = fetchResult.Provinces;
        var fingerprint = GeographyDatasetFingerprint.Compute(incomingProvinces);

        var reconciliation = request.StrapiSnapshot is null
            ? null
            : reconciliationService.Reconcile(incomingProvinces, request.StrapiSnapshot);
        var referenceCodes = MergeReferenceCodes(request.ReferenceCodes, request.StrapiSnapshot);

        if (request.DryRun)
        {
            var snapshot = await geographyStore.GetDatasetSnapshotAsync(ct);
            var plan = AnalyzeAgainstExisting(
                incomingProvinces,
                snapshot.Provinces,
                snapshot.Cities,
                referenceCodes);

            var dryRunReport = new SyncGeographyReportDto(
                DryRun: true,
                Applied: false,
                DatasetFingerprint: fingerprint,
                Provinces: plan.ProvinceCounts,
                Cities: plan.CityCounts,
                Issues: plan.Issues,
                StrapiReconciliation: reconciliation,
                ResolvedDuplicates: fetchResult.ResolvedDuplicates);

            return Result<SyncGeographyOutcomeDto>.Success(
                new SyncGeographyOutcomeDto(
                    IsBlocked: plan.HasBlockingIssues,
                    Report: dryRunReport));
        }

        if (normalizedExpectedFingerprint is not null &&
            !string.Equals(normalizedExpectedFingerprint, fingerprint, StringComparison.OrdinalIgnoreCase))
        {
            return Result<SyncGeographyOutcomeDto>.Conflict(
                ApplicationErrors.GeographySync_DatasetChanged,
                GeographySyncErrorCodes.DatasetChanged);
        }

        return await geographyStore.ExecuteSerializableAsync(async () =>
        {
            var existingProvinces = await geographyStore.GetAllProvincesAsync(ct);
            var existingCities = await geographyStore.GetAllCitiesAsync(ct);

            // اگر مجموعهٔ ذخیره‌شده حین دریافت اطلاعات از پستکس تغییر کرده باشد، عملیات با تعارض متوقف می‌شود.
            if (!SnapshotsEqual(preFetchSnapshot!, existingProvinces, existingCities))
            {
                return Result<SyncGeographyOutcomeDto>.Conflict(
                    ApplicationErrors.GeographySync_ConcurrentChange,
                    GeographySyncErrorCodes.ConcurrentChange);
            }

            if (existingProvinces.Count == 0 &&
                existingCities.Count == 0 &&
                normalizedExpectedFingerprint is null)
            {
                return Result<SyncGeographyOutcomeDto>.Conflict(
                    ApplicationErrors.GeographySync_InitialFingerprintRequired,
                    GeographySyncErrorCodes.InitialFingerprintRequired);
            }

            var plan = AnalyzeAgainstExisting(
                incomingProvinces,
                existingProvinces,
                existingCities,
                referenceCodes);

            if (plan.HasBlockingIssues)
            {
                var blockedReport = new SyncGeographyReportDto(
                    DryRun: false,
                    Applied: false,
                    DatasetFingerprint: fingerprint,
                    Provinces: plan.ProvinceCounts,
                    Cities: plan.CityCounts,
                    Issues: plan.Issues,
                    StrapiReconciliation: reconciliation,
                    ResolvedDuplicates: fetchResult.ResolvedDuplicates);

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
                StrapiReconciliation: reconciliation,
                ResolvedDuplicates: fetchResult.ResolvedDuplicates);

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

    private static GeographyReferenceCodesDto? MergeReferenceCodes(
        GeographyReferenceCodesDto? referenceCodes,
        StrapiLocalitySnapshotDto? strapiSnapshot)
    {
        if (strapiSnapshot is null)
        {
            return referenceCodes;
        }

        // هر کد معتبر snapshot نیز مرجع پوشش است؛ کدهای نامعتبر در گزارش تطبیق باقی می‌مانند.
        var provinceCodes = new HashSet<int>(referenceCodes?.ProvinceCodes ?? []);
        var cityCodes = new HashSet<int>(referenceCodes?.CityCodes ?? []);

        foreach (var province in strapiSnapshot.Provinces ?? [])
        {
            if (GeographyValidationHelper.TryReadStrictPositiveInt(province?.ExternalId, out var code))
            {
                provinceCodes.Add(code);
            }
        }

        foreach (var city in strapiSnapshot.Cities ?? [])
        {
            if (GeographyValidationHelper.TryReadStrictPositiveInt(city?.ExternalId, out var code))
            {
                cityCodes.Add(code);
            }
        }

        return new GeographyReferenceCodesDto(provinceCodes.ToArray(), cityCodes.ToArray());
    }

    private static SyncPlan AnalyzeAgainstExisting(
        IReadOnlyList<PostexProvinceDto> incomingProvinces,
        IReadOnlyList<Province> existingProvinces,
        IReadOnlyList<City> existingCities,
        GeographyReferenceCodesDto? referenceCodes)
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

        if (referenceCodes?.ProvinceCodes is not null)
        {
            foreach (var refProvinceCode in referenceCodes.ProvinceCodes.OrderBy(c => c))
            {
                if (!incomingProvinceByCode.ContainsKey(refProvinceCode))
                {
                    provinceDiscrepancies++;
                    issues.Add(new GeographyIssueDto(
                        GeographyIssueCodes.MissingReferenceProvince,
                        GeographyEntityTypes.Province,
                        refProvinceCode,
                        null,
                        null,
                        null,
                        null,
                        ApplicationErrors.GeographySync_MissingReferenceProvince));
                }
            }
        }

        if (referenceCodes?.CityCodes is not null)
        {
            foreach (var refCityCode in referenceCodes.CityCodes.OrderBy(c => c))
            {
                if (!incomingCityByCode.ContainsKey(refCityCode))
                {
                    cityDiscrepancies++;
                    issues.Add(new GeographyIssueDto(
                        GeographyIssueCodes.MissingReferenceCity,
                        GeographyEntityTypes.City,
                        refCityCode,
                        null,
                        null,
                        null,
                        null,
                        ApplicationErrors.GeographySync_MissingReferenceCity));
                }
            }
        }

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
                        ApplicationErrors.GeographySync_CityProvinceMismatch));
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
                    ApplicationErrors.GeographySync_SuspiciousProvinceCodeChange));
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
                    ApplicationErrors.GeographySync_MissingExistingProvince));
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
                    ApplicationErrors.GeographySync_SuspiciousCityCodeChange));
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
                    ApplicationErrors.GeographySync_MissingExistingCity));
            }
        }

        return new SyncPlan(
            new GeographyEntitySyncCounts(provinceInserted, provinceUpdated, provinceUnchanged, provinceDiscrepancies),
            new GeographyEntitySyncCounts(cityInserted, cityUpdated, cityUnchanged, cityDiscrepancies),
            issues,
            issues.Count > 0);
    }

    private static bool SnapshotsEqual(
        GeographyDatasetSnapshot before,
        IReadOnlyList<Province> currentProvinces,
        IReadOnlyList<City> currentCities)
    {
        if (before.Provinces.Count != currentProvinces.Count ||
            before.Cities.Count != currentCities.Count)
        {
            return false;
        }

        var beforeProvinces = before.Provinces.OrderBy(p => p.Id.Value).ToArray();
        var afterProvinces = currentProvinces.OrderBy(p => p.Id.Value).ToArray();
        for (var i = 0; i < beforeProvinces.Length; i++)
        {
            if (beforeProvinces[i].Id != afterProvinces[i].Id ||
                beforeProvinces[i].PostexCode != afterProvinces[i].PostexCode ||
                !string.Equals(beforeProvinces[i].Name, afterProvinces[i].Name, StringComparison.Ordinal))
            {
                return false;
            }
        }

        var beforeCities = before.Cities.OrderBy(c => c.Id.Value).ToArray();
        var afterCities = currentCities.OrderBy(c => c.Id.Value).ToArray();
        for (var i = 0; i < beforeCities.Length; i++)
        {
            if (beforeCities[i].Id != afterCities[i].Id ||
                beforeCities[i].ProvinceId != afterCities[i].ProvinceId ||
                beforeCities[i].PostexCode != afterCities[i].PostexCode ||
                !string.Equals(beforeCities[i].Name, afterCities[i].Name, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static Result<SyncGeographyOutcomeDto> MapFetchFailure(PostexLocalityFetchResult fetchResult)
    {
        if (fetchResult.Outcome == PostexLocalityFetchOutcome.InvalidPayload)
        {
            // جزئیات ساختاریافته و امن پارسر از طریق Report (بدون افشای بدنهٔ خام یا کلید) منتقل می‌شوند.
            var failureReport = new SyncGeographyReportDto(
                DryRun: true,
                Applied: false,
                DatasetFingerprint: string.Empty,
                Provinces: new GeographyEntitySyncCounts(0, 0, 0, 0),
                Cities: new GeographyEntitySyncCounts(0, 0, 0, 0),
                Issues: fetchResult.Issues,
                StrapiReconciliation: null);

            return Result<SyncGeographyOutcomeDto>.Success(
                new SyncGeographyOutcomeDto(
                    IsBlocked: false,
                    Report: failureReport,
                    FailureErrorCode: GeographySyncErrorCodes.InvalidPayload,
                    FailureMessage: ApplicationErrors.GeographySync_InvalidPayload));
        }

        return fetchResult.Outcome switch
        {
            PostexLocalityFetchOutcome.NotConfigured => Result<SyncGeographyOutcomeDto>.Failure(
                ApplicationErrors.GeographySync_NotConfigured,
                GeographySyncErrorCodes.NotConfigured),
            PostexLocalityFetchOutcome.Timeout => Result<SyncGeographyOutcomeDto>.Failure(
                ApplicationErrors.GeographySync_UpstreamTimeout,
                GeographySyncErrorCodes.UpstreamTimeout),
            _ => Result<SyncGeographyOutcomeDto>.Failure(
                ApplicationErrors.GeographySync_UpstreamFailed,
                GeographySyncErrorCodes.UpstreamFailed)
        };
    }

    private sealed record SyncPlan(
        GeographyEntitySyncCounts ProvinceCounts,
        GeographyEntitySyncCounts CityCounts,
        IReadOnlyList<GeographyIssueDto> Issues,
        bool HasBlockingIssues);
}
