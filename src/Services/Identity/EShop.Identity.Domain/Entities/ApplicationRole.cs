using Microsoft.AspNetCore.Identity;

namespace EShop.Identity.Domain.Entities;

/// <summary>
/// Extended role entity
/// </summary>
public class ApplicationRole : IdentityRole
{
    public string? Description { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Changes with every change of the role, its permissions included. Whoever replaces the permissions sends back the one
    /// they read, so a save based on an older state is refused instead of undoing somebody else's.
    /// </summary>
    /// <remarks>
    /// The column may be empty, for a row that did not come from this application. The id stands in for the stamp then:
    /// unlike "none", it cannot be mistaken for a request that forgot the field.
    /// </remarks>
    public string Version => ConcurrencyStamp ?? Id;
}
