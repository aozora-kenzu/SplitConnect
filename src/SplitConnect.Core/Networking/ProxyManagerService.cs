using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using SplitConnect.Core.Models;

namespace SplitConnect.Core.Networking;

/// <summary>
/// Mengelola siklus hidup banyak LocalProxyServer sekaligus (satu per rule)
/// serta menyediakan pengujian konektivitas dan IP publik melalui adapter yang di-bind.
/// </summary>
public sealed class ProxyManagerService : IAsyncDisposable
{
    private readonly INetworkAdapterService _adapterService;
    private readonly BoundDnsResolver _dnsResolver;
    private readonly IBoundConnector _connector;
    private readonly ConcurrentDictionary<string, LocalProxyServer> _servers = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private int _disposed;

    public event Action<TrafficLogEntry>? LogEmitted;
    public event Action<string, bool>? RuleRunningStateChanged;

    public ProxyManagerService(
        INetworkAdapterService adapterService,
        BoundDnsResolver? dnsResolver = null,
        IBoundConnector? connector = null)
    {
        _adapterService = adapterService;
        _dnsResolver = dnsResolver ?? new BoundDnsResolver();
        _connector = connector ?? new BoundSocketConnector(_dnsResolver);
    }

    public bool IsRunning(string ruleId) =>
        _servers.TryGetValue(ruleId, out LocalProxyServer? srv) && srv.IsRunning;

    public int RunningCount => _servers.Values.Count(s => s.IsRunning);

    public RouteRuntimeSnapshot? GetSnapshot(string ruleId) =>
        _servers.TryGetValue(ruleId, out LocalProxyServer? srv) ? srv.GetSnapshot() : null;

