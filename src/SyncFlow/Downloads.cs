using System.Net;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace SyncFlow;

public sealed partial class Plugin
{
    private LightlessBridge? bridge;
    private ParallelFiles? stats;
    private string message = "";
    private bool addDirect;
    private long nextGuard;

    private string? EnableDownloads()
    {
        var lanes = new List<FileLane>();
        try
        {
            if (bridge != null) return null;
            var p = Pi.InstalledPlugins.FirstOrDefault(x => x.InternalName == "LightlessSync" && x.IsLoaded);
            if (p == null)
            { message = "请先加载 Lightless。"; return message; }
            if (Total < 1)
            { message = "请选择至少一个节点或使用测速择优。"; return message; }
            if (TestingNodes || importing != null || pending != null || stats?.Lanes.Any(l => l.Active > 0) == true)
            { message = "等待上次传输完成后再开启。"; return message; }
            if (SavedSelectedCount > 0 && !File.Exists(engine))
            { message = "缺少随包组件 SyncFlow.Check.exe，请完整解压。"; return message; }
            if (nodes.Any(n => n.Selected && n.Password.Length != 0 && n.User.Length == 0))
            { message = "请补全手填代理的用户名。"; return message; }

            var ranks = new Dictionary<FileLane, int>();
            foreach (var src in savedSources)
            {
                foreach (var node in src.Nodes.Where(n => !n.Deleted && n.Selected && n.Reason.Length == 0))
                {
                    lanes.Add(FileLane.SubscriptionNode($"{node.Id + 1} · {node.Name}", engine, EngineHash.Value, src.Content, node.Id));
                    ranks[lanes[^1]] = TrialRank(node);
                }
            }
            foreach (var node in nodes.Where(n => n.Selected))
            {
                lanes.Add(FileLane.Manual(node.Route, node.User.Length == 0 ? null : new NetworkCredential(node.User, node.Password)));
                ranks[lanes[^1]] = TrialRank(node);
            }
            lanes = lanes.OrderBy(l => ranks[l]).ToList();
            if (addDirect) lanes.Add(FileLane.Manual(Route.Direct));

            bridge = new LightlessBridge(p, lanes.ToArray(), new RoutingOptions());
            routingSession = Guid.NewGuid().ToString("N");
            nextView = 0;
            stats = bridge.Router;
            message = "";
            return null;
        }
        catch (Exception e)
        {
            foreach (var l in lanes) l.Release();
            message = e is NotSupportedException ? "下载逻辑或网络组件未通过兼容检查，继续使用原版。" : "未连接到 Lightless 文件服务，请等它加载完成后重试。";
            return message;
        }
    }

    private void ApplyMoon(object plugin,NodeTrial.Row[] winners,int serverCount)
    {
        var lanes=new List<FileLane>();
        try
        {
            var ids=new Dictionary<int,int>();
            var routes=new Dictionary<string,HostRoute>(StringComparer.OrdinalIgnoreCase);
            foreach(var row in winners){
                if(!ids.TryGetValue(row.Index,out int index)){
                    ids.Add(row.Index,index=lanes.Count);
                    lanes.Add(trialTargets[row.Index].Probe.Open());
                }
                routes.Add(row.Host,new HostRoute(index,row.HeaderMs,row.Speed));
            }
            bridge=new LightlessBridge(plugin,lanes.ToArray(),new RoutingOptions(routes));
            routingSession=Guid.NewGuid().ToString("N");
            nextView=0;
            stats=bridge.Router;
            trialMessage=$"已开启月海分流，{routes.Count} / {serverCount} 个下载主机已固定首选节点，未测通的主机走原版。";
        }
        catch
        {
            foreach(var l in lanes)l.Release();
            trialMessage="测速结束，但月海下载组件已变化。请重新连接后再测。";
        }
    }

    private void DisableDownloads(string why)
    {
        if (bridge == null) return;
        try { bridge.Dispose(); bridge = null; message = why; }
        catch { message = "已停止分流，恢复引用失败。请重新加载 Lightless。"; }
    }

    private string? SetAddDirect(bool enabled)
    {
        if (bridge != null) return "分流运行中，请先停止分流后再修改直连开关。";
        addDirect = enabled;
        Save();
        return null;
    }

    private void Guard()
    {
        if (bridge == null || Environment.TickCount64 < nextGuard) return;
        nextGuard = Environment.TickCount64 + 850;
        try
        {
            if (!bridge.Router.Active) { DisableDownloads(bridge.Router.Reason); return; }
            var p = Pi.InstalledPlugins.FirstOrDefault(x => x.InternalName == "LightlessSync" && x.IsLoaded);
            if (p == null || !bridge.Matches(p)) DisableDownloads("Lightless 已卸载或重载，请重新启用。");
        }
        catch { DisableDownloads("兼容性检查未通过，已停用。"); }
    }

    private void DownloadPanel()
    {
        if (bridge == null)
        {
            ImGui.TextUnformatted("模组分流   /   已关闭");
            ImGui.TextWrapped("开启时自动检查 Lightless 3.x 下载逻辑。请开启 Lightspeed downloads，并行数至少 2。勾选节点后手动开启。");
            ImGui.TextWrapped("手动开启分流按忙闲分配。需要按服务器择优时，请使用上方的月海专属测速。");
            bool direct = addDirect;
            if (ImGui.Checkbox("加入直连", ref direct)) SetAddDirect(direct);
            ImGui.SameLine(); ImGui.TextUnformatted($"共 {Total + (addDirect ? 1 : 0)} 条线路");
            ImGui.SameLine(); if (ImGui.Button("开启分流")) EnableDownloads();
        }
        else
        {
            ImGui.TextColored(new Vector4(.50f, .87f, .65f, 1), $"模组分流   /   已开启    Lightless {bridge.ClientVersion} 已匹配");
            ImGui.SameLine(); if (ImGui.Button("停止并恢复原版")) DisableDownloads("已关闭，现有传输会自然结束。");
            ImGui.TextWrapped("仅分配新建的 Lightspeed 文件直链。认证、上传、排队与续传继续使用原路径。");
        }
        if (message.Length != 0) ImGui.TextWrapped(message);
        if (stats == null) return;
        if (bridge != null && stats.Eligible == 0) ImGui.TextWrapped("等待新的直链文件。若一直为 0，请检查 Lightspeed downloads，缓存命中和排队下载不会分流。");
        ImGui.TextUnformatted($"本轮文件请求 {stats.Eligible}    峰值同时使用 {stats.Peak} 条线路    原路径请求 {stats.Bypassed}");
        if (ImGui.BeginTable("filelanes", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV))
        {
            foreach (var label in new[] { "线路", "传输中", "已读完", "失败", "已读 MiB", "最近耗时/s" }) ImGui.TableSetupColumn(label);
            ImGui.TableHeadersRow();
            foreach (var l in stats.Lanes)
            {
                ImGui.TableNextRow();
                foreach (var text in new[] { l.Name, l.Active.ToString(), l.Completed.ToString(), l.Failures.ToString(), $"{l.Bytes / 1048576d:F2}", $"{l.LastMilliseconds / 1000d:F2}" })
                {
                    ImGui.TableNextColumn(); ImGui.TextUnformatted(text);
                    if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.TextUnformatted(text); ImGui.EndTooltip(); }
                }
            }
            ImGui.EndTable();
        }
        if (bridge != null) HostPanel();
        ImGui.TextDisabled("按响应体统计，非角色数或校验结果。缓存命中不会增加计数。");
    }
}
