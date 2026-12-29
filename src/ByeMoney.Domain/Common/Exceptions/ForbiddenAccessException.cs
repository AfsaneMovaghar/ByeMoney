namespace ByeMoney.Domain.Common.Exceptions;

/// <summary>
/// خطای نداشتن دسترسی برای انجام عملیات روی منبع خارج از محدودهٔ مجاز کاربر (HTTP 403).
/// </summary>
public sealed class ForbiddenAccessException : Exception
{
    public string? ErrorCode { get; }

    public ForbiddenAccessException(string message, string? errorCode = null)
        : base(message)
    {
        ErrorCode = errorCode;
    }
}
