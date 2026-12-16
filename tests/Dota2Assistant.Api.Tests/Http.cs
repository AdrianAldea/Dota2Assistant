using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Dota2Assistant.Api.Tests;

/// <summary>Small helpers for calling the in-memory app.</summary>
public static class Http
{
    public static Task<HttpResponseMessage> PostJson(this HttpClient http, string url, string json) =>
        http.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"));

    public static Task<HttpResponseMessage> PostObject<T>(this HttpClient http, string url, T body) =>
        http.PostAsJsonAsync(url, body);

    public static async Task<JsonElement> Json(this HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    /// <summary>Sends a game state as Dota would.</summary>
    public static async Task Gsi(this HttpClient http, string json)
    {
        using var response = await http.PostJson("/gsi", json);
        response.EnsureSuccessStatusCode();
    }

    public static IEnumerable<string> Strings(this JsonElement array) => array.EnumerateArray().Select(e => e.GetString()!);
}
