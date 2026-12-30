using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Dalamud.Bindings.ImGui;

namespace SyncFlow;

public sealed partial class Plugin
{
    private TcpListener? webListener;
    private CancellationTokenSource? webCts;
    private Task? webLoop;
    private int webUiPort = 17890;
    private int activeWebPort;
    private bool webUiAutoStart;
    private string webUiError = "";

    private bool WebUiRunning => webListener != null;
    private string WebUiUrl => activeWebPort > 0 ? $"http://127.0.0.1:{activeWebPort}/" : "";

    private void WebUiBar()
    {
        if (!WebUiRunning)
        {
            if (ImGui.Button("开启 WebUI"))
                StartWebUi(persist: true);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(76);
            int p = webUiPort;
            if (ImGui.InputInt("端口##webport", ref p, 0, 0))
            {
                webUiPort = Math.Clamp(p, 1024, 65535);
                Save();
            }
            ImGui.SameLine();
            ImGui.TextDisabled("可在浏览器中可视化选择、导入和删除节点");
        }
        else
        {
            ImGui.TextColored(new Vector4(.50f, .87f, .65f, 1), $"WebUI 运行中 · {WebUiUrl}");
            ImGui.SameLine();
            if (ImGui.SmallButton("浏览器打开"))
            {
                try { Process.Start(new ProcessStartInfo(WebUiUrl) { UseShellExecute = true }); }
                catch { webUiError = "无法自动唤起浏览器，请点击复制地址手动打开。"; }
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("复制地址"))
            {
                ImGui.SetClipboardText(WebUiUrl);
                hint = $"已复制 WebUI 地址：{WebUiUrl}";
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("关闭 WebUI"))
                StopWebUi(persist: true);
        }
        if (webUiError.Length > 0)
            ImGui.TextColored(new Vector4(.95f, .45f, .45f, 1), webUiError);
    }

    private void StartWebUi(bool persist)
    {
        if (webListener != null) return;
        webUiError = "";
        TcpListener? bound = null;
        int chosenPort = 0;
        int basePort = Math.Clamp(webUiPort, 1024, 65520);
        for (int offset = 0; offset < 10; offset++)
        {
            int candidate = basePort + offset;
            var listener = new TcpListener(IPAddress.Loopback, candidate);
            try
            {
                listener.Start();
                bound = listener;
                chosenPort = candidate;
                break;
            }
            catch
            {
                try { listener.Stop(); } catch { }
            }
        }
        if (bound == null)
        {
            webUiError = $"无法监听端口 {basePort}..{basePort + 9}，请更换端口重试。";
            return;
        }
        webListener = bound;
        activeWebPort = chosenPort;
        webCts = new CancellationTokenSource();
        var ct = webCts.Token;
        webLoop = Task.Run(() => AcceptLoopAsync(bound, ct), ct);
        if (persist)
        {
            webUiAutoStart = true;
            Save();
        }
    }

    private void StopWebUi(bool persist)
    {
        if (webCts != null)
        {
            try { webCts.Cancel(); } catch { }
            webCts.Dispose();
            webCts = null;
        }
        if (webListener != null)
        {
            try { webListener.Stop(); } catch { }
            webListener = null;
        }
        activeWebPort = 0;
        webLoop = null;
        webUiError = "";
        if (persist)
        {
            webUiAutoStart = false;
            Save();
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch { await Task.Delay(50, ct).ConfigureAwait(false); continue; }

            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            client.ReceiveTimeout = 8000;
            client.SendTimeout = 8000;
            using var stream = client.GetStream();
            try
            {
                var req = await ReadHttpRequestAsync(stream, ct).ConfigureAwait(false);
                if (req == null) return;

                if (!req.Headers.TryGetValue("host", out var host) ||
                    (!host.Equals($"127.0.0.1:{activeWebPort}", StringComparison.OrdinalIgnoreCase) &&
                     !host.Equals($"localhost:{activeWebPort}", StringComparison.OrdinalIgnoreCase)) ||
                    (req.Method == "POST" && (!req.Headers.TryGetValue("origin", out var from) ||
                        !from.Equals($"http://{host}", StringComparison.OrdinalIgnoreCase))))
                {
                    await WriteJsonAsync(stream, 403, new { ok = false, error = "仅限本机页面操作" }, ct).ConfigureAwait(false);
                    return;
                }

                // Strictly reject cross-origin browser requests to prevent CSRF from other tabs
                if (req.Headers.TryGetValue("origin", out var origin) && origin.Length > 0)
                {
                    bool allowed = origin.Equals($"http://127.0.0.1:{activeWebPort}", StringComparison.OrdinalIgnoreCase)
                                || origin.Equals($"http://localhost:{activeWebPort}", StringComparison.OrdinalIgnoreCase);
                    if (!allowed)
                    {
                        await WriteResponseAsync(stream, 403, "application/json; charset=utf-8",
                            JsonSerializer.SerializeToUtf8Bytes(new { ok = false, error = "Forbidden origin" }), ct).ConfigureAwait(false);
                        return;
                    }
                }

                if (req.Method == "GET" && (req.Path == "/" || req.Path == "/index.html"))
                {
                    await WriteResponseAsync(stream, 200, "text/html; charset=utf-8", WebUiHtml.PageBytes, ct).ConfigureAwait(false);
                    return;
                }

                if (req.Method == "GET" && req.Path is "/icon.png" or "/favicon.ico")
                {
                    await WriteResponseAsync(stream, 200, "image/png", WebUiHtml.IconBytes, ct).ConfigureAwait(false);
                    return;
                }

                if (req.Method == "GET" && req.Path == "/api/state")
                {
                    var state = await RunOnUiAsync(BuildStateSnapshot, ct).ConfigureAwait(false);
                    await WriteJsonAsync(stream, 200, state, ct).ConfigureAwait(false);
                    return;
                }

                if (req.Method == "POST" && req.Path.StartsWith("/api/", StringComparison.Ordinal))
                {
                    JsonElement body = default;
                    if (req.Body.Length > 0)
                    {
                        using var doc = JsonDocument.Parse(req.Body);
                        body = doc.RootElement.Clone();
                    }
                    var (status, payload) = await DispatchApiPostAsync(req.Path, body, ct).ConfigureAwait(false);
                    await WriteJsonAsync(stream, status, payload, ct).ConfigureAwait(false);
                    return;
                }

                await WriteJsonAsync(stream, 404, new { ok = false, error = "Not Found" }, ct).ConfigureAwait(false);
            }
            catch (Exception)
            {
                try
                {
                    await WriteJsonAsync(stream, 500, new { ok = false, error = "本地请求未完成" }, ct).ConfigureAwait(false);
                }
                catch { }
            }
        }
    }

