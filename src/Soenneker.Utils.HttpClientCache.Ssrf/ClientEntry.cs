using System;
using Soenneker.Dtos.HttpClientOptions;

namespace Soenneker.Utils.HttpClientCache.Ssrf;

internal sealed class ClientEntry(string key, SsrfHttpClientCache owner, string id)
{
    private Func<HttpClientOptions?>? _defaultFactory;

    internal string Key { get; } = key;
    internal volatile bool Tracked;

    internal Func<HttpClientOptions?> DefaultFactory => _defaultFactory ??= CreateDefaultOptions;

    private HttpClientOptions CreateDefaultOptions() => owner.CreateOptions(id, null);
}
