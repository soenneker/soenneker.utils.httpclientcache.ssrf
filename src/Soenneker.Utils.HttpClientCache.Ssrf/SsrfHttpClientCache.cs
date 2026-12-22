using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Soenneker.Atomics.ValueBools;
using Soenneker.Dtos.HttpClientOptions;
using Soenneker.Extensions.Task;
using Soenneker.Extensions.ValueTask;
using Soenneker.Utils.HttpClientCache.Abstract;
using Soenneker.Utils.HttpClientCache.Ssrf.Abstract;
using Soenneker.Validators.IpAddresses.Ssrf.Abstract;

namespace Soenneker.Utils.HttpClientCache.Ssrf;

/// <inheritdoc cref="ISsrfHttpClientCache" />
public sealed class SsrfHttpClientCache : ISsrfHttpClientCache
{
    private readonly IHttpClientCache _httpClientCache;
    private readonly ISsrfIpAddressValidator _ipAddressValidator;
    private readonly ConcurrentDictionary<string, ClientEntry> _entries = new(StringComparer.Ordinal);
    private readonly string _keyPrefix = $"{typeof(SsrfHttpClientCache).FullName}:{Guid.NewGuid():N}:";

    private Action<SocketsHttpHandler>? _configurePrimaryHandler;
    private Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? _connect;
    private ValueAtomicBool _disposed;

    public SsrfHttpClientCache(IHttpClientCache httpClientCache, ISsrfIpAddressValidator ipAddressValidator)
    {
        _httpClientCache = httpClientCache;
        _ipAddressValidator = ipAddressValidator;
    }


