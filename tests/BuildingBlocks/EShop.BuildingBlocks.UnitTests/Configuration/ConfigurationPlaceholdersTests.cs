using EShop.BuildingBlocks.Infrastructure.Configuration;

namespace EShop.BuildingBlocks.UnitTests.Configuration;

/// <summary>
/// The list was once copied into four services and the copies drifted, so it is pinned here: dropping an entry would let
/// that placeholder through every startup guard that uses it.
/// </summary>
[TestFixture]
public class ConfigurationPlaceholdersTests
{
    [Test]
    public void TheList_HoldsEveryPlaceholderThisRepositoryUses()
        => Assert.That(ConfigurationPlaceholders.Patterns,
            Is.EquivalentTo(new[] { "#{", "CHANGE_ME", "LOCAL_", "REPLACE_WITH_", "YOUR_", "TestKey", "placeholder" }));
}
