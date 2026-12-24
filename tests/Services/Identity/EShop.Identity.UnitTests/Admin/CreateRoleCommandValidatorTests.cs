using EShop.Identity.Application.Roles.Commands.CreateRole;
using EShop.Identity.Infrastructure.Security;

namespace EShop.Identity.UnitTests.Admin;

[TestFixture]
public class CreateRoleCommandValidatorTests
{
    /// <summary>
    /// "Admin " used to be accepted: a second role, without any permission, that no list could tell from <c>Admin</c>.
    /// </summary>
    [TestCase("Shift lead", true)]
    [TestCase("Admin ", false)]
    [TestCase(" Admin", false)]
    [TestCase("   ", false)]
    public void AName_MayHoldSpaces_ButNotAtItsEnds(string name, bool accepted)
    {
        var result = new CreateRoleCommandValidator(new PermissionVocabulary()).Validate(new CreateRoleCommand { Name = name });

        Assert.That(result.IsValid, Is.EqualTo(accepted));
    }
}
