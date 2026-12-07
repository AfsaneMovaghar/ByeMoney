namespace ByeMoney.Domain.Modules.Identity.Permissions;

public static class Permissions
{
    public static class Purchases
    {
        public const string View = "Purchases.View";
        public const string Settle = "Purchases.Settle";
    }

    public static class Noor
    {
        public const string Inject = "Noor.Inject";
        public const string Gift = "Noor.Gift";
        public const string Withdraw = "Noor.Withdraw";
    }

    public static class TopUp
    {
        public const string Review = "TopUp.Review";
    }

    public static class Courses
    {
        public const string Manage = "Courses.Manage";
    }

    public static class Wallet
    {
        public const string View = "Wallet.View";
    }

    public static class Reports
    {
        public const string FinancialView = "Reports.Financial.View";
    }
}

