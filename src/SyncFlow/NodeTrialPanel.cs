using System.Net;
using Dalamud.Bindings.ImGui;

namespace SyncFlow;

public sealed partial class Plugin
{
    private sealed record TestTarget(NodeTrial.Candidate Probe, object Node, Action Select);
    // Weak references keep the ranking for this session only, without retaining deleted sources.
    private WeakReference<object>[] rankedNodes = [];
    private int TrialRank(object node)
    {
        for (int i = 0; i < rankedNodes.Length; i++)
            if (rankedNodes[i].TryGetTarget(out var target) && ReferenceEquals(target, node)) return i;
        return int.MaxValue;
    }
    private TestTarget[] trialTargets = [];
    private NodeTrial? trial;
    private CancellationTokenSource? trialStop;
    private Task<NodeTrial.Row[]>? trialTask;
    private NodeTrial.Row[] trialRows = [];
    private bool trialAll, trialStart;
    private int trialLimit = 3;
    private string trialMessage = "";
    private int TrialDone => trial?.Completed ?? 0;
    private bool TestingNodes => trialTask != null;

    private IEnumerable<TestTarget> Targets(bool all)
    {
        foreach (var group in savedSources)
        foreach (var node in group.Nodes)
        {
            if (node.Deleted || node.Reason.Length != 0 || (!all && !node.Selected) ||
                NodeTrial.Expensive(node.Name)) continue;
            string label = $"{group.Name} / {node.Id + 1} · {node.Name}";
            var id = node.Id;
            var data = group.Content;
            yield return new(new(label, () => FileLane.SubscriptionNode(label, engine,
                EngineHash.Value, data, id)), node, () => node.Selected = true);
        }
        foreach (var node in nodes)
        {
            if (!all && !node.Selected || node.User.Length == 0 && node.Password.Length > 0) continue;
            var route = node.Route;
            var credentials = node.User.Length == 0 ? null : new NetworkCredential(node.User, node.Password);
            yield return new(new(route.Label, () => FileLane.Manual(route, credentials)), node, () => node.Selected = true);
        }
    }

    private string? BeginTrial(bool all, int limit, bool start)
    {
        if (TestingNodes || importing != null || pending != null || measuring != null || loginOnLoad)
            return "请等待现有任务结束。";
        if (bridge != null || stats?.Lanes.Any(l => l.Active > 0) == true)
            return "请先停止下载分流，等在途任务结束。";
        if (limit is < 1 or > MaxSelectedProxies) return "保留数量应在 1 至 5 之间。";
        var snapshot = Targets(all).ToArray();
        if (snapshot.Length == 0) return "没有可测节点。请检查勾选、倍率和手填认证信息。";
        if (savedSources.Any(s => s.Nodes.Any(n => !n.Deleted && n.Reason.Length == 0 &&
            (all || n.Selected) && !NodeTrial.Expensive(n.Name))) && !File.Exists(engine))
            return "缺少 SyncFlow.Check.exe，请完整安装。";
        trialTargets = snapshot;
        trialRows = [];
        trialStart = start;
        trialMessage = "正在测试，原有勾选暂时不变。";
        message = hint = "";
        var run = trial = new NodeTrial();
        var stop = trialStop = new CancellationTokenSource();
        var probes = snapshot.Select(t => t.Probe).ToArray();
        trialTask = Task.Run(() => run.Run(probes, limit, stop.Token));
        return null;
    }

    private string? CancelTrial()
    {
        trialStop?.Cancel();
        return null;
    }

