using EShop.BuildingBlocks.Infrastructure.Authorization;

namespace EShop.BuildingBlocks.UnitTests.Authorization;

/// <summary>
/// <see cref="EShopPermissions.MissingReads"/>: a role that may act on data has to be able to open it, because holding a
/// write permission does not grant the read one.
/// </summary>
[TestFixture]
public class PermissionReadRuleTests
{
    [Test]
    public void AWriteWithoutItsRead_IsReported()
    {
        Assert.That(
            EShopPermissions.MissingReads([EShopPermissions.OrdersWrite, EShopPermissions.CatalogRead]),
            Is.EqualTo(new[] { EShopPermissions.OrdersRead }));
    }

    [Test]
    public void OneReadNeededTwice_IsReportedOnce()
    {
        Assert.That(
            EShopPermissions.MissingReads([EShopPermissions.PaymentsRefund, EShopPermissions.PaymentsWrite]),
            Is.EqualTo(new[] { EShopPermissions.PaymentsRead }));
    }

    [Test]
    public void ACompleteSet_AnEmptySet_AndReadsAlone_MissNothing()
    {
        Assert.Multiple(() =>
        {
            Assert.That(EShopPermissions.MissingReads(EShopPermissions.All), Is.Empty);
            Assert.That(EShopPermissions.MissingReads([]), Is.Empty);
            Assert.That(EShopPermissions.MissingReads([EShopPermissions.OrdersRead, EShopPermissions.SystemManage]), Is.Empty);
        });
    }

    [Test]
    public void EveryPermission_IsARead_OrHasOne_OrIsKnownToNeedNone()
    {
        // A new permission that acts on data must get an entry in RequiredRead, or be added here on purpose.
        string[] actsOnNoReadableData = [EShopPermissions.SystemManage];

        var unclassified = EShopPermissions.All
            .Where(permission => !permission.EndsWith(".read", StringComparison.Ordinal))
            .Except(EShopPermissions.RequiredRead.Keys)
            .Except(actsOnNoReadableData);

        Assert.That(unclassified, Is.Empty);
    }

    [Test]
    public void TheRule_NamesOnlyPermissionsThatExist_AndPointsAtReads()
    {
        Assert.Multiple(() =>
        {
            Assert.That(EShopPermissions.RequiredRead.Keys, Is.SubsetOf(EShopPermissions.All));
            Assert.That(EShopPermissions.RequiredRead.Values.Distinct(), Is.SubsetOf(EShopPermissions.All));
            Assert.That(EShopPermissions.RequiredRead.Values, Has.All.EndsWith(".read"));
        });
    }
}
