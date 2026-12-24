namespace EShop.Identity.Application.Security;

/// <summary>
/// The permissions that exist (<c>EShopPermissions</c>, in <c>BuildingBlocks.Infrastructure</c>), for the rules about what a
/// role may be given. Application does not reference Infrastructure, so it asks through this.
/// </summary>
public interface IPermissionVocabulary
{
    /// <summary>Whether this is a permission. Permissions have one spelling, so the casing counts.</summary>
    bool Contains(string? permission);

    /// <summary>The read permissions these need and do not include: a role that may ship an order has to be able to open it.</summary>
    IReadOnlyList<string> MissingReads(IEnumerable<string> permissions);
}
