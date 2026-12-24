using EShop.Identity.Application.Security;
using FluentValidation;

namespace EShop.Identity.Application.Roles;

/// <summary>
/// What a set of permissions must look like, the same for a new role and for an edited one. Whether the caller may give it
/// out is a different question, and <see cref="IAccountChangeGuard"/> answers that one.
/// </summary>
public static class RolePermissionRules
{
    /// <summary>Far above the size of the vocabulary; it only keeps a senseless request from being answered at length.</summary>
    public const int MaxPermissions = 100;

    public static void MustBeAPermissionSet<T>(
        this IRuleBuilderInitial<T, IReadOnlyList<string>?> rule, IPermissionVocabulary vocabulary)
        => rule.Cascade(CascadeMode.Stop)
            .Must(permissions => permissions is null || permissions.Count <= MaxPermissions)
                .WithMessage($"A role may not be given more than {MaxPermissions} permissions")
            .Custom((permissions, context) =>
            {
                if (permissions is null)
                {
                    return;
                }

                var unknown = permissions.Where(permission => !vocabulary.Contains(permission)).Distinct().ToList();
                if (unknown.Count > 0)
                {
                    context.AddFailure($"Unknown permissions: {string.Join(", ", unknown.Select(name => $"'{name}'"))}");
                    return;
                }

                var missing = vocabulary.MissingReads(permissions);
                if (missing.Count > 0)
                {
                    context.AddFailure(
                        $"Add {string.Join(", ", missing)}: a permission to change something needs the one to read it");
                }
            });
}
