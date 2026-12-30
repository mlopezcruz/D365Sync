using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Net;


namespace D365Sync.Core;

public sealed record Account(Guid AccountId, string? Name, string? AccountNumber, string? Telephone1, string? Address1_City);

public sealed record WhoAmIResponse(Guid UserId, Guid BusinessUnitId, Guid OrganizationId);

public sealed record ODataPage<T>(
    List<T> Value,
    [property: JsonPropertyName("@odata.nextLink")] string? NextLink);


public enum UpsertResult { Created, Updated }

public sealed class DataverseClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<WhoAmIResponse> WhoAmIAsync(CancellationToken ct = default)
        => (await http.GetFromJsonAsync<WhoAmIResponse>("WhoAmI", Json, ct))!;

    // Streams every row, following @odata.nextLink page by page.
    public async IAsyncEnumerable<T> QueryAsync<T>(
        string query, int pageSize = 500,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? next = query;
        while (next is not null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, next);
            request.Headers.Add("Prefer", $"odata.maxpagesize={pageSize}");

            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();

            var page = await response.Content.ReadFromJsonAsync<ODataPage<T>>(Json, ct);
            foreach (var row in page!.Value)
                yield return row;

            next = page.NextLink;   // absolute URL, or null on the last page
        }
    }

    // PATCH by alternate key: creates the row if the key is new, updates it otherwise.
    public async Task<UpsertResult> UpsertAsync(
        string entitySet, string keyName, string keyValue, object body, CancellationToken ct = default)
    {
        var key = Uri.EscapeDataString(keyValue.Replace("'", "''"));
        using var request = new HttpRequestMessage(HttpMethod.Patch,
            $"{entitySet}({keyName}='{key}')?$select={keyName}")
        {
            Content = JsonContent.Create(body, options: Json)
        };
        request.Headers.Add("Prefer", "return=representation");

        using var response = await http.SendAsync(request, ct);
        await EnsureSuccessAsync(response, ct);
        return response.StatusCode == HttpStatusCode.Created ? UpsertResult.Created : UpsertResult.Updated;
    }

    // Dataverse puts the real reason in the response body; EnsureSuccessStatusCode() throws it away.
    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(ct);
        throw new HttpRequestException(
            $"Dataverse returned {(int)response.StatusCode}: {body}", null, response.StatusCode);
    }

    // Returns null if the row no longer exists (deleted after the event fired).
    public async Task<T?> GetByIdAsync<T>(string entitySet, Guid id, string select, CancellationToken ct = default)
    {
        using var response = await http.GetAsync($"{entitySet}({id})?$select={select}", ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return default;
        await EnsureSuccessAsync(response, ct);
        return await response.Content.ReadFromJsonAsync<T>(Json, ct);
    }
}
