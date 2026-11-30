using System.Net.Http;
using System.Text.Json.Nodes;
using Alondra1.Core.Cloud;
using Alondra1.Core.Telemetry;

namespace Alondra1.App.Cloud;

/// <summary>
/// POST /v1/telemetry/events: events recorded signed in with the account's token (the server derives the account key;
/// an invalid session is refused, never counted as a guest); events recorded as a guest without one.
/// </summary>
public sealed class CloudUsageTransport(CloudAccount account) : IUsageStatisticsTransport
{
    public async Task<UsageSendOutcome> SendAsync(JsonObject body, bool asAccount, CancellationToken ct)
    {
        try
        {
            if (asAccount)
                await account.Api.CallAsync(HttpMethod.Post, "/v1/telemetry/events", body, null, ct).ConfigureAwait(false);
            else
                await account.Api.AnonymousAsync(HttpMethod.Post, "/v1/telemetry/events", body, ct).ConfigureAwait(false);
            return UsageSendOutcome.Accepted;
        }
        catch (CloudApiException e)
        {
            return e.Status switch { 400 => UsageSendOutcome.Invalid, 429 => UsageSendOutcome.RateLimited, _ => UsageSendOutcome.Retry };
        }
    }
}
