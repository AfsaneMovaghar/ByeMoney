using ByeMoney.Application.Modules.Purchases.Carts.Services;
using Microsoft.Extensions.Logging;

namespace ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;

/// <summary>
/// مدار‌شکن درون‌پردازه‌ای مشترک برای استعلام هزینهٔ پستکس.
/// فقط شکست‌های سراسری سرویس در شمارش قطعی وارد می‌شوند و خطاهای محلی/تجاری مبدأها اثری ندارند.
/// </summary>
public sealed class PostexQuoteCircuitBreaker
{
    public const int OutageStartedEventId = 1001;
    public const int OutageRecoveredEventId = 1002;

    private readonly object _gate = new();
    private readonly PostexOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<PostexQuoteCircuitBreaker>? _logger;

    private CircuitState _state = CircuitState.Closed;
    private int _consecutiveFailures;
    private DateTimeOffset? _openUntilUtc;
    private DateTimeOffset? _outageStartedAtUtc;
    private bool _probeInFlight;
    private bool _outageAlertActive;

    public PostexQuoteCircuitBreaker(
        PostexOptions options,
        TimeProvider? timeProvider = null,
        ILogger<PostexQuoteCircuitBreaker>? logger = null)
    {
        _options = options;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _logger = logger;
    }

    public bool TryAcquire(out bool isProbe)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();

            if (_state == CircuitState.Closed)
            {
                isProbe = false;
                return true;
            }

            if (_state == CircuitState.Open)
            {
                if (_openUntilUtc.HasValue && now < _openUntilUtc.Value)
                {
                    isProbe = false;
                    return false;
                }

                _state = CircuitState.HalfOpen;
                _probeInFlight = true;
                isProbe = true;
                return true;
            }

            // HalfOpen: فقط یک درخواست آزمایشی هم‌زمان مجاز است تا صف انتظار مشتری شکل نگیرد.
            if (_probeInFlight)
            {
                isProbe = false;
                return false;
            }

            _probeInFlight = true;
            isProbe = true;
            return true;
        }
    }

    public void RecordSuccess(bool isProbe)
    {
        DateTimeOffset? recoveredAt = null;
        double outageDurationSeconds = 0;

        lock (_gate)
        {
            if (_state == CircuitState.HalfOpen)
            {
                if (!isProbe)
                {
                    return;
                }

                _state = CircuitState.Closed;
                _probeInFlight = false;
                _openUntilUtc = null;
                _consecutiveFailures = 0;

                if (_outageAlertActive)
                {
                    recoveredAt = _timeProvider.GetUtcNow();
                    if (_outageStartedAtUtc.HasValue)
                    {
                        outageDurationSeconds = Math.Max(0, (recoveredAt.Value - _outageStartedAtUtc.Value).TotalSeconds);
                    }

                    _outageStartedAtUtc = null;
                    _outageAlertActive = false;
                }
            }
            else if (_state == CircuitState.Closed)
            {
                _consecutiveFailures = 0;
            }
        }

        if (recoveredAt.HasValue)
        {
            _logger?.LogInformation(
                new EventId(OutageRecoveredEventId, "PostexQuoteOutageRecovered"),
                "[PostexQuote] Circuit closed after successful probe. RecoveredAtUtc={RecoveredAtUtc} OutageDurationSeconds={OutageDurationSeconds:F1}",
                recoveredAt.Value,
                outageDurationSeconds);
        }
    }

    public void RecordFailure(string? errorCode, bool isProbe)
    {
        var isServiceFailure = ShippingQuoteCalculator.IsFallbackEligibleError(errorCode);
        var threshold = _options.QuoteCircuitFailureThreshold > 0 ? _options.QuoteCircuitFailureThreshold : 3;
        var breakSeconds = _options.QuoteCircuitBreakSeconds > 0 ? _options.QuoteCircuitBreakSeconds : 30;

        DateTimeOffset? outageStartedAt = null;
        var failureCountSnapshot = 0;

        lock (_gate)
        {
            if (!isServiceFailure)
            {
                // خطای ورودی/تجاری یک مبدأ نباید مدار سراسری را باز یا قفل کند.
                if (_state == CircuitState.HalfOpen && isProbe)
                {
                    _probeInFlight = false;
                }

                return;
            }

            var now = _timeProvider.GetUtcNow();

            if (_state == CircuitState.HalfOpen)
            {
                if (!isProbe)
                {
                    return;
                }

                _state = CircuitState.Open;
                _probeInFlight = false;
                _openUntilUtc = now.AddSeconds(breakSeconds);
                return;
            }

            if (_state == CircuitState.Open)
            {
                return;
            }

            _consecutiveFailures++;
            if (_consecutiveFailures >= threshold)
            {
                _state = CircuitState.Open;
                _openUntilUtc = now.AddSeconds(breakSeconds);
                failureCountSnapshot = _consecutiveFailures;

                if (!_outageAlertActive)
                {
                    _outageAlertActive = true;
                    _outageStartedAtUtc = now;
                    outageStartedAt = now;
                }
            }
        }

        if (outageStartedAt.HasValue)
        {
            _logger?.LogError(
                new EventId(OutageStartedEventId, "PostexQuoteOutageStarted"),
                "[PostexQuote] Circuit opened due to consecutive service failures. FailureCode={FailureCode} ConsecutiveFailures={ConsecutiveFailures} BreakSeconds={BreakSeconds} OutageStartedAtUtc={OutageStartedAtUtc}",
                errorCode,
                failureCountSnapshot,
                breakSeconds,
                outageStartedAt.Value);
        }
    }

    public void ReleaseProbeOnCallerCancel(bool isProbe)
    {
        if (!isProbe)
        {
            return;
        }

        lock (_gate)
        {
            if (_state == CircuitState.HalfOpen)
            {
                _probeInFlight = false;
            }
        }
    }

    private enum CircuitState
    {
        Closed,
        Open,
        HalfOpen
    }
}
