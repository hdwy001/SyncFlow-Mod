using Dalamud.Bindings.ImGui;
namespace SyncFlow;

public sealed partial class Plugin
{
    private long nextView;
    private string routingSession = "";
    private HostView[] views = [];

    private string? ChangeHost(string session, string host, string action, int index = -1)
    {
        if (bridge == null || session != routingSession) return "本轮分流已结束，请刷新。";
        var router = bridge.Router;
        bool ok = action switch
        {
            "auto" => router.SetPolicy(host, ParallelFiles.Automatic),
            "stock" => router.SetPolicy(host, ParallelFiles.Stock),
            "pin" when index >= 0 => router.SetPolicy(host, index),
            _ => false
        };
        nextView = 0;
        return ok ? null : "该主机或线路已不可用。";
    }

    private void HostPanel()
    {
        if (!ImGui.CollapsingHeader("实际下载主机与选路")) return;
        if (Environment.TickCount64 >= nextView)
        {
            views = bridge!.Router.Snapshot();
            nextView = Environment.TickCount64 + 500;
        }
        ImGui.TextWrapped("月海专属测速按主机固定线路。只影响本轮后续文件，停止后可重新测速。");
        if (views.Length == 0) ImGui.TextUnformatted("等待符合条件的新文件请求…");
        for (int i = 0; i < views.Length; i++)
        {
            var host = views[i];
            ImGui.PushID(i);
            ImGui.Separator();
            ImGui.TextUnformatted(host.Host);
            string Name(int id) => id >= 0 ? $"{id+1} · {host.Lanes[id].Name}" : id == -2 ? "原版" : "暂无";
            ImGui.TextUnformatted($"最近 {Name(host.Last)}（{host.Reason}）");
            ImGui.TextUnformatted($"测速首选 {Name(host.Best)}");
            if (ImGui.Button(host.Policy == -1 ? "已用默认" : "恢复默认")) ChangeHost(routingSession,host.Host,"auto");
            ImGui.SameLine();
            if (ImGui.Button(host.Policy == -2 ? "已用原版" : "走原版")) ChangeHost(routingSession,host.Host,"stock");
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
