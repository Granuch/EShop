using System.Net;
using System.Text.Json;

namespace EShop.Identity.IntegrationTests.Helpers;

internal static class ProblemReader
{
    /// <summary>
    /// Asserts the status and the <c>errorCode</c> together. The code is what tells a rule's refusal from a policy's: both
    /// answer 403, and a test that looked at the status alone would pass without the rule.
    /// </summary>
    public static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string errorCode)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.That(response.StatusCode, Is.EqualTo(status), body);

        using var problem = JsonDocument.Parse(body);
        Assert.That(problem.RootElement.GetProperty("errorCode").GetString(), Is.EqualTo(errorCode), body);
    }
}
