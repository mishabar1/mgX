using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace MG.Server.Services
{
    /// <summary>
    /// A language model, through OpenRouter: one question in, one JSON answer out. Game flows use
    /// it to decide what an AI player does (BaseGameFlow.PrepareAI).
    ///
    /// The key comes from the environment (OPENROUTER_API_KEY) and is never in the repository;
    /// without it <see cref="On"/> is false and every game plays by its own built-in rules.
    /// The model is a setting, "Llm:Model" (appsettings.json, or the environment: Llm__Model).
    /// "Llm:Url" exists for the test (Client/e2e/llm.mjs), which points it at a stand-in.
    /// Every call is logged with its time, tokens and cost.
    /// </summary>
    public static class Llm
    {
        private static readonly HttpClient Http = new();
        private static string? _key;
        private static string _model = "";
        private static string _url = "";
        private static int _deadlineSeconds = 20;

        public static bool On => !string.IsNullOrEmpty(_key) && !string.IsNullOrEmpty(_model);

        public static void Configure(IConfiguration config)
        {
            _key = config["OPENROUTER_API_KEY"];
            _model = config["Llm:Model"] ?? "";
            _url = config["Llm:Url"] ?? "https://openrouter.ai/api/v1/chat/completions";
            _deadlineSeconds = config.GetValue("Llm:DeadlineSeconds", 20);
            Console.WriteLine(On ? $"[llm] on, model {_model}" : "[llm] off (no OPENROUTER_API_KEY): AI players use their built-in rules");
        }

        /// <summary>
        /// Ask, and get the answer as JSON that keeps to <paramref name="schema"/> (a JSON Schema
        /// object). Null when the model is off, late, or answered something unusable: the caller
        /// always has its own way to decide.
        /// </summary>
        public static async Task<JsonElement?> Ask(string task, string system, string user, object schema)
        {
            if (!On) return null;
            var clock = Stopwatch.StartNew();
            try
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(_deadlineSeconds));
                using var request = new HttpRequestMessage(HttpMethod.Post, _url)
                {
                    Content = JsonContent.Create(new
                    {
                        model = _model,
                        messages = new object[]
                        {
                            new { role = "system", content = system },
                            new { role = "user", content = user },
                        },
                        reasoning = new { enabled = false },        // a quick decision, not an essay
                        response_format = new { type = "json_schema", json_schema = new { name = "answer", strict = true, schema } },
                        provider = new { require_parameters = true },   // only providers that keep to the schema
                    }),
                };
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _key);

                using var response = await Http.SendAsync(request, deadline.Token);
                var text = await response.Content.ReadAsStringAsync(deadline.Token);
                if (!response.IsSuccessStatusCode)
                {
                    Console.WriteLine($"[llm] {task} refused: {(int)response.StatusCode} {Short(text)}");
                    return null;
                }

                using var doc = JsonDocument.Parse(text);
                var content = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
                var answer = JsonDocument.Parse(content).RootElement.Clone();

                var usage = doc.RootElement.TryGetProperty("usage", out var u) ? u : default;
                string Used(string name) => usage.ValueKind == JsonValueKind.Object && usage.TryGetProperty(name, out var v) ? v.ToString() : "?";
                Console.WriteLine($"[llm] {task} model={_model} ms={clock.ElapsedMilliseconds} in={Used("prompt_tokens")} out={Used("completion_tokens")} cost={Used("cost")} answer={Short(content)}");
                return answer;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[llm] {task} failed after {clock.ElapsedMilliseconds}ms: {ex.GetType().Name} {Short(ex.Message)}");
                return null;
            }
        }

        private static string Short(string s) => s.Length <= 300 ? s.ReplaceLineEndings(" ") : s.Substring(0, 300).ReplaceLineEndings(" ") + "…";
    }
}
