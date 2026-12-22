namespace ByeMoney.Domain.Modules.Geography;

public readonly record struct ProvinceId(Guid Value)
{
    public static ProvinceId New() => new(Guid.NewGuid());
    public static ProvinceId Empty => new(Guid.Empty);
    public override string ToString() => Value.ToString();
}
