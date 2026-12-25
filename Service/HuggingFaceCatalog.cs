using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Service;

/// <summary>Reads model metadata from the Hugging Face Hub. Expects BaseAddress https://huggingface.co/ and no auto-redirect.</summary>
public class HuggingFaceCatalog(HttpClient http) : IModelCatalog
{
    public async Task<ModelLookup> LookupAsync(string model, string? hfToken, CancellationToken ct)
    {
        try
        {
            // The Hub answers 401 both for missing repos and for private ones the token can't see.
            using var info = await GetAsync($"api/models/{model}", hfToken, ct);
            if (info.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Unauthorized) return new(ModelLookupStatus.NotFound);
            if (!info.IsSuccessStatusCode) return new(ModelLookupStatus.Unknown);
            var parameters = JsonNode.Parse(await info.Content.ReadAsStringAsync(ct))?["safetensors"]?["parameters"]?.AsObject()
                .ToDictionary(p => p.Key, p => p.Value!.GetValue<long>()) ?? [];

            // Gated models: metadata is public, files need a token with access.
            using var res = await GetAsync($"{model}/resolve/main/config.json", hfToken, ct);
            if (res.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden) return new(ModelLookupStatus.NoAccess);
            var config = res.IsSuccessStatusCode ? JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) : null;
            config = config?["text_config"]?["num_hidden_layers"] is not null ? config["text_config"] : config;   // vision models

            int? Int(string name) => config?[name]?.GetValue<int>();
            var heads = Int("num_attention_heads");
            var headDim = Int("head_dim") ?? (heads > 0 ? Int("hidden_size") / heads : null);
            return new(ModelLookupStatus.Found,
                new ModelSpec(parameters, Int("num_hidden_layers"), Int("num_key_value_heads") ?? heads, headDim));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException
                                    && !ct.IsCancellationRequested)
        {
            return new(ModelLookupStatus.Unknown);
        }
    }

    public async Task<bool?> IsValidTokenAsync(string hfToken, CancellationToken ct)
    {
        try
        {
            using var res = await GetAsync("api/whoami-v2", hfToken, ct);
            return res.IsSuccessStatusCode ? true : res.StatusCode == HttpStatusCode.Unauthorized ? false : null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    // Follows redirects by hand: the Hub redirects file downloads within its own host, and HttpClient
    // would drop the token on the way. Redirects to other hosts are followed without it.
    private async Task<HttpResponseMessage> GetAsync(string url, string? hfToken, CancellationToken ct)
    {
        var token = hfToken;
        for (var hops = 0; ; hops++)
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (token is not null) req.Headers.Authorization = new("Bearer", token);
            var res = await http.SendAsync(req, ct);
            if (hops == 3 || (int)res.StatusCode is not (301 or 302 or 307 or 308) || res.Headers.Location is not { } next)
                return res;
            res.Dispose();
            if (next.IsAbsoluteUri) token = null;
            url = next.OriginalString;
        }
    }
}