    public IReadOnlyDictionary<string, RouteRuntimeSnapshot> GetAllSnapshots()
    {
        var dict = new Dictionary<string, RouteRuntimeSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _servers)
        {
            dict[kv.Key] = kv.Value.GetSnapshot();
        }
        return dict;
    }

    /// <summary>
    /// Mencari rule lain yang sudah memakai port lokal yang sama agar duplikasi port ditolak sebelum disimpan.
    /// </summary>
    public static AppRouteRule? FindDuplicatePortRule(
        IEnumerable<AppRouteRule> rules,
        int localPort,
        string? excludeRuleId = null)
    {
        foreach (AppRouteRule rule in rules)
        {
            if (!string.IsNullOrWhiteSpace(excludeRuleId) &&
                string.Equals(rule.Id, excludeRuleId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (rule.LocalPort == localPort)
            {
                return rule;
            }
        }

        return null;
    }

    /// <summary>
    /// Menyalakan server proxy lokal untuk satu rule yang terikat ke adapter pilihannya.
    /// </summary>
    public async Task<(bool Success, string Message)> StartRuleAsync(
        AppRouteRule rule,
        AppSettings settings,
        IReadOnlyList<NetworkAdapterInfo>? cachedAdapters = null)
    {
        if (rule.LocalPort is < 1024 or > 65535)
        {
            return (false, $"Port {rule.LocalPort} is invalid. Use a port between 1024 and 65535.");
        }

        (bool Success, string Message) result;
        bool notifyStarted = false;

        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            // Cek konflik port dengan rule lain yang sedang berjalan
            foreach (var kv in _servers)
            {
                if (!string.Equals(kv.Key, rule.Id, StringComparison.OrdinalIgnoreCase) &&
                    kv.Value.IsRunning &&
                    kv.Value.ActualPort == rule.LocalPort)
                {
                    return (false, $"Port {rule.LocalPort} is already used by active rule '{kv.Value.Options.RuleName}'.");
                }
            }

            NetworkAdapterInfo? adapter = _adapterService.ResolveAdapter(rule.AdapterId, rule.AdapterName, cachedAdapters);
            if (adapter is null)
            {
                return (false, $"Target adapter '{rule.AdapterName}' was not found. Refresh adapters or re-select an interface.");
            }

            if (!adapter.IsUp || !adapter.HasIPv4 || !IPAddress.TryParse(adapter.IPv4Address, out IPAddress? bindIp))
            {
                return (false, $"Adapter '{adapter.Name}' is offline or has no valid IPv4 address.");
            }

            // Hentikan instance lama untuk rule yang sama jika masih berjalan
            if (_servers.TryRemove(rule.Id, out LocalProxyServer? existing))
            {
                await existing.StopAsync().ConfigureAwait(false);
            }

            var dnsServers = new List<string>();
            if (!string.IsNullOrWhiteSpace(rule.CustomDnsServer))
            {
                dnsServers.Add(rule.CustomDnsServer.Trim());
            }
            dnsServers.AddRange(adapter.DnsServers);

            var options = new LocalProxyOptions
            {
                RuleId = rule.Id,
                RuleName = string.IsNullOrWhiteSpace(rule.Name) ? $"Rule-{rule.LocalPort}" : rule.Name,
                AdapterName = adapter.Name,
                LocalBindIp = bindIp,
                InterfaceIndex = adapter.InterfaceIndex,
                LocalPort = rule.LocalPort,
                DnsServers = dnsServers,
                FallbackDns = string.IsNullOrWhiteSpace(settings.DefaultFallbackDns) ? "1.1.1.1" : settings.DefaultFallbackDns,
                UseBoundDns = rule.UseBoundDns,
                ConnectTimeoutMs = Math.Clamp(settings.ConnectTimeoutMs, 2000, 60000),
                LogIndividualConnections = settings.LogIndividualConnections
            };

            var server = new LocalProxyServer(options, _connector, entry => LogEmitted?.Invoke(entry));
            try
            {
                server.Start();
                _servers[rule.Id] = server;
                notifyStarted = true;
                result = (true, $"Proxy started on 127.0.0.1:{server.ActualPort} -> {adapter.Name} ({bindIp})");
            }
            catch (SocketException sex)
            {
                await server.DisposeAsync().ConfigureAwait(false);
                string err = sex.SocketErrorCode == SocketError.AddressAlreadyInUse
                    ? $"Port {rule.LocalPort} is already in use by another process."
                    : $"Failed to bind 127.0.0.1:{rule.LocalPort}: {sex.Message}";
                EmitSystemLog(LogLevelKind.Error, rule.Name, adapter.Name, err);
                return (false, err);
            }
            catch (Exception ex)
            {
                await server.DisposeAsync().ConfigureAwait(false);
                EmitSystemLog(LogLevelKind.Error, rule.Name, adapter.Name, $"Start error: {ex.Message}");
                return (false, ex.Message);
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (notifyStarted)
        {
            RuleRunningStateChanged?.Invoke(rule.Id, true);
        }

        return result;
    }

    public async Task StopRuleAsync(string ruleId)
    {
        bool stopped;
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            stopped = await StopRuleCoreAsync(ruleId).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (stopped)
        {
            RuleRunningStateChanged?.Invoke(ruleId, false);
        }
    }

    public async Task StopAllAsync()
    {
        var stoppedIds = new List<string>();
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            string[] keys = _servers.Keys.ToArray();
            foreach (string key in keys)
            {
                if (await StopRuleCoreAsync(key).ConfigureAwait(false))
                {
                    stoppedIds.Add(key);
                }
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }

        foreach (string id in stoppedIds)
        {
            RuleRunningStateChanged?.Invoke(id, false);
        }
    }

    private async Task<bool> StopRuleCoreAsync(string ruleId)
    {
        if (_servers.TryRemove(ruleId, out LocalProxyServer? server))
        {
            await server.StopAsync().ConfigureAwait(false);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Menguji konektivitas internet dan mengambil Public IP lewat soket yang di-bind ke adapter target.
    /// </summary>
    public async Task<ConnectivityTestResult> TestAdapterConnectivityAsync(
        NetworkAdapterInfo adapter,
        string? customDns = null,
        string fallbackDns = "1.1.1.1",
        bool useBoundDns = true,
        CancellationToken ct = default)
    {
        if (!adapter.IsUp || !IPAddress.TryParse(adapter.IPv4Address, out IPAddress? bindIp))
        {
            return new ConnectivityTestResult
            {
                Success = false,
                AdapterName = adapter.Name,
                LocalBindIp = adapter.IPv4Address,
                ErrorMessage = $"Adapter '{adapter.Name}' is offline or missing an IPv4 address."
            };
        }

        var dnsList = new List<string>();
        if (!string.IsNullOrWhiteSpace(customDns))
        {
            dnsList.Add(customDns.Trim());
        }
        dnsList.AddRange(adapter.DnsServers);

        var sw = Stopwatch.StartNew();
        try
        {
            // 1. Probe utama ke ip-api.com untuk mengambil IP publik + lokasi, ISP, ASN, dan indikasi VPN/Hosting
            const string ipApiHost = "ip-api.com";
            const string ipApiPath = "/json/?fields=status,query,country,countryCode,city,isp,as,proxy,hosting";
            try
            {
                var (dnsResult, body) = await ProbeHttpEndpointAsync(
                    ipApiHost,
                    ipApiPath,
                    adapter,
                    bindIp,
                    dnsList,
                    fallbackDns,
                    useBoundDns,
                    ct).ConfigureAwait(false);

                if (TryParseIpApiJson(
                        body,
                        out string ip,
                        out string country,
                        out string countryCode,
                        out string city,
                        out string isp,
                        out string asn,
                        out bool? isProxyOrHosting))
                {
                    sw.Stop();
                    var detailResult = new ConnectivityTestResult
                    {
                        Success = true,
                        AdapterName = adapter.Name,
                        LocalBindIp = bindIp.ToString(),
                        DnsServerUsed = dnsResult.DnsServerUsed,
                        ResolvedTargetIp = dnsResult.Address.ToString(),
                        PublicIp = ip,
                        Country = country,
                        CountryCode = countryCode,
                        City = city,
                        Isp = isp,
                        Asn = asn,
                        IsProxyOrHosting = isProxyOrHosting,
                        LatencyMs = sw.ElapsedMilliseconds
                    };

                    string ifSuffix = adapter.InterfaceIndex > 0 ? $", ifIndex={adapter.InterfaceIndex}" : string.Empty;
                    string locPart = string.IsNullOrWhiteSpace(detailResult.LocationSummary) ? string.Empty : $" · {detailResult.LocationSummary}";
                    string ispPart = string.IsNullOrWhiteSpace(isp) ? string.Empty : $" · {isp}";
                    EmitSystemLog(
                        LogLevelKind.Success,
                        "TEST",
                        adapter.Name,
                        $"Verified route via {adapter.Name} ({bindIp}{ifSuffix}) -> {ip}{locPart}{ispPart} ({sw.ElapsedMilliseconds} ms, DNS {dnsResult.DnsServerUsed})");

                    return detailResult;
                }
            }
            catch
            {
                // Fallback ke api.ipify.org bila ip-api.com sedang tidak dapat dijangkau
            }

            // 2. Fallback ringan ke api.ipify.org (hanya IP publik + DNS + latency)
            const string probeHost = "api.ipify.org";
            var (fallbackDnsResult, fallbackBody) = await ProbeHttpEndpointAsync(
                probeHost,
                "/",
                adapter,
                bindIp,
                dnsList,
                fallbackDns,
                useBoundDns,
                ct).ConfigureAwait(false);
            sw.Stop();

            string publicIp = fallbackBody.Trim();
            if (!IPAddress.TryParse(publicIp, out _))
            {
                return new ConnectivityTestResult
                {
                    Success = false,
                    AdapterName = adapter.Name,
                    LocalBindIp = bindIp.ToString(),
                    DnsServerUsed = fallbackDnsResult.DnsServerUsed,
                    ResolvedTargetIp = fallbackDnsResult.Address.ToString(),
                    LatencyMs = sw.ElapsedMilliseconds,
                    ErrorMessage = "Connected, but unexpected public IP response."
                };
            }

            string fallbackIfSuffix = adapter.InterfaceIndex > 0 ? $", ifIndex={adapter.InterfaceIndex}" : string.Empty;
            EmitSystemLog(
                LogLevelKind.Success,
                "TEST",
                adapter.Name,
                $"Verified route via {adapter.Name} ({bindIp}{fallbackIfSuffix}) -> Public IP {publicIp} ({sw.ElapsedMilliseconds} ms, DNS {fallbackDnsResult.DnsServerUsed})");

            return new ConnectivityTestResult
            {
                Success = true,
                AdapterName = adapter.Name,
                LocalBindIp = bindIp.ToString(),
                DnsServerUsed = fallbackDnsResult.DnsServerUsed,
                ResolvedTargetIp = fallbackDnsResult.Address.ToString(),
                PublicIp = publicIp,
                LatencyMs = sw.ElapsedMilliseconds
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            EmitSystemLog(LogLevelKind.Error, "TEST", adapter.Name, $"Connectivity test failed via {adapter.Name}: {ex.Message}");
            return new ConnectivityTestResult
            {
                Success = false,
                AdapterName = adapter.Name,
                LocalBindIp = bindIp.ToString(),
                LatencyMs = sw.ElapsedMilliseconds,
                ErrorMessage = ex.Message
            };
        }
    }

    private async Task<(DnsResolutionResult DnsResult, string Body)> ProbeHttpEndpointAsync(
        string host,
        string path,
        NetworkAdapterInfo adapter,
        IPAddress bindIp,
        IReadOnlyList<string> dnsList,
        string fallbackDns,
        bool useBoundDns,
        CancellationToken ct)
    {
        DnsResolutionResult dnsResult = await _dnsResolver.ResolveIPv4Async(
            host,
            bindIp,
            dnsList,
            fallbackDns,
            useBoundDns,
            timeoutMs: 5000,
            interfaceIndex: adapter.InterfaceIndex,
            ct: ct).ConfigureAwait(false);

        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true
        };
        BoundSocketConnector.TryBindToInterface(socket, bindIp, adapter.InterfaceIndex);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(8000);

        await socket.ConnectAsync(new IPEndPoint(dnsResult.Address, 80), timeoutCts.Token).ConfigureAwait(false);

        using var stream = new NetworkStream(socket, ownsSocket: false);
        byte[] req = Encoding.ASCII.GetBytes(
            $"GET {path} HTTP/1.0\r\nHost: {host}\r\nUser-Agent: SplitConnect/1.1\r\nConnection: close\r\n\r\n");
        await stream.WriteAsync(req, timeoutCts.Token).ConfigureAwait(false);

        using var reader = new StreamReader(stream, Encoding.UTF8);
        string rawResponse = await reader.ReadToEndAsync(timeoutCts.Token).ConfigureAwait(false);
        return (dnsResult, ExtractHttpBody(rawResponse));
    }

    public static bool TryParseIpApiJson(
        string json,
        out string ip,
        out string country,
        out string countryCode,
        out string city,
        out string isp,
        out string asn,
        out bool? isProxyOrHosting)
    {
        ip = string.Empty;
        country = string.Empty;
        countryCode = string.Empty;
        city = string.Empty;
        isp = string.Empty;
        asn = string.Empty;
        isProxyOrHosting = null;

        if (string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("status", out JsonElement statusEl) ||
                !string.Equals(statusEl.GetString(), "success", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string query = root.TryGetProperty("query", out JsonElement qEl) ? (qEl.GetString() ?? string.Empty).Trim() : string.Empty;
            if (!IPAddress.TryParse(query, out _))
            {
                return false;
            }

            ip = query;
            country = root.TryGetProperty("country", out JsonElement cEl) ? (cEl.GetString() ?? string.Empty).Trim() : string.Empty;
            countryCode = root.TryGetProperty("countryCode", out JsonElement ccEl) ? (ccEl.GetString() ?? string.Empty).Trim() : string.Empty;
            city = root.TryGetProperty("city", out JsonElement cityEl) ? (cityEl.GetString() ?? string.Empty).Trim() : string.Empty;
            isp = root.TryGetProperty("isp", out JsonElement ispEl) ? (ispEl.GetString() ?? string.Empty).Trim() : string.Empty;
            asn = root.TryGetProperty("as", out JsonElement asEl) ? (asEl.GetString() ?? string.Empty).Trim() : string.Empty;

            bool hasProxyFlag = root.TryGetProperty("proxy", out JsonElement proxyEl) && proxyEl.ValueKind is JsonValueKind.True or JsonValueKind.False;
            bool hasHostingFlag = root.TryGetProperty("hosting", out JsonElement hostEl) && hostEl.ValueKind is JsonValueKind.True or JsonValueKind.False;
            if (hasProxyFlag || hasHostingFlag)
            {
                bool proxy = hasProxyFlag && proxyEl.GetBoolean();
                bool hosting = hasHostingFlag && hostEl.GetBoolean();
                isProxyOrHosting = proxy || hosting;
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    private static string ExtractHttpBody(string rawHttp)
    {
        int idx = rawHttp.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return idx >= 0 ? rawHttp[(idx + 4)..] : rawHttp;
    }

    private void EmitSystemLog(LogLevelKind level, string ruleName, string adapterName, string message)
    {
        LogEmitted?.Invoke(new TrafficLogEntry
        {
            TimestampUtc = DateTimeOffset.UtcNow,
            Level = level,
            Protocol = "SYS",
            RuleName = ruleName,
            AdapterName = adapterName,
            Message = message
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAllAsync().ConfigureAwait(false);
        _lifecycleLock.Dispose();
    }
}
