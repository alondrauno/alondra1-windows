using System.Text.Json.Nodes;
using Alondra1.Core.Cloud;

namespace Alondra1.Core.Planning;

/// <summary>A planning failure with the server's code and, for some codes, the extra fields of the error envelope.</summary>
public sealed class PlanningException(string code, string message, string? question = null, string? resetsAt = null) : Exception(message)
{
    public string Code { get; } = code;
    public string? Question { get; } = question;
    public string? ResetsAt { get; } = resetsAt;
}

/// <summary>
/// Plan for me over the cloud API: needs a signed-in account. The space is the synced one, or the personal space when
/// Cloud Sync is off. Only the user's typed request and the shown plan are sent.
/// </summary>
public sealed class PlanningClient(CloudAccount account, CloudSyncEngine? sync)
{
    public Task<bool> IsSignedInAsync(CancellationToken ct) => account.IsSignedInAsync(ct);

    private async Task<string> TenantAsync(CancellationToken ct) =>
        (sync is null ? null : await sync.TenantAsync(ct).ConfigureAwait(false)) ?? (await account.PersonalSpaceAsync(ct).ConfigureAwait(false)).Id;

    public Task<JsonObject> GenerateAsync(JsonObject body, CancellationToken ct) => Guarded(async () =>
        (JsonObject)(await account.Api.CallAsync(HttpMethod.Post, "/v1/planning/generate", body, await TenantAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false))["plan"]!);

    /// <summary>GET /v1/planning/quota: whether the space's plan includes Plan for me (quota.entitled).</summary>
    public Task<JsonObject> QuotaAsync(CancellationToken ct) => Guarded(async () =>
        await account.Api.CallAsync(HttpMethod.Get, "/v1/planning/quota", null, await TenantAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false));

    public Task<JsonObject> UsageAsync(CancellationToken ct) => Guarded(async () =>
        await account.Api.CallAsync(HttpMethod.Get, "/v1/planning/usage", null, await TenantAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false));

    private static async Task<T> Guarded<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (CloudApiException e)
        {
            static string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
            throw new PlanningException(e.Code, e.Message, S(e.Error?["question"]), S(e.Error?["resets_at"]));
        }
    }
}
