namespace EShop.BuildingBlocks.UnitTests.Authorization;

/// <summary>
/// The role checks <c>src</c> is known to contain, compared exactly by <see cref="RoleCheckGuardTests"/>.
///
/// <para>
/// Each file is followed by its lines, indented, as <c>count x code</c>. A line is written without comments and with
/// whitespace collapsed, which is also how a failing test prints it.
/// </para>
/// </summary>
internal static class RoleCheckBaseline
{
    /// <summary>
    /// Access decisions still made by role. <b>This list only shrinks</b>: moving a check to a permission deletes its
    /// line here in the same commit. It is empty when every administrative decision asks for a permission.
    /// </summary>
    public const string Remaining = """
        src/Services/Basket/EShop.Basket.API/Endpoints/BasketEndpoints.cs
          1 x .RequireAuthorization(OwnerOrAdminReadRequirement.PolicyName);
        src/Services/Basket/EShop.Basket.API/Endpoints/OutboxAdminEndpoints.cs
          1 x .RequireAuthorization("Admin");
        src/Services/Basket/EShop.Basket.API/Infrastructure/Security/ClaimsPrincipalExtensions.cs
          1 x public static bool IsAdmin(this ClaimsPrincipal user)
          1 x return user.IsInRole("Admin");
        src/Services/Basket/EShop.Basket.API/Infrastructure/Security/OwnerOrAdminReadAuthorization.cs
          1 x public const string PolicyName = "BasketOwnerOrAdminRead";
          1 x if (context.User.IsAdmin() && (HttpMethods.IsGet(method) || HttpMethods.IsHead(method)))
        src/Services/Basket/EShop.Basket.API/Program.cs
          1 x options.AddPolicy("Admin", policy => policy.RequireRole("Admin"));
          1 x options.AddPolicy(OwnerOrAdminReadRequirement.PolicyName, policy => policy.Requirements.Add(new OwnerOrAdminReadRequirement()));
        src/Services/Catalog/EShop.Catalog.API/Endpoints/AdminCatalogEndpoints.cs
          1 x .RequireAuthorization("Admin");
        src/Services/Catalog/EShop.Catalog.API/Endpoints/CategoryEndpoints.cs
          7 x .RequireAuthorization("Admin")
          1 x private static bool CanSeeInactive(HttpContext http) => http.User.IsInRole("Admin");
          1 x private static bool CanSeeUnpublished(HttpContext http) => http.User.IsInRole("Admin");
        src/Services/Catalog/EShop.Catalog.API/Endpoints/ProductBulkEndpoints.cs
          1 x .RequireAuthorization("Admin")
        src/Services/Catalog/EShop.Catalog.API/Endpoints/ProductEndpoints.cs
          1 x private static bool CanSeeUnpublished(HttpContext http) => http.User.IsInRole("Admin");
          19 x .RequireAuthorization("Admin")
        src/Services/Catalog/EShop.Catalog.API/Program.cs
          1 x options.AddPolicy("Admin", policy => policy.RequireRole("Admin"));
        src/Services/Identity/EShop.Identity.API/Controllers/RolesController.cs
          1 x [Authorize(Roles = "Admin")]
        src/Services/Ordering/EShop.Ordering.API/Endpoints/OrderEndpoints.cs
          6 x .RequireAuthorization("OrderOwnerOrAdmin")
          7 x .RequireAuthorization("Admin")
          1 x .RequireAuthorization("SameUserOrAdmin")
        src/Services/Ordering/EShop.Ordering.API/Infrastructure/Security/ClaimsPrincipalExtensions.cs
          1 x public static bool IsAdmin(this ClaimsPrincipal user)
          1 x return user.IsInRole("Admin");
        src/Services/Ordering/EShop.Ordering.API/Infrastructure/Security/CreateOrderCommandResolver.cs
          1 x var isAdmin = user.IsAdmin();
          1 x if (!isAdmin)
        src/Services/Ordering/EShop.Ordering.API/Infrastructure/Security/OrderOwnerOrAdminAuthorization.cs
          1 x if (context.User.IsAdmin())
        src/Services/Ordering/EShop.Ordering.API/Infrastructure/Security/SameUserOrAdminAuthorization.cs
          1 x if (context.User.IsAdmin())
        src/Services/Ordering/EShop.Ordering.API/Program.cs
          1 x options.AddPolicy("Admin", policy => policy.RequireRole("Admin"));
          1 x options.AddPolicy("OrderOwnerOrAdmin", policy =>
          1 x options.AddPolicy("SameUserOrAdmin", policy =>
        src/Services/Payment/EShop.Payment.API/Endpoints/PaymentEndpoints.cs
          1 x user.IsAdmin(),
          3 x .RequireAuthorization("Admin")
          1 x var result = await mediator.Send(new GetPaymentByIdQuery(id, subjectId, user.IsAdmin()), cancellationToken);
          1 x .RequireAuthorization("SameUserOrAdmin")
          1 x if (user.IsAdmin())
        src/Services/Payment/EShop.Payment.API/Infrastructure/Security/ClaimsPrincipalExtensions.cs
          1 x public static bool IsAdmin(this ClaimsPrincipal user)
          1 x return user.IsInRole("Admin");
        src/Services/Payment/EShop.Payment.API/Infrastructure/Security/SameUserOrAdminAuthorization.cs
          1 x if (context.User.IsAdmin())
        src/Services/Payment/EShop.Payment.API/Program.cs
          1 x options.AddPolicy("Admin", policy => policy.RequireRole("Admin"));
          1 x options.AddPolicy("SameUserOrAdmin", policy =>
        src/Services/Payment/EShop.Payment.Application/Payments/Commands/CreatePaymentIntent/CreatePaymentIntentCommand.cs
          1 x bool RequesterIsAdmin,
        src/Services/Payment/EShop.Payment.Application/Payments/Commands/CreatePaymentIntent/CreatePaymentIntentCommandHandler.cs
          1 x if (!request.RequesterIsAdmin
        src/Services/Payment/EShop.Payment.Application/Payments/Commands/CreatePaymentIntent/CreatePaymentIntentCommandValidator.cs
          1 x .When(x => !x.RequesterIsAdmin);
        src/Services/Payment/EShop.Payment.Application/Payments/Queries/GetPaymentById/GetPaymentByIdQuery.cs
          1 x public sealed record GetPaymentByIdQuery(Guid PaymentId, string? RequesterId, bool RequesterIsAdmin) : IRequest<Result<PaymentDto>>;
        src/Services/Payment/EShop.Payment.Application/Payments/Queries/GetPaymentById/GetPaymentByIdQueryHandler.cs
          1 x if (!request.RequesterIsAdmin
        """;

