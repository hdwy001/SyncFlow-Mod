using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Configuration;
using Dalamud.Game.Command;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace SyncFlow;

[Serializable]
public sealed class Settings : IPluginConfiguration
{
    public int Version { get; set; } = 2;
    public List<string> Addresses { get; set; } = [];
    public List<string> SelectedAddresses { get; set; } = [];
    public bool AddDirect { get; set; }
    public bool Adaptive { get; set; } = true;
    public int RefreshSeconds { get; set; } = 180;
    public bool LoginStartup { get; set; }
    public bool WebUiEnabled { get; set; }
    public int WebUiPort { get; set; } = 17890;
}

public sealed partial class Plugin : IDalamudPlugin
{
    [PluginService] internal static IDalamudPluginInterface Pi { get; private set; } = null!;
    [PluginService] internal static ICommandManager Commands { get; private set; } = null!;
    private const string Cmd = "/syncflow";
    private const int MaxSelectedProxies = 5;
    private const int MaxManualNodes = 20;

    private sealed class Node(Route route)
    {
        public Route Route { get; } = route;
        public string User = "", Password = "";
        public bool Selected;
    }

    private readonly List<Node> nodes = [];
    private readonly ConcurrentQueue<Action> uiQueue = new();
    private string address = "", target = Subscription.PublicTest, hint = "", ll = "";
    private bool open, consent;
    private long refresh;
    private CancellationTokenSource? cts;
    private sealed record Batch(Sample[] Results, TimeSpan Time);
    private Task<Batch>? pending;
    private Batch? last;

    private string StorePath => Path.Combine(Pi.GetPluginConfigDirectory(), "subscriptions.json");

    public Plugin()
    {
        var saved = StoreIo.Load(StorePath);
        if (saved.Sources is { Count: > 0 })
            savedSources.AddRange(saved.Sources);

        if (Pi.GetPluginConfig() is Settings settings)
        {
            var selSet = new HashSet<string>(settings.SelectedAddresses ?? [], StringComparer.OrdinalIgnoreCase);
            foreach (var raw in (settings.Addresses ?? []).Take(MaxManualNodes))
            {
                if (Route.Parse(raw) is { } route && nodes.All(n => n.Route.Address != route.Address))
                    nodes.Add(new Node(route) { Selected = selSet.Contains(route.Persisted) });
            }
            addDirect = settings.AddDirect;
            adaptive = settings.Adaptive;
            refreshSeconds = settings.RefreshSeconds is 60 or 180 or 600 ? settings.RefreshSeconds : 180;
            if (settings.WebUiPort is >= 1024 and <= 65535)
                webUiPort = settings.WebUiPort;
            webUiAutoStart = settings.WebUiEnabled;
            loginStartup = loginOnLoad = settings.LoginStartup;
        }

        // Enforce MaxSelectedProxies across loaded manual + saved subscription nodes
        int kept = 0;
        foreach (var n in nodes)
        {
            if (n.Selected)
            {
                if (kept < MaxSelectedProxies) kept++;
                else n.Selected = false;
            }
        }
        foreach (var s in savedSources)
        {
            foreach (var n in s.Nodes)
            {
                if (n.Deleted || n.Reason.Length > 0) n.Selected = false;
                else if (n.Selected)
                {
                    if (kept < MaxSelectedProxies) kept++;
                    else n.Selected = false;
                }
            }
        }

        if (webUiAutoStart)
            StartWebUi(persist: false);

        Commands.AddHandler(Cmd, new CommandInfo((_, _) => Toggle()) { HelpMessage = "SyncFlow 模组分流" });
        Pi.UiBuilder.Draw += Draw;
        Pi.UiBuilder.OpenMainUi += Toggle;
        Pi.UiBuilder.OpenConfigUi += Toggle;
    }

    private void Toggle() { open = !open; refresh = 0; }