    private sealed record HttpReq(string Method, string Path, Dictionary<string, string> Headers, byte[] Body);

    private static async Task<HttpReq?> ReadHttpRequestAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[8192];
        using var ms = new MemoryStream();
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            int n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            if (n <= 0) return null;
            ms.Write(buf, 0, n);
            if (ms.Length > 65536) return null;
            var arr = ms.GetBuffer();
            int len = (int)ms.Length;
            for (int i = 0; i <= len - 4; i++)
            {
                if (arr[i] == '\r' && arr[i + 1] == '\n' && arr[i + 2] == '\r' && arr[i + 3] == '\n')
                {
                    headerEnd = i;
                    break;
                }
            }
        }

        var rawBuf = ms.GetBuffer();
        int totalRead = (int)ms.Length;
        string headerText = Encoding.ASCII.GetString(rawBuf, 0, headerEnd);
        var lines = headerText.Split("\r\n");
        if (lines.Length == 0) return null;
        var reqParts = lines[0].Split(' ');
        if (reqParts.Length < 2) return null;
        string method = reqParts[0].ToUpperInvariant();
        string fullTarget = reqParts[1];
        int qIdx = fullTarget.IndexOf('?');
        string path = qIdx >= 0 ? fullTarget[..qIdx] : fullTarget;

        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int c = lines[i].IndexOf(':');
            if (c > 0)
                headers[lines[i][..c].Trim()] = lines[i][(c + 1)..].Trim();
        }

        int contentLen = 0;
        if (headers.TryGetValue("content-length", out var clStr) && int.TryParse(clStr, out var cl))
            contentLen = Math.Clamp(cl, 0, Subscription.Limit + 65536);

        int bodyStart = headerEnd + 4;
        int alreadyHave = totalRead - bodyStart;
        byte[] body = contentLen == 0 ? [] : new byte[contentLen];
        if (contentLen > 0)
        {
            int copied = Math.Min(alreadyHave, contentLen);
            if (copied > 0) Buffer.BlockCopy(rawBuf, bodyStart, body, 0, copied);
            while (copied < contentLen)
            {
                int n = await stream.ReadAsync(body.AsMemory(copied, contentLen - copied), ct).ConfigureAwait(false);
                if (n <= 0) break;
                copied += n;
            }
        }
        return new HttpReq(method, path, headers, body);
    }

    private static async Task WriteJsonAsync(NetworkStream stream, int code, object obj, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(obj);
        await WriteResponseAsync(stream, code, "application/json; charset=utf-8", bytes, ct).ConfigureAwait(false);
    }

    private static async Task WriteResponseAsync(NetworkStream stream, int code, string contentType, byte[] body, CancellationToken ct)
    {
        string reason = code switch { 200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", _ => "Error" };
        string header = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n";
        var hBytes = Encoding.ASCII.GetBytes(header);
        await stream.WriteAsync(hBytes, ct).ConfigureAwait(false);
        if (body.Length > 0)
            await stream.WriteAsync(body, ct).ConfigureAwait(false);
        await stream.FlushAsync(ct).ConfigureAwait(false);
    }

    private static string Str(JsonElement el, string prop)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    private static bool Bool(JsonElement el, string prop)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && (v.ValueKind == JsonValueKind.True || v.ValueKind == JsonValueKind.False) && v.GetBoolean();
    private static int Int(JsonElement el, string prop)
        => el.ValueKind == JsonValueKind.Object && el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : -1;

    private async Task<(int Status, object Payload)> DispatchApiPostAsync(string path, JsonElement body, CancellationToken ct)
    {
        return await RunOnUiAsync<(int, object)>(() =>
        {
            if (TestingNodes && path != "/api/trial/cancel" && path != "/api/login/stop")
                return (400, new {ok = false, error = "测速中，请先取消或等待结果。", state = BuildStateSnapshot()});
            string? err = path switch
            {
                "/api/trial/start" => BeginTrial(Bool(body,"all"), Int(body,"limit"), Bool(body,"start")),
                "/api/trial/cancel" => CancelTrial(),
                "/api/login/start" => LoginAction(true),
                "/api/login/stop" => LoginAction(false),
                "/api/routing" => ChangeRouting(Bool(body,"adaptive"), Int(body,"seconds")),
                "/api/host" => ChangeHost(Str(body,"session"), Str(body,"host"), Str(body,"action"), Int(body,"index")),
                "/api/direct" => SetAddDirect(Bool(body, "enabled")),
                "/api/downloads/start" => EnableDownloads(),
                "/api/downloads/stop" => StopFromApi(),
                "/api/sources/import-url" => StartImportUrl(Str(body, "url"), Str(body, "name"), remember: Bool(body, "remember")),
                "/api/sources/import-raw" => StartImportRaw(Str(body, "text"), Str(body, "name"), Bool(body, "remember")),
                "/api/sources/refresh" => RefreshSavedSource(Str(body, "key")),
                "/api/sources/delete" => DeleteSource(Str(body, "key")),
                "/api/sources/restore" => RestoreHiddenNodes(Str(body, "key")),
                "/api/nodes/select" => ToggleSavedNode(Str(body, "sourceKey"), Int(body, "id"), Bool(body, "selected")),
                "/api/nodes/delete" => DeleteSavedNode(Str(body, "sourceKey"), Int(body, "id")),
                "/api/nodes/clear-selection" => ClearAllSelections(),
                "/api/manual/add" => AddManualNode(Str(body, "address"), Str(body, "user"), Str(body, "password")),
                "/api/manual/select" => ToggleManualNode(Str(body, "address"), Bool(body, "selected")),
                "/api/manual/auth" => UpdateManualAuth(Str(body, "address"), Str(body, "user"), Str(body, "password")),
                "/api/manual/delete" => DeleteManualNode(Str(body, "address")),
                _ => "__NOT_FOUND__"
            };

            if (err == "__NOT_FOUND__") return (404, new { ok = false, error = "Unknown endpoint" });
            var snap = BuildStateSnapshot();
            if (err != null) return (400, new { ok = false, error = err, state = snap });
            return (200, new { ok = true, state = snap });
        }, ct).ConfigureAwait(false);
    }

    private string? StopFromApi()
    {
        DisableDownloads("已关闭，现有传输会自然结束。");
        return null;
    }

    private object BuildStateSnapshot()
    {
        UpdateStatus();
        return new
        {
            lightless = ll,
            running = bridge != null,
            importing = importing != null,
            testing = pending != null || TestingNodes || measuring != null,
            trial = new { running = TestingNodes, done = TrialDone, count = trialTargets?.Length ?? 0,
                info = trialMessage, rows = trialRows ?? [] },
            loginState = new { active = login != null || loginOnLoad, pending = measuring != null || loginOnLoad,
                inUse = login?.Session?.InUse == true, info = loginText, rows = loginReport ?? [] },
            addDirect,
            adaptive,
            refreshSeconds,
            routingSession,
            hosts = bridge?.Router.Snapshot() ?? [],
            totalSelected = Total,
            maxSelected = MaxSelectedProxies,
            totalLanes = Total + (addDirect ? 1 : 0),
            message,
            hint,
            webUiUrl = WebUiUrl,
            stats = stats == null ? null : new
            {
                eligible = stats.Eligible,
                peak = stats.Peak,
                bypassed = stats.Bypassed,
                lanes = stats.Lanes.Select(l => new
                {
                    name = l.Name,
                    active = l.Active,
                    completed = l.Completed,
                    failures = l.Failures,
                    mib = Math.Round(l.Bytes / 1048576d, 2),
                    lastSec = Math.Round(l.LastMilliseconds / 1000d, 2),
                }).ToArray()
            },
            sources = savedSources.Select(s => new
            {
                key = s.Key,
                name = s.Name,
                remember = s.Remember,
                hasUrl = !string.IsNullOrWhiteSpace(s.Url),
                format = s.Format,
                rejected = s.Rejected,
                updatedAt = s.UpdatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                hiddenCount = s.Nodes.Count(n => n.Deleted),
                nodes = s.Nodes.Where(n => !n.Deleted).Select(n => new
                {
                    id = n.Id,
                    name = n.Name,
                    kind = n.Kind,
                    reason = n.Reason,
                    selected = n.Selected,
                }).ToArray()
            }).ToArray(),
            manualNodes = nodes.Select(n => new
            {
                address = n.Route.Persisted,
                label = n.Route.Label,
                selected = n.Selected,
                hasUser = n.User.Length > 0,
                hasPassword = n.Password.Length > 0,
            }).ToArray()
        };
    }
}
