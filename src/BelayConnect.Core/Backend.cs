using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using BelayConnect.Protocol;

namespace BelayConnect.Core;

public enum PollResult { Pending, SlowDown, Denied, Expired, Enrolled }

/// <summary>The endpoint's four calls to Belay, over public HTTPS. Redirects are not followed.</summary>
public sealed class BackendClient(HttpClient http)
{
    public const string ClientId = "belay-connect";
    public const string EnrollScope = "connect.enroll";
    private const string DeviceGrant = "urn:ietf:params:oauth:grant-type:device_code";

    private sealed record Token(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("token_type")] string TokenType, Enrollment Enrollment);

    private sealed record OAuthError(string Error);

    /// <summary>RFC 8628 section 3.1. The keys are committed to before the server chooses its challenge.</summary>
    public async Task<DeviceAuthorization> AuthorizeAsync(SignedEnvelope enrollment, CancellationToken ct)
    {
        using var answer = await FormAsync("device/authorize", new()
        {
            ["client_id"] = ClientId, ["scope"] = EnrollScope, ["enrollment"] = JsonSerializer.Serialize(enrollment, Wire.Json),
        }, ct);
        if (!answer.IsSuccessStatusCode) throw new ProtocolException("enrollment_unavailable");
        return Wire.Decode<DeviceAuthorization>(await answer.Content.ReadAsByteArrayAsync(ct));
    }

    /// <summary>RFC 8628 section 3.4, with proof that this device holds the approved keys.</summary>
    public async Task<(PollResult, Enrollment?)> PollAsync(string deviceCode, SignedEnvelope proof, CancellationToken ct)
    {
        using var answer = await FormAsync("device/token", new()
        {
            ["grant_type"] = DeviceGrant, ["client_id"] = ClientId, ["device_code"] = deviceCode,
            ["proof"] = JsonSerializer.Serialize(proof, Wire.Json),
        }, ct);
        var body = await answer.Content.ReadAsByteArrayAsync(ct);
        if (answer.IsSuccessStatusCode) return (PollResult.Enrolled, Wire.Decode<Token>(body).Enrollment);
        if (answer.StatusCode != HttpStatusCode.BadRequest) throw new HttpRequestException("enrollment_unavailable");
        return (Wire.Decode<OAuthError>(body).Error switch
        {
            "authorization_pending" => PollResult.Pending,
            "slow_down" => PollResult.SlowDown,
            "expired_token" => PollResult.Expired,
            _ => PollResult.Denied,
        }, null);
    }

    /// <summary>Null when Belay does not know the key that signed the request.</summary>
    public async Task<SignedEnvelope?> SyncAsync(SignedEnvelope request, CancellationToken ct)
    {
        using var answer = await http.PostAsJsonAsync("device/sync", request, Wire.Json, ct);
        if (answer.StatusCode == HttpStatusCode.Unauthorized) return null;
        answer.EnsureSuccessStatusCode();
        return Wire.Decode<SignedEnvelope>(await answer.Content.ReadAsByteArrayAsync(ct));
    }

    private async Task<HttpResponseMessage> FormAsync(string path, Dictionary<string, string> form, CancellationToken ct)
    {
        using var content = new FormUrlEncodedContent(form);
        return await http.PostAsync(path, content, ct);
    }
}
