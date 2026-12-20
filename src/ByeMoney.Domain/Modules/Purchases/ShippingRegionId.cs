namespace ByeMoney.Domain.Modules.Purchases;

public readonly record struct ShippingRegionId(Guid Value)
{
    public static ShippingRegionId New() => new(Guid.NewGuid());
    public static ShippingRegionId Empty => new(Guid.Empty);
    public override string ToString() => Value.ToString();
}
