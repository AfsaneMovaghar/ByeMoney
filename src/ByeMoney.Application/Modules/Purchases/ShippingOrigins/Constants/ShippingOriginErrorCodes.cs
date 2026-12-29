namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;

public static class ShippingOriginErrorCodes
{
    public const string OriginNotFound = "ORIGIN_NOT_FOUND";
    public const string OriginAlreadyExists = "ORIGIN_ALREADY_EXISTS";
    public const string RegionNotFound = "REGION_NOT_FOUND";
    public const string RegionAlreadyExists = "REGION_ALREADY_EXISTS";
    public const string RegionInactive = "REGION_INACTIVE";
    public const string RegionHasActiveOrigins = "REGION_HAS_ACTIVE_ORIGINS";
    public const string SenderProfileRequired = "ORIGIN_SENDER_PROFILE_REQUIRED";
    public const string SenderSampleProfile = "ORIGIN_SENDER_SAMPLE_PROFILE";
    public const string ActiveRequiresSenderProfile = "ORIGIN_ACTIVE_REQUIRES_SENDER_PROFILE";
    public const string NoUpdateFields = "NO_UPDATE_FIELDS";
    public const string ConcurrentChange = "SHIPPING_ORIGIN_CONCURRENT_CHANGE";
    public const string OriginSettingNotFound = "ORIGIN_SETTING_NOT_FOUND";
    public const string CityNotFound = "SENDER_CITY_NOT_FOUND";
    public const string CityProvinceMismatch = "SENDER_CITY_PROVINCE_MISMATCH";
    public const string OperatorNotFound = "REGION_OPERATOR_NOT_FOUND";
    public const string OperatorAlreadyAssigned = "REGION_OPERATOR_ALREADY_ASSIGNED";
    public const string OperatorUserNotFound = "REGION_OPERATOR_USER_NOT_FOUND";
    public const string RegionAccessDenied = "REGION_ACCESS_DENIED";
    public const string RegionManagementForbidden = "REGION_MANAGEMENT_FORBIDDEN";
}

public static class ShippingSenderCityMatchStatuses
{
    public const string Matched = "Matched";
    public const string Mismatch = "Mismatch";
    public const string Unmapped = "Unmapped";
}

public static class ShippingOriginSettingImportIssueCodes
{
    public const string SourceInvalid = "SOURCE_INVALID";
    public const string MissingCostMode = "MISSING_COST_MODE";
    public const string InvalidCostMode = "INVALID_COST_MODE";
    public const string FixedAmountRequired = "FIXED_AMOUNT_REQUIRED";
    public const string InvalidFixedAmount = "INVALID_FIXED_AMOUNT";
    public const string InvalidFreeShippingThreshold = "INVALID_FREE_SHIPPING_THRESHOLD";
    public const string MissingPackagingMode = "MISSING_PACKAGING_MODE";
    public const string InvalidPackagingMode = "INVALID_PACKAGING_MODE";
    public const string MissingPackagingAmount = "MISSING_PACKAGING_AMOUNT";
    public const string InvalidPackagingAmount = "INVALID_PACKAGING_AMOUNT";
    public const string MissingCollectionType = "MISSING_COLLECTION_TYPE";
    public const string InvalidCollectionType = "INVALID_COLLECTION_TYPE";
    public const string MissingCourierCode = "MISSING_COURIER_CODE";
    public const string InvalidCourierCode = "INVALID_COURIER_CODE";
    public const string MissingServiceType = "MISSING_SERVICE_TYPE";
    public const string InvalidServiceType = "INVALID_SERVICE_TYPE";
    public const string IncompatibleCourierService = "INCOMPATIBLE_COURIER_SERVICE";
    public const string InvalidOriginId = "INVALID_ORIGIN_ID";
    public const string DuplicateOriginId = "DUPLICATE_ORIGIN_ID";
    public const string OriginNotFound = "ORIGIN_NOT_FOUND";
    public const string ExistingOriginOtherSeller = "EXISTING_ORIGIN_OTHER_SELLER";
    public const string ExistingSettingPreserved = "EXISTING_SETTING_PRESERVED";
}

public static class ShippingOriginSettingImportActions
{
    public const string WouldCreate = "WouldCreate";
    public const string Created = "Created";
    public const string SkippedExisting = "SkippedExisting";
    public const string SkippedInvalid = "SkippedInvalid";
}

public static class ShippingOriginImportIssueCodes
{
    public const string InvalidOriginId = "INVALID_ORIGIN_ID";
    public const string InvalidDisplayName = "INVALID_DISPLAY_NAME";
    public const string DuplicateOriginId = "DUPLICATE_ORIGIN_ID";
    public const string DuplicateRegionMapping = "DUPLICATE_REGION_MAPPING";
    public const string MissingRegionMapping = "MISSING_REGION_MAPPING";
    public const string InvalidRegionCode = "INVALID_REGION_CODE";
    public const string InactiveRegion = "INACTIVE_REGION";
    public const string MissingSenderProfile = "MISSING_SENDER_PROFILE";
    public const string IncompleteSenderProfile = "INCOMPLETE_SENDER_PROFILE";
    public const string InvalidSenderCityId = "INVALID_SENDER_CITY_ID";
    public const string InvalidSenderCoordinates = "INVALID_SENDER_COORDINATES";
    public const string SampleSenderProfile = "SAMPLE_SENDER_PROFILE";
    public const string SenderCityMismatch = "SENDER_CITY_MISMATCH";
    public const string SenderCityNotInGeography = "SENDER_CITY_NOT_IN_GEOGRAPHY";
    public const string SenderCityNameMismatch = "SENDER_CITY_NAME_MISMATCH";
    public const string MissingSourceCity = "MISSING_SOURCE_CITY";
    public const string MissingPickupCoordinates = "MISSING_PICKUP_COORDINATES";
    public const string ExistingOriginPreserved = "EXISTING_ORIGIN_PRESERVED";
    public const string ExistingOriginOtherSeller = "EXISTING_ORIGIN_OTHER_SELLER";
    public const string UnmatchedPostexSender = "UNMATCHED_POSTEX_SENDER";
}

public static class ShippingOriginImportActions
{
    public const string WouldCreateComplete = "WouldCreateComplete";
    public const string WouldCreateIncomplete = "WouldCreateIncomplete";
    public const string CreatedComplete = "CreatedComplete";
    public const string CreatedIncomplete = "CreatedIncomplete";
    public const string SkippedExisting = "SkippedExisting";
    public const string SkippedInvalid = "SkippedInvalid";
}

public static class ShippingOriginImportSeverities
{
    public const string Error = "Error";
    public const string Warning = "Warning";
    public const string Info = "Info";
}
