using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Wallet;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;

public sealed class ShippingOriginImportService(
    IShippingOriginStore store,
    IPostexLegacyOriginReader postexLegacyReader,
    IGeographyStore geographyStore)
{
    public Task<Result<ImportShippingOriginsReport>> ImportAsync(
        bool dryRun,
        IReadOnlyList<ImportShippingOriginSourceItem> sourceItems,
        IReadOnlyList<ImportOriginRegionMapping>? regionMappings,
        bool useConfiguredPostexSenders,
        CancellationToken ct) =>
        dryRun
            ? ImportCoreAsync(dryRun, sourceItems, regionMappings, useConfiguredPostexSenders, ct)
            : store.ExecuteMutationAsync(
                () => ImportCoreAsync(dryRun, sourceItems, regionMappings, useConfiguredPostexSenders, ct),
                ct);

    private async Task<Result<ImportShippingOriginsReport>> ImportCoreAsync(
        bool dryRun,
        IReadOnlyList<ImportShippingOriginSourceItem> sourceItems,
        IReadOnlyList<ImportOriginRegionMapping>? regionMappings,
        bool useConfiguredPostexSenders,
        CancellationToken ct)
    {
        var sellerId = FinancialScope.TarheElahi;
        var regions = await store.GetRegionsForSellerAsync(sellerId, ct);
        var regionsByCode = regions.ToDictionary(r => r.Code, StringComparer.OrdinalIgnoreCase);

        var configuredSenders = useConfiguredPostexSenders
            ? postexLegacyReader.ReadConfiguredOrigins()
            : new Dictionary<string, LegacyPostexSenderData>(StringComparer.OrdinalIgnoreCase);

        var geographyCities = await geographyStore.GetAllCitiesReadOnlyAsync(ct);
        var geographyCitiesByCode = geographyCities.ToDictionary(c => c.PostexCode);

        var (explicitMappings, duplicateMappingOriginIds) = BuildRegionMappings(regionMappings);
        var sourceDuplicateIds = FindDuplicateOriginIds(sourceItems);

        var normalizedSlugs = sourceItems
            .Select(item => item.OriginId?.Trim())
            .Where(slug => !string.IsNullOrWhiteSpace(slug))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var existingBySlug = new Dictionary<string, ShippingOrigin>(
            await store.GetOriginsBySlugsAsync(normalizedSlugs, ct),
            StringComparer.OrdinalIgnoreCase);
        var seenSourceOriginIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var itemReports = new List<ImportShippingOriginItemReport>(sourceItems.Count);
        var createdCompleteCount = 0;
        var createdIncompleteCount = 0;
        var skippedExistingCount = 0;
        var skippedInvalidCount = 0;
        var hasPendingInserts = false;

        foreach (var item in sourceItems)
        {
            var originId = item.OriginId?.Trim();
            if (!string.IsNullOrEmpty(originId))
            {
                seenSourceOriginIds.Add(originId);
            }

            var report = EvaluateItem(
                item,
                originId,
                sellerId,
                regionsByCode,
                configuredSenders,
                geographyCitiesByCode,
                explicitMappings,
                duplicateMappingOriginIds,
                sourceDuplicateIds,
                existingBySlug,
                dryRun,
                out var originToCreate);

            itemReports.Add(report);

            if (originToCreate is not null && !dryRun)
            {
                store.AddOrigin(originToCreate);
                existingBySlug[originToCreate.OriginId] = originToCreate;
                hasPendingInserts = true;
            }

            switch (report.Action)
            {
                case ShippingOriginImportActions.WouldCreateComplete:
                case ShippingOriginImportActions.CreatedComplete:
                    createdCompleteCount++;
                    break;
                case ShippingOriginImportActions.WouldCreateIncomplete:
                case ShippingOriginImportActions.CreatedIncomplete:
                    createdIncompleteCount++;
                    break;
                case ShippingOriginImportActions.SkippedExisting:
                    skippedExistingCount++;
                    break;
                default:
                    skippedInvalidCount++;
                    break;
            }
        }

        if (hasPendingInserts && !dryRun)
        {
            var saveResult = await store.SaveChangesAsync(ct);
            if (saveResult == ShippingOriginSaveResult.DuplicateOriginId)
            {
                return Result<ImportShippingOriginsReport>.Conflict(
                    ApplicationErrors.ShippingOrigin_AlreadyExists,
                    ShippingOriginErrorCodes.OriginAlreadyExists);
            }
        }

        var unmatchedPostex = BuildUnmatchedPostexReports(configuredSenders, seenSourceOriginIds);

        return Result<ImportShippingOriginsReport>.Success(new ImportShippingOriginsReport(
            DryRun: dryRun,
            TotalSourceItems: sourceItems.Count,
            CreatedCompleteCount: createdCompleteCount,
            CreatedIncompleteCount: createdIncompleteCount,
            SkippedExistingCount: skippedExistingCount,
            SkippedInvalidCount: skippedInvalidCount,
            UnmatchedPostexSenderCount: unmatchedPostex.Count,
            Items: itemReports,
            UnmatchedPostexSenders: unmatchedPostex));
    }

    private static ImportShippingOriginItemReport EvaluateItem(
        ImportShippingOriginSourceItem item,
        string? originId,
        string sellerId,
        IReadOnlyDictionary<string, ShippingRegion> regionsByCode,
        IReadOnlyDictionary<string, LegacyPostexSenderData> configuredSenders,
        IReadOnlyDictionary<int, City> geographyCitiesByCode,
        IReadOnlyDictionary<string, string?> explicitMappings,
        IReadOnlySet<string> duplicateMappingOriginIds,
        IReadOnlySet<string> sourceDuplicateIds,
        IReadOnlyDictionary<string, ShippingOrigin> existingBySlug,
        bool dryRun,
        out ShippingOrigin? originToCreate)
    {
        originToCreate = null;
        var issues = new List<ImportIssueDto>();

        if (!ShippingSlugRule.IsValid(originId))
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.InvalidOriginId,
                ShippingOriginImportSeverities.Error,
                ApplicationErrors.ShippingOrigin_InvalidOriginId));

            return BuildSkippedInvalid(originId, null, issues);
        }

        var validOriginId = originId!;

        if (sourceDuplicateIds.Contains(validOriginId))
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.DuplicateOriginId,
                ShippingOriginImportSeverities.Error,
                ApplicationErrors.ShippingOrigin_ImportDuplicateOrigin));

            return BuildSkippedInvalid(validOriginId, null, issues);
        }

        // اجرای مجدد هرگز رکورد موجود یا ویرایش‌های مدیر را بازنویسی نمی‌کند.
        if (existingBySlug.TryGetValue(validOriginId, out var existing))
        {
            var isOtherSeller = !string.Equals(existing.SellerId, sellerId, StringComparison.Ordinal);
            issues.Add(new ImportIssueDto(
                isOtherSeller
                    ? ShippingOriginImportIssueCodes.ExistingOriginOtherSeller
                    : ShippingOriginImportIssueCodes.ExistingOriginPreserved,
                isOtherSeller
                    ? ShippingOriginImportSeverities.Error
                    : ShippingOriginImportSeverities.Info,
                isOtherSeller
                    ? ApplicationErrors.ShippingOrigin_ImportExistingOtherSeller
                    : ApplicationErrors.ShippingOrigin_ImportExistingPreserved));

            var existingRegionCode = isOtherSeller
                ? null
                : regionsByCode.Values.FirstOrDefault(r => r.Id == existing.RegionId)?.Code;

            return new ImportShippingOriginItemReport(
                OriginId: validOriginId,
                Action: ShippingOriginImportActions.SkippedExisting,
                IsOperationalCandidate: false,
                ResolvedRegionCode: existingRegionCode,
                HasSenderProfile: !isOtherSeller && existing.HasSenderProfile,
                IsActiveResult: !isOtherSeller && existing.IsActive,
                OriginEntityId: isOtherSeller ? null : existing.Id.Value,
                Issues: issues);
        }

        var displayName = item.DisplayName?.Trim();
        if (string.IsNullOrEmpty(displayName) || displayName.Length > ShippingOrigin.DisplayNameMaxLength)
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.InvalidDisplayName,
                ShippingOriginImportSeverities.Error,
                string.IsNullOrEmpty(displayName)
                    ? ApplicationErrors.ShippingOrigin_DisplayNameRequired
                    : ApplicationErrors.ShippingOrigin_DisplayNameTooLong));

            return BuildSkippedInvalid(validOriginId, null, issues);
        }

        var region = ResolveExplicitRegion(
            validOriginId,
            item.RegionCode,
            regionsByCode,
            explicitMappings,
            duplicateMappingOriginIds,
            issues);

        if (region is null)
        {
            return BuildSkippedInvalid(validOriginId, null, issues);
        }

        if (item.CityId is null || item.CityId.Value < 1)
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.MissingSourceCity,
                ShippingOriginImportSeverities.Warning,
                ApplicationErrors.ShippingOrigin_ImportMissingSourceCity));
        }

        var senderData = item.SenderProfile;
        if (senderData is null && configuredSenders.TryGetValue(validOriginId, out var fromPostex))
        {
            senderData = fromPostex;
        }

        ShippingSenderProfile? validSenderProfile = null;
        if (senderData is null)
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.MissingSenderProfile,
                ShippingOriginImportSeverities.Warning,
                ApplicationErrors.ShippingOrigin_ImportMissingSenderProfile));
        }
        else if (item.CityId is >= 1 && senderData.CityId is >= 1 && senderData.CityId.Value != item.CityId.Value)
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.SenderCityMismatch,
                ShippingOriginImportSeverities.Error,
                string.Format(
                    ApplicationErrors.ShippingOrigin_ImportSenderCityMismatch,
                    senderData.CityId.Value,
                    item.CityId.Value)));
        }
        else if (ShippingSenderProfileInspector.TryBuildFromLegacy(senderData, out var built, out var senderIssues, geographyCitiesByCode))
        {
            validSenderProfile = built;
            issues.AddRange(senderIssues);
        }
        else
        {
            issues.AddRange(senderIssues);
        }

        // مبدأها در ورود اولیه غیرفعال ساخته می‌شوند تا مدیر پیش از فعال‌سازی بررسی کند؛
        // مبدأ ناقص در هیچ حالتی نباید فعال شود.
        var entityId = ShippingOriginId.New();
        originToCreate = ShippingOrigin.Create(
            id: entityId,
            originId: validOriginId,
            sellerId: sellerId,
            displayName: displayName,
            region: region,
            senderProfile: validSenderProfile,
            isActive: false);

        var isComplete = validSenderProfile is not null;
        var action = dryRun
            ? (isComplete
                ? ShippingOriginImportActions.WouldCreateComplete
                : ShippingOriginImportActions.WouldCreateIncomplete)
            : (isComplete
                ? ShippingOriginImportActions.CreatedComplete
                : ShippingOriginImportActions.CreatedIncomplete);

        return new ImportShippingOriginItemReport(
            OriginId: validOriginId,
            Action: action,
            IsOperationalCandidate: isComplete,
            ResolvedRegionCode: region.Code,
            HasSenderProfile: isComplete,
            IsActiveResult: false,
            OriginEntityId: dryRun ? null : entityId.Value,
            Issues: issues);
    }

    private static ShippingRegion? ResolveExplicitRegion(
        string originId,
        string? itemRegionCode,
        IReadOnlyDictionary<string, ShippingRegion> regionsByCode,
        IReadOnlyDictionary<string, string?> explicitMappings,
        IReadOnlySet<string> duplicateMappingOriginIds,
        List<ImportIssueDto> issues)
    {
        if (duplicateMappingOriginIds.Contains(originId))
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.DuplicateRegionMapping,
                ShippingOriginImportSeverities.Error,
                ApplicationErrors.ShippingOrigin_ImportDuplicateRegionMapping));
            return null;
        }

        var mappedCode = explicitMappings.TryGetValue(originId, out var fromMap)
            ? fromMap
            : null;
        var inlineCode = itemRegionCode?.Trim();

        if (!string.IsNullOrEmpty(mappedCode) &&
            !string.IsNullOrEmpty(inlineCode) &&
            !string.Equals(mappedCode, inlineCode, StringComparison.OrdinalIgnoreCase))
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.DuplicateRegionMapping,
                ShippingOriginImportSeverities.Error,
                ApplicationErrors.ShippingOrigin_ImportDuplicateRegionMapping));
            return null;
        }

        var resolvedCode = !string.IsNullOrEmpty(mappedCode) ? mappedCode : inlineCode;
        if (string.IsNullOrEmpty(resolvedCode))
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.MissingRegionMapping,
                ShippingOriginImportSeverities.Error,
                ApplicationErrors.ShippingOrigin_ImportMissingRegionMapping));
            return null;
        }

        if (!ShippingSlugRule.IsValid(resolvedCode) || !regionsByCode.TryGetValue(resolvedCode, out var region))
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.InvalidRegionCode,
                ShippingOriginImportSeverities.Error,
                string.Format(ApplicationErrors.ShippingOrigin_ImportRegionUnknown, resolvedCode)));
            return null;
        }

        if (!region.IsActive)
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.InactiveRegion,
                ShippingOriginImportSeverities.Error,
                string.Format(ApplicationErrors.ShippingOrigin_ImportRegionInactive, region.Code)));
            return null;
        }

        return region;
    }

    private static (Dictionary<string, string?> Mappings, HashSet<string> Duplicates) BuildRegionMappings(
        IReadOnlyList<ImportOriginRegionMapping>? regionMappings)
    {
        var mappings = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (regionMappings is null)
        {
            return (mappings, duplicates);
        }

        foreach (var entry in regionMappings)
        {
            var originId = entry.OriginId?.Trim();
            if (string.IsNullOrEmpty(originId))
            {
                continue;
            }

            if (mappings.ContainsKey(originId))
            {
                duplicates.Add(originId);
                continue;
            }

            mappings[originId] = entry.RegionCode?.Trim();
        }

        return (mappings, duplicates);
    }

    private static HashSet<string> FindDuplicateOriginIds(
        IReadOnlyList<ImportShippingOriginSourceItem> sourceItems)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var duplicates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in sourceItems)
        {
            var originId = item.OriginId?.Trim();
            if (string.IsNullOrEmpty(originId))
            {
                continue;
            }

            if (!seen.Add(originId))
            {
                duplicates.Add(originId);
            }
        }

        return duplicates;
    }

    private static List<UnmatchedPostexSenderReport> BuildUnmatchedPostexReports(
        IReadOnlyDictionary<string, LegacyPostexSenderData> configuredSenders,
        IReadOnlySet<string> seenSourceOriginIds)
    {
        var unmatched = new List<UnmatchedPostexSenderReport>();

        foreach (var (originId, data) in configuredSenders.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (seenSourceOriginIds.Contains(originId))
            {
                continue;
            }

            var isSample = ShippingSenderProfileInspector.IsSampleProfile(
                data.MobileNo,
                data.TelephoneNo,
                data.Address,
                data.CityName);

            var issues = new List<ImportIssueDto>
            {
                new(
                    ShippingOriginImportIssueCodes.UnmatchedPostexSender,
                    ShippingOriginImportSeverities.Warning,
                    ApplicationErrors.ShippingOrigin_ImportUnmatchedPostexSender)
            };

            if (isSample)
            {
                issues.Add(new ImportIssueDto(
                    ShippingOriginImportIssueCodes.SampleSenderProfile,
                    ShippingOriginImportSeverities.Warning,
                    ApplicationErrors.ShippingOrigin_SenderSampleProfile));
            }

            if (!ShippingSenderProfileInspector.AreCoordinatesValid(data.Lat, data.Lon))
            {
                issues.Add(new ImportIssueDto(
                    ShippingOriginImportIssueCodes.InvalidSenderCoordinates,
                    ShippingOriginImportSeverities.Error,
                    ApplicationErrors.ShippingOrigin_SenderCoordinatesInvalid));
            }

            unmatched.Add(new UnmatchedPostexSenderReport(
                OriginId: originId,
                CityId: data.CityId,
                CityName: data.CityName,
                IsSampleProfile: isSample,
                Issues: issues));
        }

        return unmatched;
    }

    private static ImportShippingOriginItemReport BuildSkippedInvalid(
        string? originId,
        string? regionCode,
        IReadOnlyList<ImportIssueDto> issues) =>
        new(
            OriginId: originId,
            Action: ShippingOriginImportActions.SkippedInvalid,
            IsOperationalCandidate: false,
            ResolvedRegionCode: regionCode,
            HasSenderProfile: false,
            IsActiveResult: false,
            OriginEntityId: null,
            Issues: issues);
}
