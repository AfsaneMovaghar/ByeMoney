using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;

/// <summary>
/// انتقال یک‌باره و تکرارپذیر تنظیمات فعلی ارسال Strapi برای مبدأهای فاقد تنظیمات.
/// تنظیمات موجود یا ویرایش‌شدهٔ مدیر هرگز بازنویسی نمی‌شوند و وضعیت فعال‌بودن مبدأ تغییر نمی‌کند.
/// </summary>
public sealed class ShippingOriginSettingImportService(IShippingOriginStore store)
{
    public Task<Result<ImportShippingOriginSettingsReport>> ImportAsync(
        bool dryRun,
        LegacyStrapiShippingSettingSource source,
        IReadOnlyList<string>? originIds,
        CancellationToken ct)
    {
        var sourceIsValid = ShippingOriginSettingParser.TryParseLegacySource(
            source,
            out var parsedSource,
            out var sourceIssues);

        // در صورت نامعتبر بودن منبع، حتی در اجرای واقعی از بازکردن تراکنش نوشتن غیرضروری جلوگیری می‌شود.
        return dryRun || !sourceIsValid
            ? ImportCoreAsync(dryRun, sourceIsValid, parsedSource, sourceIssues, originIds, ct)
            : store.ExecuteMutationAsync(
                () => ImportCoreAsync(dryRun, sourceIsValid, parsedSource, sourceIssues, originIds, ct),
                ct);
    }

    private async Task<Result<ImportShippingOriginSettingsReport>> ImportCoreAsync(
        bool dryRun,
        bool sourceIsValid,
        ParsedShippingOriginSettingValues? parsedSource,
        IReadOnlyList<ImportIssueDto> sourceIssues,
        IReadOnlyList<string>? originIds,
        CancellationToken ct)
    {
        var sellerId = FinancialScope.TarheElahi;

        var regions = await store.GetRegionsForSellerAsync(sellerId, ct);
        var regionCodesById = regions.ToDictionary(r => r.Id, r => r.Code);

        var hasExplicitOriginFilter = originIds is { Count: > 0 };
        var targetItems = await ResolveTargetOriginsAsync(sellerId, originIds, hasExplicitOriginFilter, ct);

        var resolvedOriginIds = targetItems
            .Where(item => item.Origin is not null && item.IsOwnedBySeller)
            .Select(item => item.Origin!.Id)
            .Distinct()
            .ToArray();

        var existingSettings = await store.GetOriginSettingsByIdsAsync(resolvedOriginIds, ct);

        var itemReports = new List<ImportShippingOriginSettingItemReport>(targetItems.Count);
        var createdCount = 0;
        var skippedExistingCount = 0;
        var skippedInvalidCount = 0;
        var hasPendingInserts = false;

        foreach (var target in targetItems)
        {
            if (target.ValidationIssue is not null)
            {
                skippedInvalidCount++;
                itemReports.Add(new ImportShippingOriginSettingItemReport(
                    OriginId: target.RawOriginId,
                    OriginEntityId: null,
                    RegionCode: null,
                    IsOriginActive: null,
                    Action: ShippingOriginSettingImportActions.SkippedInvalid,
                    Issues: [target.ValidationIssue]));
                continue;
            }

            var origin = target.Origin!;
            var regionCode = origin.RegionId.HasValue
                && regionCodesById.TryGetValue(origin.RegionId.Value, out var code)
                ? code
                : null;

            if (!sourceIsValid)
            {
                skippedInvalidCount++;
                itemReports.Add(new ImportShippingOriginSettingItemReport(
                    OriginId: origin.OriginId,
                    OriginEntityId: origin.Id.Value,
                    RegionCode: regionCode,
                    IsOriginActive: origin.IsActive,
                    Action: ShippingOriginSettingImportActions.SkippedInvalid,
                    Issues:
                    [
                        new ImportIssueDto(
                            ShippingOriginSettingImportIssueCodes.SourceInvalid,
                            ShippingOriginImportSeverities.Error,
                            ApplicationErrors.ShippingOriginSetting_ImportSourceInvalid)
                    ]));
                continue;
            }

            // اجرای مجدد هرگز تنظیمات موجود یا ویرایش‌شدهٔ مدیر را بازنویسی نمی‌کند.
            if (existingSettings.ContainsKey(origin.Id))
            {
                skippedExistingCount++;
                itemReports.Add(new ImportShippingOriginSettingItemReport(
                    OriginId: origin.OriginId,
                    OriginEntityId: origin.Id.Value,
                    RegionCode: regionCode,
                    IsOriginActive: origin.IsActive,
                    Action: ShippingOriginSettingImportActions.SkippedExisting,
                    Issues:
                    [
                        new ImportIssueDto(
                            ShippingOriginSettingImportIssueCodes.ExistingSettingPreserved,
                            ShippingOriginImportSeverities.Info,
                            ApplicationErrors.ShippingOriginSetting_ImportExistingPreserved)
                    ]));
                continue;
            }

            if (!dryRun)
            {
                var setting = ShippingOriginSetting.Create(
                    shippingOriginId: origin.Id,
                    costMode: parsedSource!.CostMode,
                    fixedAmountInNoor: parsedSource.FixedAmountInNoor,
                    packagingMode: parsedSource.PackagingMode,
                    collectionType: parsedSource.CollectionType,
                    courierCode: parsedSource.CourierCode,
                    serviceType: parsedSource.ServiceType,
                    freeShippingThresholdInNoor: parsedSource.FreeShippingThresholdInNoor,
                    packagingAmountInNoor: parsedSource.PackagingAmountInNoor);

                store.AddOriginSetting(setting);
                hasPendingInserts = true;
            }

            createdCount++;
            itemReports.Add(new ImportShippingOriginSettingItemReport(
                OriginId: origin.OriginId,
                OriginEntityId: origin.Id.Value,
                RegionCode: regionCode,
                IsOriginActive: origin.IsActive,
                Action: dryRun
                    ? ShippingOriginSettingImportActions.WouldCreate
                    : ShippingOriginSettingImportActions.Created,
                Issues: []));
        }

        if (sourceIsValid && hasPendingInserts && !dryRun)
        {
            var saveResult = await store.SaveChangesAsync(ct);
            if (saveResult == ShippingOriginSaveResult.DuplicateOriginSetting)
            {
                return Result<ImportShippingOriginSettingsReport>.Conflict(
                    ApplicationErrors.ShippingOrigin_ConcurrentChange,
                    ShippingOriginErrorCodes.ConcurrentChange);
            }
        }

        return Result<ImportShippingOriginSettingsReport>.Success(new ImportShippingOriginSettingsReport(
            DryRun: dryRun,
            SourceIsValid: sourceIsValid,
            ResolvedSource: sourceIsValid ? parsedSource!.ToPreview() : null,
            SourceIssues: sourceIssues,
            TotalTargetOrigins: targetItems.Count,
            CreatedCount: createdCount,
            SkippedExistingCount: skippedExistingCount,
            SkippedInvalidCount: skippedInvalidCount,
            Items: itemReports));
    }

