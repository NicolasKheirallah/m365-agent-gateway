using M365Gateway.Core.Providers;

namespace M365Gateway.Infrastructure.Providers;

/// <summary>Resolves provider implementations by registered ID. Unknown providers fail closed.</summary>
public sealed class ProviderRegistry : IProviderRegistry
{
    private readonly Dictionary<string, IMicrosoft365Provider> _providers;

    public ProviderRegistry(IEnumerable<IMicrosoft365Provider> providers)
    {
        _providers = new Dictionary<string, IMicrosoft365Provider>(StringComparer.Ordinal);
        foreach (var provider in providers)
        {
            if (!_providers.TryAdd(provider.ProviderId, provider))
            {
                throw new InvalidOperationException($"Duplicate provider id '{provider.ProviderId}'.");
            }
        }
    }

    public IMicrosoft365Provider? Resolve(string providerId) =>
        _providers.GetValueOrDefault(providerId);

    public IReadOnlyCollection<IMicrosoft365Provider> All => _providers.Values;

    /// <summary>Registers a third-party provider extension implementing <see cref="IToolProviderExtension"/> (AGW-TOOL-009).</summary>
    public void RegisterExtension(IToolProviderExtension extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        if (string.IsNullOrWhiteSpace(extension.ProviderId))
        {
            throw new ArgumentException("Extension ProviderId must not be empty.", nameof(extension));
        }
        if (!_providers.TryAdd(extension.ProviderId, extension))
        {
            throw new InvalidOperationException($"Duplicate provider id '{extension.ProviderId}'.");
        }
    }

    public IReadOnlyList<IToolProviderExtension> Extensions =>
        _providers.Values.OfType<IToolProviderExtension>().ToArray();
}
