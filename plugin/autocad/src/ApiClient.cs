using System;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading.Tasks;

namespace BimCheck.AutoCad
{
    /// <summary>Thin client for the local engine's REST API (docs/CONTRACTS.md section 7).</summary>
    internal sealed class ApiClient
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        private readonly string _base;

        public ApiClient(string baseUrl) { _base = baseUrl.TrimEnd('/'); }

        public async Task<string> CreateProjectAsync(string name)
        {
            var r = await Http.PostAsync(_base + "/api/projects",
                new StringContent(JsonSerializer.Serialize(new { name }), System.Text.Encoding.UTF8, "application/json")).ConfigureAwait(false);
            var body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!r.IsSuccessStatusCode) throw new InvalidOperationException("Could not create the project: " + Short(body));
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.GetProperty("id").GetString()!;
        }

        public async Task<bool> ProjectExistsAsync(string id)
        {
            try { return (await Http.GetAsync($"{_base}/api/projects/{Uri.EscapeDataString(id)}").ConfigureAwait(false)).IsSuccessStatusCode; }
            catch { return false; }
        }

        /// <summary>Uploads the drawing export; the engine re-reads it and re-checks. Returns the counts for the command line.</summary>
        public async Task<Summary> UploadDrawingAsync(string projectId, string fileName, byte[] json)
        {
            using var form = new MultipartFormDataContent();
            var file = new ByteArrayContent(json);
            file.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            form.Add(file, "file", fileName + ".json");
            var r = await Http.PostAsync($"{_base}/api/projects/{Uri.EscapeDataString(projectId)}/drawing", form).ConfigureAwait(false);
            var body = await r.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (!r.IsSuccessStatusCode) throw new InvalidOperationException("The engine could not read the drawing: " + Short(body));
            return Summary.From(body);
        }

        public string ProjectUrl(string projectId) => $"{_base}/#/{Uri.EscapeDataString(projectId)}";

        private static string Short(string s) => s.Length > 400 ? s.Substring(0, 400) + "..." : s;

        internal sealed class Summary
        {
            public int Violations, Reviews, Passes;

            public static Summary From(string body)
            {
                var s = new Summary();
                try
                {
                    using var d = JsonDocument.Parse(body);
                    if (d.RootElement.TryGetProperty("summary", out var sm))
                    {
                        s.Violations = Int(sm, "violation");
                        s.Reviews = Int(sm, "review");
                        s.Passes = Int(sm, "pass");
                    }
                }
                catch { /* counts are cosmetic */ }
                return s;
            }

            private static int Int(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
        }
    }
}