    private void Save()
    {
        try
        {
            Pi.SavePluginConfig(new Settings
            {
                Version = 2,
                Addresses = nodes.Select(n => n.Route.Persisted).ToList(),
                SelectedAddresses = nodes.Where(n => n.Selected).Select(n => n.Route.Persisted).ToList(),
                AddDirect = addDirect,
                Adaptive = adaptive,
                RefreshSeconds = refreshSeconds,
                WebUiEnabled = webUiAutoStart,
                LoginStartup = loginStartup,
                WebUiPort = webUiPort,
            });
        }
        catch { hint = "配置保存失败，本次会话仍可使用。"; }
    }

    private void SaveSources()
    {
        try
        {
            StoreIo.Save(StorePath, new SavedStore { Version = 1, Sources = savedSources.Where(s => s.Remember).ToList() });
        }
        catch { hint = "订阅节点保存失败，本次会话仍可使用。"; }
    }

    private void DrainUiQueue()
    {
        int n = 0;
        while (n++ < 64 && uiQueue.TryDequeue(out var act))
        {
            try { act(); }
            catch { }
        }
    }

    private Task<T> RunOnUiAsync<T>(Func<T> func, CancellationToken ct)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        uiQueue.Enqueue(() =>
        {
            try { tcs.TrySetResult(func()); }
            catch (Exception ex) { tcs.TrySetException(ex); }
        });
        return tcs.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
    }

    private void UpdateStatus()
    {
        if (Environment.TickCount64 < refresh) return;
        refresh = Environment.TickCount64 + 2500;
        try
        {
            var p = Pi.InstalledPlugins.FirstOrDefault(x => x.InternalName == "LightlessSync");
            ll = p == null ? "未找到 LightlessSync" : $"Lightless {p.Version}  ·  {(p.IsLoaded ? "已加载" : "未加载")}";
        }
        catch { ll = "暂时无法读取插件清单"; }
    }

    private void Draw()
    {
        DrainUiQueue();
        Guard();
        FinishTrial();
        LoginTick();
        FinishImport();
        if (pending is { IsCompleted: true } done)
        {
            if (done.IsCompletedSuccessfully) last = done.Result;
            else { hint = Failure(done); }
            pending = null;
            cts?.Dispose(); cts = null;
        }
        if (!open) return;
        UpdateStatus();
        ImGui.SetNextWindowSize(new Vector2(820, 780), ImGuiCond.FirstUseEver);
        bool visible = ImGui.Begin("SyncFlow   /   模组分流###SyncFlow", ref open);
        try { if (visible) Panel(); }
        finally { ImGui.End(); }
    }

    private void Panel()
    {
        ImGui.TextUnformatted(ll);
        WebUiBar();
        ImGui.Separator();
        TrialPanel();
        if (TestingNodes) return;
        ImGui.Separator();
        LoginPanel();
        ImGui.Separator();
        DownloadPanel();
        if (bridge != null) return;
        ImGui.Separator();
        if (importing != null)
        {
            ImGui.TextUnformatted("正在获取并解析节点…");
            if (ImGui.Button("取消导入")) cts?.Cancel();
            return;
        }
        if (hint != "") ImGui.TextWrapped(hint);
        if (pending == null)
        {
            SubscriptionUi();
            if (importing != null) return;
            if (ImGui.CollapsingHeader($"手填 HTTP / SOCKS5    {nodes.Count}/{MaxManualNodes}###manual"))
            {
                if (nodes.Count < MaxManualNodes)
                {
                    ImGui.SetNextItemWidth(-100);
                    ImGui.InputTextWithHint("##address", "http://host:port   /   socks5://host:port", ref address, 256);
                    ImGui.SameLine();
                    if (ImGui.Button("添加节点"))
                    {
                        var err = AddManualNode(address);
                        if (err != null) hint = err;
                        else { address = ""; hint = ""; }
                    }
                }
                ImGui.TextDisabled("地址与勾选状态自动保存；用户名、密码仅本次会话有效。");
                for (int i = 0; i < nodes.Count; i++)
                {
                    var node = nodes[i];
                    ImGui.PushID(i);
                    bool sel = node.Selected;
                    if (ImGui.Checkbox(node.Route.Label, ref sel))
                    {
                        var err = ToggleManualNode(node.Route.Persisted, sel);
                        if (err != null) hint = err;
                    }
                    ImGui.SameLine();
                    bool remove = ImGui.SmallButton("移除");
                    if (node.Selected)
                    {
                        ImGui.SetNextItemWidth(185);
                        ImGui.InputTextWithHint("##user", "用户名（可选）", ref node.User, 128);
                        ImGui.SameLine(); ImGui.SetNextItemWidth(185);
                        ImGui.InputTextWithHint("##pw", "密码（可选）", ref node.Password, 256, ImGuiInputTextFlags.Password);
                    }
                    ImGui.PopID();
                    if (remove) { nodes.RemoveAt(i--); Save(); consent = false; }
                }
            }
            ImGui.Separator();
            ImGui.TextUnformatted("并行对照   /   自选公开 HTTPS 文件");
            ImGui.SetNextItemWidth(-125);
            if (ImGui.InputTextWithHint("##target", "https://…   不含参数、账号或签名", ref target, 512)) consent = false;
            ImGui.SameLine(); if (ImGui.Button("默认地址")) { target = Subscription.PublicTest; consent = false; }
            int count = Total + 1;
            ImGui.TextWrapped($"直连 + {count - 1} 个节点，每条最多读取 1 MiB 响应体。15 秒超时。目标站能看到出口 IP。");
            ImGui.Checkbox("我有权测试该文件，同意本次访问", ref consent);
            if (ImGui.Button("开始线路测试"))
            {
                if (!consent) hint = "请先确认本次测试。";
                else if (Probe.Target(target) is not { } url) hint = "请填写公开 HTTPS 文件地址，使用域名或公网 IPv6 和 443 端口，不含参数。";
                else if (nodes.Any(n => n.Selected && n.Password.Length > 0 && n.User.Length == 0)) hint = "填写密码时也需要用户名。";
                else Start(url);
            }
        }
        else
        {
            ImGui.TextUnformatted("正在并行读取样本…");
            if (ImGui.Button("取消测试")) cts?.Cancel();
        }

        if (last == null) return;
        ImGui.Separator();
        ImGui.TextUnformatted($"上次诊断   {last.Time.TotalSeconds:F2} 秒    失败 {last.Results.Count(s => s.Failed)}    取消 {last.Results.Count(s => s.Cancelled)}");
        if (ImGui.BeginTable("results", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.Resizable))
        {
            foreach (var name in new[] { "出口", "状态", "KiB", "秒", "MiB/s" }) ImGui.TableSetupColumn(name);
            ImGui.TableHeadersRow();
            foreach (var s in last.Results)
            {
                ImGui.TableNextRow();
                foreach (var cell in new[] { s.Label, s.Status, $"{s.Bytes / 1024d:F1}", $"{s.Duration.TotalSeconds:F2}", s.Failed || s.Cancelled ? "—" : $"{s.Rate:F2}" })
                {
                    ImGui.TableNextColumn();
                    ImGui.TextUnformatted(cell);
                    if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.TextUnformatted(cell); ImGui.EndTooltip(); }
                }
            }
            ImGui.EndTable();
        }
        ImGui.TextWrapped("速度包含握手时间。小文件、共享带宽或不同响应大小会影响对比。此处没有统计模组下载。");
    }

    private string? AddManualNode(string raw, string user = "", string password = "", bool selectIfRoom = true)
    {
        if (bridge != null) return "分流运行中，请先停止分流后再添加节点。";
        if (nodes.Count >= MaxManualNodes) return $"最多保存 {MaxManualNodes} 个手填代理节点。";
        if (Route.Parse(raw) is not { } r) return "请填协议、主机和端口（如 http://127.0.0.1:7890 或 socks5://127.0.0.1:7890）。";
        if (nodes.Any(n => n.Route.Address == r.Address)) return "该节点已存在。";
        nodes.Add(new Node(r) { User = user, Password = password, Selected = selectIfRoom && Total < MaxSelectedProxies });
        Save();
        consent = false;
        return null;
    }

    private string? ToggleManualNode(string persistedAddr, bool selected)
    {
        if (bridge != null) return "分流运行中，请先停止分流后再修改勾选。";
        var node = nodes.FirstOrDefault(n => n.Route.Persisted.Equals(persistedAddr, StringComparison.OrdinalIgnoreCase));
        if (node == null) return "未找到该手填节点。";
        if (selected && !node.Selected && Total >= MaxSelectedProxies)
            return $"每次最多选择 {MaxSelectedProxies} 个代理节点。";
        node.Selected = selected;
        Save();
        consent = false;
        return null;
    }

    private string? UpdateManualAuth(string persistedAddr, string user, string password)
    {
        if (bridge != null) return "分流运行中，请先停止分流后再修改认证信息。";
        var node = nodes.FirstOrDefault(n => n.Route.Persisted.Equals(persistedAddr, StringComparison.OrdinalIgnoreCase));
        if (node == null) return "未找到该手填节点。";
        node.User = user;
        node.Password = password;
        return null;
    }

    private string? DeleteManualNode(string persistedAddr)
    {
        if (bridge != null) return "分流运行中，请先停止分流后再删除节点。";
        int removed = nodes.RemoveAll(n => n.Route.Persisted.Equals(persistedAddr, StringComparison.OrdinalIgnoreCase));
        if (removed == 0) return "未找到该手填节点。";
        Save();
        consent = false;
        return null;
    }

    private void Start(Uri url)
    {
        var routes = new List<(Route Route, NetworkCredential? Auth)> { (Route.Direct, null) };
        foreach (var n in nodes.Where(n => n.Selected))
            routes.Add((n.Route, n.User.Length == 0 ? null : new NetworkCredential(n.User, n.Password)));
        hint = ""; consent = false; last = null;
        cts = new CancellationTokenSource();
        var stop = cts.Token;

        var snapshots = savedSources
            .Select(s => (
                Content: s.Content,
                Chosen: s.Nodes
                    .Where(n => !n.Deleted && n.Selected && n.Reason.Length == 0)
                    .Select(n => new Listing(n.Id, n.Name, n.Kind, n.Reason))
                    .ToArray()
            ))
            .Where(x => x.Chosen.Length > 0)
            .ToArray();

        string path = engine;
        pending = Task.Run(async () =>
        {
            var sw = Stopwatch.StartNew();
            var importedTasks = snapshots.Select(x => RunSelection(path, x.Content, x.Chosen, url, stop)).ToArray();
            var manualTask = Task.WhenAll(routes.Select(x => Probe.Measure(x.Route, x.Auth, url, stop)));
            await Task.WhenAll([manualTask, .. importedTasks]).ConfigureAwait(false);
            var combined = new List<Sample>(manualTask.Result);
            foreach (var t in importedTasks) combined.AddRange(t.Result);
            return new Batch(combined.ToArray(), sw.Elapsed);
        });
    }

    public void Dispose()
    {
        StopWebUi(persist: false);
        UnloadTrial();
        StopLogin("已关闭");
        DisableDownloads("已关闭");
        Pi.UiBuilder.Draw -= Draw;
        Pi.UiBuilder.OpenMainUi -= Toggle;
        Pi.UiBuilder.OpenConfigUi -= Toggle;
        Commands.RemoveHandler(Cmd);
        nodes.Clear();
        savedSources.Clear();
        source = sourceName = rawText = address = target = "";
        if (cts is { } c)
        {
            c.Cancel();
            Task? active = (Task?)pending ?? importing;
            if (active == null) c.Dispose();
            else _ = active.ContinueWith(t => { _ = t.Exception; c.Dispose(); }, TaskScheduler.Default);
        }
    }
}
