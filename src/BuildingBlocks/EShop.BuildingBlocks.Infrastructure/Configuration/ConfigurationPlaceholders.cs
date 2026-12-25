namespace EShop.BuildingBlocks.Infrastructure.Configuration;

/// <summary>
/// How this repository marks a setting nobody has filled in yet. The startup guards refuse a value containing one of
/// these outside Development and Testing, Sandbox included, because Sandbox is deployed and reachable.
///
/// <para>
/// <b>Why it is shared.</b> The services once carried copies of the list and the copies drifted: two of them missed
/// <c>LOCAL_</c> and <c>REPLACE_WITH_</c>, so a placeholder that stopped one service booted another.
/// </para>
/// </summary>
public static class ConfigurationPlaceholders
{
    /// <summary>
    /// Matched case-insensitively, anywhere in the value. Each appears in this repository's tracked configuration or
    /// templates.
    /// </summary>
    public static IReadOnlyList<string> Patterns { get; } =
        ["#{", "CHANGE_ME", "LOCAL_", "REPLACE_WITH_", "YOUR_", "TestKey", "placeholder"];
}
