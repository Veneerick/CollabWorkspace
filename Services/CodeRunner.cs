using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace CollabWorkspace.Services;

/// <summary>Runs a workspace file through a Judge0 server (the free public one at ce.judge0.com by default) and publishes the result to everyone in the workspace.</summary>
public class CodeRunner
{
    // Language ids for Judge0 CE 1.13.x. Extension -> (id, display name, Monaco language).
    private static readonly Dictionary<string, (int Id, string Name)> Languages =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [".py"] = (71, "Python 3"),
            [".js"] = (63, "JavaScript (Node)"),
            [".ts"] = (74, "TypeScript"),
            [".cs"] = (51, "C#"),
            [".java"] = (62, "Java"),
            [".c"] = (50, "C"),
            [".cpp"] = (54, "C++"),
            [".go"] = (60, "Go"),
            [".rs"] = (73, "Rust"),
            [".rb"] = (72, "Ruby"),
            [".php"] = (68, "PHP"),
            [".sh"] = (46, "Bash"),
        };

    private const int MaxOutput = 20_000;

    private readonly HttpClient _http;
    private readonly WorkspaceService _svc;

    public CodeRunner(HttpClient http, WorkspaceService svc, IConfiguration config)
    {
        _http = http;
        _svc = svc;
        Enabled = config.GetValue("Judge0:Enabled", true);
    }

    /// <summary>False when running code is switched off (Judge0:Enabled=false).</summary>
    public bool Enabled { get; }

    public static bool CanRun(string fileName) => Languages.ContainsKey(Path.GetExtension(fileName));

    public static string? LanguageName(string fileName) =>
        Languages.TryGetValue(Path.GetExtension(fileName), out var l) ? l.Name : null;

    public async Task RunAsync(string workspaceId, string fileId, string participantId, string? stdin = null)
    {
        if (!Enabled) return;
        if (stdin is { Length: > 10_000 }) stdin = stdin[..10_000];
        var snap = _svc.Snapshot(workspaceId, fileId);
        if (snap is null) return;

        var by = _svc.Participants(workspaceId).FirstOrDefault(p => p.Id == participantId)?.Name ?? "someone";

        if (!Languages.TryGetValue(Path.GetExtension(snap.Name), out var lang))
        {
            _svc.FinishRun(workspaceId, new RunInfo(false, false, snap.Name, "", by, "Not runnable",
                $"Can't run \"{snap.Name}\". Supported extensions: {string.Join(" ", Languages.Keys)}", "", DateTime.UtcNow));
            return;
        }

        var started = new RunInfo(true, false, snap.Name, lang.Name, by, "Running...", "", "", DateTime.UtcNow);
        if (!_svc.TryBeginRun(workspaceId, started)) return; // someone else is already running

        RunInfo result;
        try
        {
            var body = new
            {
                source_code = Encode(snap.Content),
                language_id = lang.Id,
                stdin = string.IsNullOrEmpty(stdin) ? null : Encode(stdin),
            };
            using var resp = await _http.PostAsJsonAsync("submissions?base64_encoded=true&wait=true", body);

            if (resp.StatusCode == System.Net.HttpStatusCode.TooManyRequests)
            {
                result = Failed(started, "The code runner is busy (rate limit reached). Wait a few seconds and press Run again.");
            }
            else if (!resp.IsSuccessStatusCode)
            {
                var detail = await resp.Content.ReadAsStringAsync();
                result = Failed(started, $"Runner returned {(int)resp.StatusCode}. {Trim(detail)}");
            }
            else
            {
                var json = await resp.Content.ReadAsStringAsync();
                using var first = JsonDocument.Parse(json);
                var root = first.RootElement;

                // Some Judge0 servers ignore wait=true and only return a token: poll until it finishes.
                JsonDocument? polled = null;
                if (!IsFinished(root) && root.TryGetProperty("token", out var tokenEl) && tokenEl.GetString() is { } token)
                {
                    for (var i = 0; i < 25; i++)
                    {
                        await Task.Delay(1000);
                        polled?.Dispose();
                        using var pr = await _http.GetAsync($"submissions/{token}?base64_encoded=true");
                        if (!pr.IsSuccessStatusCode) continue;
                        polled = JsonDocument.Parse(await pr.Content.ReadAsStringAsync());
                        if (IsFinished(polled.RootElement)) break;
                    }
                    if (polled is not null) root = polled.RootElement;
                }

                using (polled)
                {
                    var statusId = root.GetProperty("status").GetProperty("id").GetInt32();
                    var statusText = root.GetProperty("status").GetProperty("description").GetString() ?? "";
                    var time = root.TryGetProperty("time", out var t) && t.ValueKind == JsonValueKind.String
                        ? t.GetString() + "s" : "";

                    var sb = new StringBuilder();
                    sb.Append(Decode(root, "compile_output"));
                    sb.Append(Decode(root, "stdout"));
                    sb.Append(Decode(root, "stderr"));
                    if (statusId != 3) sb.Append(Decode(root, "message"));

                    result = started with
                    {
                        Running = false,
                        Ok = statusId == 3,
                        Status = statusText,
                        Output = Trim(sb.ToString()),
                        Time = time,
                        At = DateTime.UtcNow,
                    };
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException)
        {
            result = Failed(started, ex is TaskCanceledException
                ? "The runner took too long to respond."
                : $"Can't reach the code runner at {_http.BaseAddress}. Check Judge0:BaseUrl and your internet connection.");
        }

        _svc.FinishRun(workspaceId, result);
    }

    // Judge0 status ids 1 (In Queue) and 2 (Processing) mean the result isn't ready yet.
    private static bool IsFinished(JsonElement root) =>
        root.TryGetProperty("status", out var st) && st.TryGetProperty("id", out var id) && id.GetInt32() > 2;

    private static RunInfo Failed(RunInfo started, string message) =>
        started with { Running = false, Ok = false, Status = "Runner error", Output = message, At = DateTime.UtcNow };

    private static string Encode(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));

    private static string Decode(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String) return "";
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(p.GetString() ?? "")); }
        catch (FormatException) { return ""; }
    }

    private static string Trim(string s) =>
        s.Length <= MaxOutput ? s : s[..MaxOutput] + "\n... output truncated";
}
