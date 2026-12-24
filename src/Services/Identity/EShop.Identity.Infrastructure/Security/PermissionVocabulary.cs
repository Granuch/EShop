using EShop.BuildingBlocks.Infrastructure.Authorization;
using EShop.Identity.Application.Security;

namespace EShop.Identity.Infrastructure.Security;

/// <summary>See <see cref="IPermissionVocabulary"/>.</summary>
public sealed class PermissionVocabulary : IPermissionVocabulary
{
    public bool Contains(string? permission) => EShopPermissions.All.Contains(permission, StringComparer.Ordinal);

    public IReadOnlyList<string> MissingReads(IEnumerable<string> permissions) => EShopPermissions.MissingReads(permissions);
}
