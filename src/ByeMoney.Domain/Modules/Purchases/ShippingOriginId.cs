namespace ByeMoney.Domain.Modules.Purchases;

public readonly record struct ShippingOriginId(Guid Value)
{
    public static ShippingOriginId New() => new(Guid.NewGuid());
    public static ShippingOriginId Empty => new(Guid.Empty);
    public override string ToString() => Value.ToString();
}
