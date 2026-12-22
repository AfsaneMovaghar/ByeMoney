namespace ByeMoney.Domain.Modules.Geography;

public readonly record struct CityId(Guid Value)
{
    public static CityId New() => new(Guid.NewGuid());
    public static CityId Empty => new(Guid.Empty);
    public override string ToString() => Value.ToString();
}
