using Dalamud.Bindings.ImGui;
namespace SyncFlow;

public sealed partial class Plugin
{
    private bool adaptive = true;
    private int refreshSeconds = 180;
    private long nextView;
    private string routingSession = "";
    private HostView[] views = [];

    private string? ChangeRouting(bool enabled, int seconds)
    {
        if (bridge != null) return "请先停止分流再修改调度方式。";
        if (seconds is not (60 or 180 or 600)) return "请选择 1、3 或 10 分钟。";
        adaptive = enabled;
        refreshSeconds = seconds;
        Save();
        return null;
    }

    private string? ChangeHost(string session, string host, string action, int index = -1)
    {
        if (bridge == null || session != routingSession) return "本轮分流已结束，请刷新。";
        var router = bridge.Router;
        bool ok = action switch
        {
            "reset" => router.ResetHost(host),
            "auto" => router.SetPolicy(host, ParallelFiles.Automatic),
            "stock" => router.SetPolicy(host, ParallelFiles.Stock),
            "pin" when index >= 0 => router.SetPolicy(host, index),
            _ => false
        };
        nextView = 0;
        return ok ? null : "该主机或线路已不可用。";
    }

    private void RoutingSettings()
    {
        bool enabled = adaptive;
        if (ImGui.Checkbox("按下载主机自动选路", ref enabled)) ChangeRouting(enabled, refreshSeconds);
        if (adaptive)
        {
            ImGui.SameLine();
            if (ImGui.Button($"重新采样间隔  {refreshSeconds / 60} 分钟"))
                ChangeRouting(true, refreshSeconds switch { 60 => 180, 180 => 600, _ => 60 });
            ImGui.TextWrapped("只用勾选的线路和正常下载学习，首次会轮流尝试。到期后等新文件，不额外发请求。");
        }
        else ImGui.TextUnformatted("均衡模式优先分给空闲线路。");
    }

    private void HostPanel()
    {
        if (!ImGui.CollapsingHeader("实际下载主机与选路")) return;
        if (Environment.TickCount64 >= nextView)
        {
            views = bridge!.Router.Snapshot();
            nextView = Environment.TickCount64 + 500;
        }
        ImGui.TextWrapped((adaptive ? $"自动选路 · {refreshSeconds / 60} 分钟重新采样" : "均衡分配") +
            "  |  设置仅本轮有效。只影响后续新文件，重新学习保留固定设置。");
        if (views.Length == 0) ImGui.TextUnformatted("等待符合条件的新文件请求…");
        for (int i = 0; i < views.Length; i++)
        {
            var host = views[i];
            ImGui.PushID(i);
            ImGui.Separator();
            ImGui.TextUnformatted(host.Host);
            string Name(int id) => id >= 0 ? $"{id+1} · {host.Lanes[id].Name}" : id == -2 ? "原版" : "等待采样";
            ImGui.TextUnformatted($"最近 {Name(host.Last)}（{host.Reason}）");
            ImGui.TextUnformatted($"预计最快 {Name(host.Best)}");
            if (ImGui.Button(host.Policy == -1 ? "已跟随全局" : "跟随全局")) ChangeHost(routingSession,host.Host,"auto");
            ImGui.SameLine();
            if (ImGui.Button(host.Policy == -2 ? "已用原版" : "走原版")) ChangeHost(routingSession,host.Host,"stock");
            ImGui.SameLine();
            if (ImGui.Button("重新学习")) ChangeHost(routingSession,host.Host,"reset");
            if (ImGui.BeginTable("hostLanes", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable))
            {
                foreach (var title in new[] { "线路", "进行中", "样本", "响应 ms", "MiB/s", "操作" }) ImGui.TableSetupColumn(title);
                ImGui.TableHeadersRow();
                foreach (var row in host.Lanes)
                {
                    ImGui.TableNextRow();
                    foreach (var value in new[] { Name(row.Index), row.Active.ToString(), row.Samples.ToString(),
                        row.Samples == 0 ? "—" : $"{row.HeaderMs:F0}", row.MiBps == 0 ? "—" : $"{row.MiBps:F2}" })
                    {
                        ImGui.TableNextColumn();
                        ImGui.TextUnformatted(value);
                        if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.TextUnformatted(value); ImGui.EndTooltip(); }
                    }
                    ImGui.TableNextColumn();
                    ImGui.PushID(row.Index);
                    if (ImGui.Button(host.Policy == row.Index ? "已固定" : "固定")) ChangeHost(routingSession,host.Host,"pin",row.Index);
                    ImGui.PopID();
                }
                ImGui.EndTable();
            }
            ImGui.PopID();
        }
    }
}
