using EShop.Identity.Domain.Interfaces;
using EShop.Identity.IntegrationTests.Fixtures;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace EShop.Identity.IntegrationTests.Infrastructure;

/// <summary>
/// A host in which the user signs in at the worst moment: right after their cached roles were removed. That read fills the
/// cache again, from whatever another connection can see. If the removal came before the commit, that is the old roles, and
/// they stay for the cache's whole lifetime.
/// </summary>
public class LoginDuringRoleChangeApiFactory : PostgresIdentityApiFactory
{
    private const string Marker = "user_roles:";

    private LoginDuringRoleChangeApiFactory(string connectionString) : base(connectionString)
    {
    }

    public static async Task<LoginDuringRoleChangeApiFactory> CreateAsync(CancellationToken cancellationToken = default)
        => new(await PostgresTestServer.CreateDatabaseAsync(cancellationToken));

    protected override void ConfigureTestServices(IServiceCollection services)
    {
        base.ConfigureTestServices(services);

        services.RemoveAll<IDistributedCache>();
        services.AddSingleton<IDistributedCache>(provider => new CacheReadAfterRemoval(
            new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())),
            provider.GetRequiredService<IServiceScopeFactory>()));
    }

    private sealed class CacheReadAfterRemoval(IDistributedCache inner, IServiceScopeFactory scopes) : IDistributedCache
    {
        public async Task RemoveAsync(string key, CancellationToken token = default)
        {
            await inner.RemoveAsync(key, token);

            var marker = key.IndexOf(Marker, StringComparison.Ordinal);
            if (marker >= 0)
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<ICachedUserRolesService>()
                    .GetRolesByUserIdAsync(key[(marker + Marker.Length)..], token);
            }
        }

        public byte[]? Get(string key) => inner.Get(key);

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) => inner.GetAsync(key, token);

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => inner.Set(key, value, options);

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default)
            => inner.SetAsync(key, value, options, token);

        public void Refresh(string key) => inner.Refresh(key);

        public Task RefreshAsync(string key, CancellationToken token = default) => inner.RefreshAsync(key, token);

        public void Remove(string key) => inner.Remove(key);
    }
}