    /// <summary>
    /// Role vocabulary that is not an access decision and stays: the one place a role becomes permissions, the token's
    /// own role claims, and Identity managing the roles themselves.
    /// </summary>
    public const string Permitted = """
        src/BuildingBlocks/EShop.BuildingBlocks.Infrastructure/Authorization/PermissionClaimsPrincipalExtensions.cs
          1 x => user.FindAll(ClaimTypes.Role)
          1 x .Concat(user.FindAll("role"))
        src/BuildingBlocks/EShop.BuildingBlocks.Infrastructure/Authorization/RolePermissionBundles.cs
          1 x public const string AdminRole = "Admin";
          1 x [AdminRole] = EShopPermissions.All.ToHashSet(StringComparer.Ordinal)
        src/Services/Identity/EShop.Identity.API/Infrastructure/HealthChecks/IdentityHealthChecks.cs
          1 x var adminRoleExists = await _roleManager.RoleExistsAsync("Admin");
        src/Services/Identity/EShop.Identity.API/Program.cs
          1 x options.TokenValidationParameters.RoleClaimType = ClaimTypes.Role;
        src/Services/Identity/EShop.Identity.Application/Roles/Commands/DeleteRole/DeleteRoleCommandHandler.cs
          1 x private static readonly string[] SystemRoles = ["Admin", "User"];
        src/Services/Identity/EShop.Identity.Infrastructure/Data/SeedData.cs
          1 x var roles = new[] { "Admin", "User" };
          1 x FirstName = "Admin",
          1 x await userManager.AddToRoleAsync(adminUser, "Admin");
        src/Services/Identity/EShop.Identity.Infrastructure/Services/TokenService.cs
          1 x claims.AddRange(roles.Select(role => new Claim(ClaimTypes.Role, role)));
        """;

    /// <summary>Reads a list above into the number of times each line of each file is expected.</summary>
    public static IReadOnlyDictionary<(string File, string Code), int> Parse(string list)
    {
        var expected = new Dictionary<(string File, string Code), int>();
        string? file = null;

        foreach (var line in list.Split('\n').Select(line => line.TrimEnd()).Where(line => line.Length > 0))
        {
            if (!char.IsWhiteSpace(line[0]))
            {
                file = line;
                continue;
            }

            var parts = line.Trim().Split(" x ", 2);
            if (file is null || parts.Length != 2 || !int.TryParse(parts[0], out var count) || count < 1)
            {
                throw new FormatException($"'{line}' is not 'count x code' under a file name.");
            }

            expected.Add((file, parts[1]), count);
        }

        return expected;
    }

    /// <summary>The same format, from checks that were found; a failing test prints it ready to compare.</summary>
    public static string Format(IEnumerable<RoleCheck> checks)
        => string.Join('\n', checks
            .GroupBy(check => check.File)
            .SelectMany(file => file
                .GroupBy(check => check.Code)
                .Select(line => $"  {line.Count()} x {line.Key}")
                .Prepend(file.Key)));
}