    private void FinishTrial()
    {
        if (trialTask is not { IsCompleted: true } task) return;
        trialTask = null;
        try
        {
            if (trialStop!.IsCancellationRequested || task.IsCanceled)
            { trialMessage = "测试已取消，保留原有勾选。"; return; }
            if (!task.IsCompletedSuccessfully || bridge != null)
            { _ = task.Exception; trialMessage = "测试未完成，保留原有勾选。"; return; }
            trialRows = task.Result;
            var chosen = trialRows.Where(t => t.Picked).ToArray();
            if (chosen.Length == 0)
            { trialMessage = "没有节点通过两轮测试，保留原有勾选。"; return; }
            foreach (var node in nodes) node.Selected = false;
            foreach (var group in savedSources) foreach (var node in group.Nodes) node.Selected = false;
            rankedNodes = chosen.Select(row => new WeakReference<object>(trialTargets[row.Index].Node)).ToArray();
            foreach (var row in chosen) trialTargets[row.Index].Select();
            adaptive = true;
            consent = false;
            Save();
            SaveSources();
            trialMessage = $"已选 {chosen.Length} / {trialRows.Length} 个节点，首选 {chosen[0].Speed:F2} MiB/s。";
            if (trialStart)
            {
                var err = EnableDownloads();
                trialMessage += err == null ? " 已开启下载分流。" : " 暂未启动。" + err;
            }
        }
        finally
        {
            trialTargets = [];
            trial = null;
            trialStop?.Dispose();
            trialStop = null;
        }
    }

    private void UnloadTrial()
    {
        if (trialTask is not { } task || trialStop is not { } source) return;
        source.Cancel();
        _ = task.ContinueWith(t => { _ = t.Exception; source.Dispose(); }, TaskScheduler.Default);
        trialTask = null;
        trialTargets = [];
    }

    private void TrialPanel()
    {
        ImGui.TextUnformatted("节点测速与自动择优");
        if (TestingNodes)
        {
            ImGui.TextUnformatted($"已测 {TrialDone} / {trialTargets.Length}");
            ImGui.SameLine();
            if (ImGui.Button("取消本轮测速")) CancelTrial();
            return;
        }
        if (bridge == null)
        {
            ImGui.Checkbox("测试全部可用节点（含未勾选）", ref trialAll);
            ImGui.SameLine();
            ImGui.SetNextItemWidth(130);
            ImGui.InputInt("最多选用", ref trialLimit, 1, 1);
            trialLimit = Math.Clamp(trialLimit, 1, MaxSelectedProxies);
            int count = savedSources.Sum(s => s.Nodes.Count(n => !n.Deleted && n.Reason.Length == 0 &&
                (trialAll || n.Selected))) + nodes.Count(n => trialAll || n.Selected);
            ImGui.TextWrapped($"Cloudflare 两轮测速，最多 {count} MiB 响应体。跳过标明 5 倍及以上的节点。测试成功会替换勾选并开启按下载主机选路。");
            if (ImGui.Button("测速并自动勾选")) trialMessage = BeginTrial(trialAll, trialLimit, false) ?? trialMessage;
            ImGui.SameLine();
            if (ImGui.Button("测速择优并开启下载")) trialMessage = BeginTrial(trialAll, trialLimit, true) ?? trialMessage;
        }
        if (!string.IsNullOrEmpty(trialMessage)) ImGui.TextWrapped(trialMessage);
        if (trialRows.Length == 0 || !ImGui.CollapsingHeader("上次测速排名")) return;
        if (ImGui.BeginTable("trial-report", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.ScrollY,
            new System.Numerics.Vector2(0,220)))
        {
            foreach (var title in new[]{"节点","成功","首包 ms","MiB/s","结果"}) ImGui.TableSetupColumn(title);
            ImGui.TableHeadersRow();
            foreach (var row in trialRows)
            {
                ImGui.TableNextRow();
                foreach (var cell in new[]{row.Name,$"{row.Passed}/2",row.Passed==2?$"{row.HeaderMs}":"—",
                    row.Passed==2?$"{row.Speed:F2}":"—",row.Picked?"优选":row.Status})
                { ImGui.TableNextColumn(); ImGui.TextUnformatted(cell); }
            }
            ImGui.EndTable();
        }
    }
}