    private async Task<List<TargetOriginEvaluation>> ResolveTargetOriginsAsync(
        string sellerId,
        IReadOnlyList<string>? originIds,
        bool hasExplicitOriginFilter,
        CancellationToken ct)
    {
        if (!hasExplicitOriginFilter)
        {
            var allOrigins = await store.GetOriginsForSellerAsync(
                sellerId,
                regionId: null,
                isActive: null,
                ct: ct);

            return allOrigins
                .Select(origin => new TargetOriginEvaluation(
                    RawOriginId: origin.OriginId,
                    Origin: origin,
                    IsOwnedBySeller: true,
                    ValidationIssue: null))
                .ToList();
        }

        var normalizedInput = originIds!
            .Select(id => id?.Trim())
            .ToArray();

        var validSlugs = normalizedInput
            .Where(ShippingSlugRule.IsValid)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var existingBySlug = await store.GetOriginsBySlugsAsync(validSlugs, ct);

        var duplicateSlugs = FindDuplicates(normalizedInput);
        var result = new List<TargetOriginEvaluation>(normalizedInput.Length);

        foreach (var rawId in normalizedInput)
        {
            if (!ShippingSlugRule.IsValid(rawId))
            {
                result.Add(new TargetOriginEvaluation(
                    RawOriginId: rawId,
                    Origin: null,
                    IsOwnedBySeller: false,
                    ValidationIssue: new ImportIssueDto(
                        ShippingOriginSettingImportIssueCodes.InvalidOriginId,
                        ShippingOriginImportSeverities.Error,
                        ApplicationErrors.ShippingOrigin_InvalidOriginId)));
                continue;
            }

            var slug = rawId!;
            if (duplicateSlugs.Contains(slug))
            {
                result.Add(new TargetOriginEvaluation(
                    RawOriginId: slug,
                    Origin: null,
                    IsOwnedBySeller: false,
                    ValidationIssue: new ImportIssueDto(
                        ShippingOriginSettingImportIssueCodes.DuplicateOriginId,
                        ShippingOriginImportSeverities.Error,
                        ApplicationErrors.ShippingOriginSetting_ImportDuplicateOrigin)));
                continue;
            }

            if (!existingBySlug.TryGetValue(slug, out var origin))
            {
                result.Add(new TargetOriginEvaluation(
                    RawOriginId: slug,
                    Origin: null,
                    IsOwnedBySeller: false,
                    ValidationIssue: new ImportIssueDto(
                        ShippingOriginSettingImportIssueCodes.OriginNotFound,
                        ShippingOriginImportSeverities.Error,
                        ApplicationErrors.ShippingOrigin_NotFound)));
                continue;
            }

            if (!string.Equals(origin.SellerId, sellerId, StringComparison.Ordinal))
            {
                result.Add(new TargetOriginEvaluation(
                    RawOriginId: slug,
                    Origin: null,
                    IsOwnedBySeller: false,
                    ValidationIssue: new ImportIssueDto(
                        ShippingOriginSettingImportIssueCodes.ExistingOriginOtherSeller,
                        ShippingOriginImportSeverities.Error,
                        ApplicationErrors.ShippingOrigin_ImportExistingOtherSeller)));
                continue;
            }

            result.Add(new TargetOriginEvaluation(
                RawOriginId: slug,
                Origin: origin,
                IsOwnedBySeller: true,
                ValidationIssue: null));
        }

        return result;
    }

    private static HashSet<string> FindDuplicates(IReadOnlyList<string?> normalizedIds)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in normalizedIds)
        {
            if (string.IsNullOrEmpty(id))
            {
                continue;
            }

            if (!seen.Add(id))
            {
                duplicates.Add(id);
            }
        }

        return duplicates;
    }

    private sealed record TargetOriginEvaluation(
        string? RawOriginId,
        ShippingOrigin? Origin,
        bool IsOwnedBySeller,
        ImportIssueDto? ValidationIssue);
}