    /// <returns>Get.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<HttpClient> Get(string id, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ClientEntry entry = GetEntry(id);
        return _httpClientCache.Get(entry.Key, entry, static value => value.CreateOptions(null), cancellationToken);
    }


    /// <returns>Get.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<HttpClient> Get(string id, Func<CancellationToken, ValueTask<HttpClientOptions?>> optionsFactory,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(optionsFactory);

        ClientEntry entry = GetEntry(id);
        return _httpClientCache.Get(entry.Key, (entry, optionsFactory),
            static async (value, token) => value.entry.CreateOptions(await value.optionsFactory(token)), cancellationToken);
    }


    /// <returns>Get.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<HttpClient> Get(string id, Func<HttpClientOptions?> optionsFactory,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(optionsFactory);

        ClientEntry entry = GetEntry(id);
        return _httpClientCache.Get(entry.Key, (entry, optionsFactory),
            static value => value.entry.CreateOptions(value.optionsFactory()), cancellationToken);
    }


    /// <returns>Get.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<HttpClient> Get(string id, Func<ValueTask<HttpClientOptions?>> optionsFactory,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(optionsFactory);

        ClientEntry entry = GetEntry(id);
        return _httpClientCache.Get(entry.Key, (entry, optionsFactory),
            static async (value, _) => value.entry.CreateOptions(await value.optionsFactory()), cancellationToken);
    }


    /// <returns>Get.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<HttpClient> Get<TState>(string id, TState state, Func<TState, HttpClientOptions?> optionsFactory,
        CancellationToken cancellationToken = default) where TState : notnull
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(optionsFactory);

        ClientEntry entry = GetEntry(id);
        return _httpClientCache.Get(entry.Key, (entry, state, optionsFactory),
            static value => value.entry.CreateOptions(value.optionsFactory(value.state)), cancellationToken);
    }


    /// <returns>Get.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ValueTask<HttpClient> Get<TState>(string id, TState state,
        Func<TState, CancellationToken, ValueTask<HttpClientOptions?>> optionsFactory,
        CancellationToken cancellationToken = default) where TState : notnull
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(optionsFactory);

        ClientEntry entry = GetEntry(id);
        return _httpClientCache.Get(entry.Key, (entry, state, optionsFactory),
            static async (value, token) =>
                value.entry.CreateOptions(await value.optionsFactory(value.state, token)), cancellationToken);
    }


    /// <returns>GetSync.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public HttpClient GetSync(string id, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ClientEntry entry = GetEntry(id);
        return _httpClientCache.GetSync(entry.Key, entry.DefaultFactory, cancellationToken);
    }


    /// <returns>GetSync.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.AggressiveInlining)]
    public HttpClient GetSync(string id, Func<CancellationToken, ValueTask<HttpClientOptions?>> optionsFactory,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(optionsFactory);

        ClientEntry entry = GetEntry(id);
        return GetSyncWithState(entry.Key, (entry, optionsFactory),
            static async (value, token) => value.entry.CreateOptions(await value.optionsFactory(token)), cancellationToken);
    }


    /// <returns>GetSync.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public HttpClient GetSync(string id, Func<HttpClientOptions?> optionsFactory,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(optionsFactory);

        ClientEntry entry = GetEntry(id);
        return GetSyncWithState(entry.Key, (entry, optionsFactory),
            static value => value.entry.CreateOptions(value.optionsFactory()), cancellationToken);
    }


    /// <returns>GetSync.</returns>
    [MethodImpl(MethodImplOptions.AggressiveOptimization | MethodImplOptions.AggressiveInlining)]
    public HttpClient GetSync(string id, Func<ValueTask<HttpClientOptions?>> optionsFactory,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(optionsFactory);

        ClientEntry entry = GetEntry(id);
        return GetSyncWithState(entry.Key, (entry, optionsFactory),
            static async value => value.entry.CreateOptions(await value.optionsFactory()), cancellationToken);
    }


    // Avoid generic interface dispatch on cache hits with the built-in implementation.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private HttpClient GetSyncWithState<TState>(string key, TState state, Func<TState, CancellationToken, ValueTask<HttpClientOptions?>> factory,
        CancellationToken token) where TState : notnull =>
        _httpClientCache is Soenneker.Utils.HttpClientCache.HttpClientCache cache
            ? cache.GetSyncWithState(key, state, factory, token)
            : _httpClientCache.GetSyncWithState(key, state, factory, token);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private HttpClient GetSyncWithState<TState>(string key, TState state, Func<TState, ValueTask<HttpClientOptions?>> factory,
        CancellationToken token) where TState : notnull =>
        _httpClientCache is Soenneker.Utils.HttpClientCache.HttpClientCache cache
            ? cache.GetSyncWithState(key, state, factory, token)
            : _httpClientCache.GetSyncWithState(key, state, factory, token);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private HttpClient GetSyncWithState<TState>(string key, TState state, Func<TState, HttpClientOptions?> factory,
        CancellationToken token) where TState : notnull =>
        _httpClientCache is Soenneker.Utils.HttpClientCache.HttpClientCache cache
            ? cache.GetSyncWithState(key, state, factory, token)
            : _httpClientCache.GetSyncWithState(key, state, factory, token);

    /// <returns>Remove.</returns>
    public async ValueTask Remove(string id)
    {
        ThrowIfDisposed();
        string cacheKey = GetCacheKey(id);

        try
        {
            await _httpClientCache.Remove(cacheKey);
        }
        finally
        {
            RemoveClientTracking(id);
        }
    }

    public void RemoveSync(string id)
    {
        ThrowIfDisposed();
        string cacheKey = GetCacheKey(id);

        try
        {
            _httpClientCache.RemoveSync(cacheKey);
        }
        finally
        {
            RemoveClientTracking(id);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_disposed.TrySetTrue())
            return;

        foreach ((string id, ClientEntry entry) in _entries)
        {
            if (!entry.Tracked)
                continue;

            try
            {
                await _httpClientCache.Remove(entry.Key);
            }
            finally
            {
                RemoveClientTracking(id);
            }
        }
    }

    public void Dispose()
    {
        if (!_disposed.TrySetTrue())
            return;

        foreach ((string id, ClientEntry entry) in _entries)
        {
            if (!entry.Tracked)
                continue;

            try
            {
                _httpClientCache.RemoveSync(entry.Key);
            }
            finally
            {
                RemoveClientTracking(id);
            }
        }
    }

    internal HttpClientOptions CreateOptions(string id, HttpClientOptions? options)
    {
        if (options?.ModifyPrimaryHandler is not null)
            throw new NotSupportedException(
                "Custom primary-handler configuration cannot be used by the SSRF-safe cache.");

        if (options?.Proxy is not null || options?.UseProxy == true)
            throw new NotSupportedException(
                "Proxies cannot be used by the SSRF-safe cache because the destination connection cannot be validated.");

        if (options?.SslOptions is not null)
            throw new NotSupportedException("Custom SSL options cannot be used by the SSRF-safe cache.");

        // Keep tracking idempotent so an underlying cache retry can invoke this factory again
        // after a failed client creation without permanently poisoning the cache key.
        GetEntry(id).Tracked = true;

        return new HttpClientOptions
        {
            Timeout = options?.Timeout,
            BaseAddress = options?.BaseAddress,
            DefaultRequestHeaders = options?.DefaultRequestHeaders,
            ModifyClient = options?.ModifyClient,
            DelegatingHandlerFactories = options?.DelegatingHandlerFactories,
            PooledConnectionLifetime = options?.PooledConnectionLifetime,
            UseCookieContainer = options?.UseCookieContainer,
            MaxConnectionsPerServer = options?.MaxConnectionsPerServer,
            ConnectTimeout = options?.ConnectTimeout,
            ResponseDrainTimeout = options?.ResponseDrainTimeout,
            AllowAutoRedirect = options?.AllowAutoRedirect,
            AutomaticDecompression = options?.AutomaticDecompression,
            KeepAlivePingDelay = options?.KeepAlivePingDelay,
            KeepAlivePingTimeout = options?.KeepAlivePingTimeout,
            KeepAlivePingPolicy = options?.KeepAlivePingPolicy,
            MaxResponseDrainSize = options?.MaxResponseDrainSize,
            MaxResponseHeadersLength = options?.MaxResponseHeadersLength,
            UseProxy = false,
            ModifyPrimaryHandler = _configurePrimaryHandler ??= ConfigurePrimaryHandler
        };
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private string GetCacheKey(string id) => GetEntry(id).Key;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ClientEntry GetEntry(string id)
    {
        ArgumentException.ThrowIfNullOrEmpty(id);
        if (_entries.TryGetValue(id, out ClientEntry? existing))
            return existing;

        return AddEntry(id);
    }

    private ClientEntry AddEntry(string id)
    {
        return _entries.GetOrAdd(id, static (key, owner) => new ClientEntry(owner._keyPrefix + key, owner, key), this);
    }

    private void RemoveClientTracking(string id) => _entries.TryRemove(id, out _);

    private void ConfigurePrimaryHandler(SocketsHttpHandler handler)
    {
        handler.UseProxy = false;
        handler.ConnectCallback = _connect ??= Connect;
    }

    private async ValueTask<Stream> Connect(SocketsHttpConnectionContext context, CancellationToken cancellationToken)
    {
        DnsEndPoint endpoint = context.DnsEndPoint;
        IPAddress[] addresses;

        if (IPAddress.TryParse(endpoint.Host, out IPAddress? literalAddress))
            addresses = [literalAddress];
        else
            addresses = await Dns.GetHostAddressesAsync(endpoint.Host, cancellationToken).NoSync();

        if (addresses.Length == 0)
            throw new HttpRequestException($"Host '{endpoint.Host}' did not resolve to an IP address.");

        foreach (IPAddress address in addresses)
        {
            if (!_ipAddressValidator.Validate(address))
                throw new HttpRequestException($"Connections to non-public IP address '{address}' are blocked.");
        }

        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);

        try
        {
            await socket.ConnectAsync(addresses, endpoint.Port, cancellationToken).NoSync();
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed.Read(), this);
}
