namespace ByeMoney.Application.Modules.Geography.Constants;

public static class GeographySyncErrorCodes
{
    public const string NotConfigured = "GEOGRAPHY_SYNC_NOT_CONFIGURED";
    public const string UpstreamFailed = "GEOGRAPHY_SYNC_UPSTREAM_FAILED";
    public const string UpstreamTimeout = "GEOGRAPHY_SYNC_UPSTREAM_TIMEOUT";
    public const string InvalidPayload = "GEOGRAPHY_SYNC_INVALID_PAYLOAD";
    public const string Blocked = "GEOGRAPHY_SYNC_BLOCKED";
    public const string DatasetChanged = "GEOGRAPHY_SYNC_DATASET_CHANGED";
    public const string InitialFingerprintRequired = "GEOGRAPHY_SYNC_INITIAL_FINGERPRINT_REQUIRED";
    public const string ConcurrentChange = "GEOGRAPHY_SYNC_CONCURRENT_CHANGE";
}

public static class GeographyReadErrorCodes
{
    public const string ProvinceNotFound = "GEOGRAPHY_PROVINCE_NOT_FOUND";
    public const string InvalidProvinceId = "GEOGRAPHY_INVALID_PROVINCE_ID";
    public const string DatasetEmpty = "GEOGRAPHY_DATASET_EMPTY";
    public const string DatasetInconsistent = "GEOGRAPHY_DATASET_INCONSISTENT";
    public const string ServiceUnauthorized = "SERVICE_UNAUTHORIZED";
}

public static class GeographyIssueCodes
{
    public const string EmptyResponse = "EMPTY_RESPONSE";
    public const string InvalidJson = "INVALID_JSON";
    public const string InvalidRoot = "INVALID_ROOT";
    public const string EmptyProvincesArray = "EMPTY_PROVINCES_ARRAY";
    public const string InvalidProvinceItem = "INVALID_PROVINCE_ITEM";
    public const string InvalidProvinceCode = "INVALID_PROVINCE_CODE";
    public const string InvalidProvinceName = "INVALID_PROVINCE_NAME";
    public const string DuplicateProvinceCode = "DUPLICATE_PROVINCE_CODE";
    public const string MissingCitiesArray = "MISSING_CITIES_ARRAY";
    public const string EmptyCitiesArray = "EMPTY_CITIES_ARRAY";
    public const string InvalidCityItem = "INVALID_CITY_ITEM";
    public const string InvalidCityCode = "INVALID_CITY_CODE";
    public const string InvalidCityName = "INVALID_CITY_NAME";
    public const string DuplicateCityCode = "DUPLICATE_CITY_CODE";
    public const string MissingExistingProvince = "MISSING_EXISTING_PROVINCE";
    public const string MissingExistingCity = "MISSING_EXISTING_CITY";
    public const string CityProvinceMismatch = "CITY_PROVINCE_MISMATCH";
    public const string SuspiciousProvinceCodeChange = "SUSPICIOUS_PROVINCE_CODE_CHANGE";
    public const string SuspiciousCityCodeChange = "SUSPICIOUS_CITY_CODE_CHANGE";
    public const string MissingReferenceProvince = "MISSING_REFERENCE_PROVINCE";
    public const string MissingReferenceCity = "MISSING_REFERENCE_CITY";
}

public static class GeographyEntityTypes
{
    public const string Province = "Province";
    public const string City = "City";
    public const string Payload = "Payload";
}

public static class StrapiReconciliationCategories
{
    public const string Matched = "Matched";
    public const string NameDifference = "NameDifference";
    public const string ProvinceMismatch = "ProvinceMismatch";
    public const string InvalidCode = "InvalidCode";
    public const string DuplicateCode = "DuplicateCode";
    public const string InvalidName = "InvalidName";
    public const string OnlyInByeMoney = "OnlyInByeMoney";
    public const string OnlyInStrapi = "OnlyInStrapi";
    public const string PossibleStaticBootstrapCity = "PossibleStaticBootstrapCity";
    public const string BrokenProvinceRelation = "BrokenProvinceRelation";
}
