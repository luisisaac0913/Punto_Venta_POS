using System;
using System.Diagnostics;
using System.Net.Http;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Punto_de_Venta.Servicios
{
    public sealed class TelemetryService : IDisposable
    {
        private const string ProductionBaseUrl = "https://chipandchapa-d5bsach3emeka6h0.mexicocentral-01.azurewebsites.net";
        private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromMinutes(5);
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly Func<string> _rawHwidProvider;
        private readonly Func<bool> _isPremiumProvider;
        private readonly string _telemetryEndpointUrl;
        private readonly HttpClient _httpClient;
        private readonly Stopwatch _sessionStopwatch = new();
        private readonly object _lifecycleLock = new();

        private CancellationTokenSource? _cts;
        private Task? _heartbeatTask;
        private bool _started;
        private bool _disposed;

        public string HwidHash { get; }
        public string AppVersion { get; }

        public TelemetryService(
            Func<string> rawHwidProvider,
            Func<bool> isPremiumProvider,
            string? baseUrl = null,
            HttpMessageHandler? handler = null)
        {
            _rawHwidProvider = rawHwidProvider ?? throw new ArgumentNullException(nameof(rawHwidProvider));
            _isPremiumProvider = isPremiumProvider ?? throw new ArgumentNullException(nameof(isPremiumProvider));

            string resolvedBase = string.IsNullOrWhiteSpace(baseUrl)
                ? ResolveDefaultBaseUrl()
                : baseUrl.TrimEnd('/');
            _telemetryEndpointUrl = $"{resolvedBase}/api/telemetry";

            string rawHwid = string.Empty;
            try
            {
                rawHwid = _rawHwidProvider() ?? string.Empty;
            }
            catch
            {
                rawHwid = string.Empty;
            }

            HwidHash = ComputeHwidHash(rawHwid);
            AppVersion = ResolveAppVersion();

            HttpMessageHandler effectiveHandler = handler ?? new SocketsHttpHandler
            {
                UseProxy = false,
                Proxy = null
            };

            _httpClient = new HttpClient(effectiveHandler)
            {
                Timeout = TimeSpan.FromSeconds(3)
            };
            _httpClient.DefaultRequestHeaders.Add("Accept", "application/json");
        }

        public static string ComputeHwidHash(string rawHwid)
        {
            byte[] inputBytes = Encoding.UTF8.GetBytes("chipandchapa:" + (rawHwid ?? string.Empty));
            byte[] hashBytes = SHA256.HashData(inputBytes);
            string hex = Convert.ToHexString(hashBytes).ToLowerInvariant();
            return hex.Length >= 24 ? hex[..24] : hex;
        }

        public void Start()
        {
            lock (_lifecycleLock)
            {
                if (_disposed || _started)
                {
                    return;
                }

                _started = true;
                _sessionStopwatch.Restart();
                _cts = new CancellationTokenSource();
                CancellationToken token = _cts.Token;

                _ = SendEventSafeAsync("app_opened", 0, CancellationToken.None);
                _heartbeatTask = Task.Run(() => RunHeartbeatLoopAsync(token));
            }
        }

        public void TrackFeature(string featureName)
        {
            if (_disposed || string.IsNullOrWhiteSpace(featureName))
            {
                return;
            }

            string cleanName = featureName.Trim();
            int minutes = GetSessionMinutes();
            _ = SendEventSafeAsync(cleanName, minutes, CancellationToken.None);
        }

        public void StopAndFlush(TimeSpan? maxWait = null)
        {
            CancellationTokenSource? ctsToCancel;
            int totalMinutes;

            lock (_lifecycleLock)
            {
                if (_disposed || !_started)
                {
                    return;
                }

                _started = false;
                _sessionStopwatch.Stop();
                totalMinutes = (int)_sessionStopwatch.Elapsed.TotalMinutes;
                ctsToCancel = _cts;
                _cts = null;
            }

            try
            {
                ctsToCancel?.Cancel();
            }
            catch
            {
            }
            finally
            {
                ctsToCancel?.Dispose();
            }

            try
            {
                TimeSpan waitTimeout = maxWait ?? TimeSpan.FromMilliseconds(1500);
                Task sendTask = SendEventSafeAsync("app_closed", totalMinutes, CancellationToken.None);
                sendTask.Wait(waitTimeout);
            }
            catch
            {
            }
        }

        private async Task RunHeartbeatLoopAsync(CancellationToken token)
        {
            try
            {
                using var timer = new PeriodicTimer(HeartbeatInterval);
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    await SendEventSafeAsync("heartbeat", GetSessionMinutes(), token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch
            {
            }
        }

        private async Task SendEventSafeAsync(string eventName, int sessionMinutes, CancellationToken cancellationToken)
        {
            try
            {
                string licenseType = "Free";
                try
                {
                    licenseType = _isPremiumProvider() ? "Premium" : "Free";
                }
                catch
                {
                    licenseType = "Free";
                }

                var payload = new TelemetryPayload
                {
                    HwidHash = HwidHash,
                    EventName = eventName,
                    AppVersion = AppVersion,
                    LicenseType = licenseType,
                    SessionMinutes = Math.Max(0, sessionMinutes)
                };

                string json = JsonSerializer.Serialize(payload, JsonOptions);
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using HttpResponseMessage _ = await _httpClient
                    .PostAsync(_telemetryEndpointUrl, content, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
            }
        }

        private int GetSessionMinutes() => (int)_sessionStopwatch.Elapsed.TotalMinutes;

        private static string ResolveDefaultBaseUrl()
        {
            string? custom = Environment.GetEnvironmentVariable("POS_TELEMETRY_URL");
            if (!string.IsNullOrWhiteSpace(custom))
            {
                return custom.TrimEnd('/');
            }

#if DEBUG
            if (string.Equals(Environment.GetEnvironmentVariable("POS_TELEMETRY_LOCAL"), "1", StringComparison.Ordinal))
            {
                return "http://localhost:7071";
            }
#endif

            return ProductionBaseUrl;
        }

        private static string ResolveAppVersion()
        {
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                string? infoVersion = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                if (!string.IsNullOrWhiteSpace(infoVersion))
                {
                    int plusIdx = infoVersion.IndexOf('+');
                    return plusIdx > 0 ? infoVersion[..plusIdx] : infoVersion;
                }

                Version? version = asm.GetName().Version;
                if (version != null)
                {
                    return version.ToString(3);
                }
            }
            catch
            {
            }

            return "1.0.0";
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _cts?.Cancel();
                _cts?.Dispose();
            }
            catch
            {
            }
            _cts = null;

            try
            {
                _httpClient.Dispose();
            }
            catch
            {
            }
        }

        private sealed class TelemetryPayload
        {
            public string HwidHash { get; init; } = string.Empty;
            public string EventName { get; init; } = string.Empty;
            public string AppVersion { get; init; } = string.Empty;
            public string LicenseType { get; init; } = "Free";
            public int SessionMinutes { get; init; }
        }
    }
}

