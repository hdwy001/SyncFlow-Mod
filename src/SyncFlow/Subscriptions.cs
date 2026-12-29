using Dalamud.Bindings.ImGui;
using System.Numerics;

namespace SyncFlow;

public sealed partial class Plugin
{
    private readonly List<SavedSource> savedSources = [];
    private string source = "", sourceName = "", rawText = "", filter = "", activeSourceKey = "";
    private bool showRawImport, rememberImport;
    private int page;
    private const int PageSize = 8;

    private sealed record ImportOutcome(string? ReplaceKey, string Name, string Url, string Content, Reply Result, bool Remember);
    private Task<ImportOutcome>? importing;
    private readonly string engine = Path.Combine(Pi.AssemblyLocation.Directory!.FullName, "SyncFlow.Check.exe");

    private int SavedSelectedCount => savedSources.Sum(s => s.Nodes.Count(n => !n.Deleted && n.Selected));
    private int Total => nodes.Count(n => n.Selected) + SavedSelectedCount;

    private static string Failure(Task t) => t.Exception?.GetBaseException() switch
    {
        ImportError e => e.Message,
        HttpRequestException => "无法下载订阅，请检查网络和 HTTPS 链接。",
        _ => t.IsCanceled ? "已取消或超时。" : "操作未完成，请核对订阅格式及组件是否完整。"
    };

    private string? StartImportUrl(string urlText, string? customName = null, string? replaceKey = null, bool remember = false)
    {
        if (bridge != null) return "分流运行中，请先停止分流后再导入订阅。";
        if (importing != null || pending != null) return "已有任务正在运行，请稍候。";
        if (Subscription.Link(urlText) is not { } url) return "请粘贴有效的 HTTPS 订阅链接（可包含 token 参数）。";

        string name = string.IsNullOrWhiteSpace(customName) ? url.Host : customName.Trim();
        string urlStr = url.AbsoluteUri;
        hint = ""; consent = false;
        cts = new CancellationTokenSource();
        var stop = cts.Token;
        string eng = engine;
        importing = Task.Run(async () =>
        {
            var text = await Subscription.Fetch(url, stop).ConfigureAwait(false);
            var info = await Subscription.Run(eng, EngineHash.Value, text, "", [], stop).ConfigureAwait(false);
            return new ImportOutcome(replaceKey, name, urlStr, text, info, remember);
        });
        return null;
    }

    private string? StartImportRaw(string text, string? customName = null, bool remember = false)
    {
        if (bridge != null) return "分流运行中，请先停止分流后再导入节点。";
        if (importing != null || pending != null) return "已有任务正在运行，请稍候。";
        var cleaned = (text ?? "").Trim();
        if (cleaned.Length == 0) return "请粘贴节点 URI（vless/vmess/trojan/ss/hy2）、Base64 或 Clash YAML 内容。";
        if (System.Text.Encoding.UTF8.GetByteCount(cleaned) > Subscription.Limit) return "粘贴内容超过 4 MiB 上限。";

        string name = string.IsNullOrWhiteSpace(customName) ? $"手动导入 {DateTime.Now:MM-dd HH:mm}" : customName.Trim();
        hint = ""; consent = false;
        cts = new CancellationTokenSource();
        var stop = cts.Token;
        string eng = engine;
        importing = Task.Run(async () =>
        {
            var info = await Subscription.Run(eng, EngineHash.Value, cleaned, "", [], stop).ConfigureAwait(false);
            return new ImportOutcome(null, name, "", cleaned, info, remember);
        });
        return null;
    }

    private string? RefreshSavedSource(string key)
    {
        var s = savedSources.FirstOrDefault(x => x.Key == key);
        if (s == null) return "未找到该订阅。";
        if (string.IsNullOrWhiteSpace(s.Url)) return "该来源是粘贴导入的，没有可刷新的订阅链接。";
        return StartImportUrl(s.Url, s.Name, s.Key, s.Remember);
    }

    private void FinishImport()
    {
        if (importing is not { IsCompleted: true } task) return;
        if (task.IsCompletedSuccessfully && task.Result.Result.Entries is { Length: > 0 } list)
        {
            var data = task.Result;
            SavedSource? existing = null;
            if (!string.IsNullOrEmpty(data.ReplaceKey))
                existing = savedSources.FirstOrDefault(s => s.Key == data.ReplaceKey);
            else if (!string.IsNullOrEmpty(data.Url))
                existing = savedSources.FirstOrDefault(s => s.Remember == data.Remember && s.Url.Equals(data.Url, StringComparison.Ordinal));

            var prevSelectedNames = existing == null
                ? new HashSet<string>(StringComparer.Ordinal)
                : existing.Nodes.Where(n => !n.Deleted && n.Selected).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
            var prevDeletedNames = existing == null
                ? new HashSet<string>(StringComparer.Ordinal)
                : existing.Nodes.Where(n => n.Deleted).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);

            int otherSelected = Total - (existing?.Nodes.Count(n => !n.Deleted && n.Selected) ?? 0);
            var newNodes = new List<SavedNode>(list.Length);
            foreach (var e in list)
            {
                bool del = prevDeletedNames.Contains(e.Name);
                bool sel = !del && e.Reason.Length == 0 && prevSelectedNames.Contains(e.Name) && otherSelected < MaxSelectedProxies;
                if (sel) otherSelected++;
                newNodes.Add(new SavedNode
                {
                    Id = e.Id,
                    Name = e.Name,
                    Kind = e.Kind,
                    Reason = e.Reason,
                    Selected = sel,
                    Deleted = del,
                });
            }

            if (existing != null)
            {
                existing.Name = data.Name;
                existing.Url = data.Url;
                existing.Format = data.Result.Format;
                existing.Content = data.Content;
                existing.Rejected = data.Result.Rejected;
                existing.UpdatedAt = DateTimeOffset.UtcNow;
                existing.Nodes = newNodes;
            }
            else
            {
                var created = new SavedSource
                {
                    Remember = data.Remember,
                    Key = Guid.NewGuid().ToString("N")[..8],
                    Name = data.Name,
                    Url = data.Url,
                    Format = data.Result.Format,
                    Content = data.Content,
                    Rejected = data.Result.Rejected,
                    UpdatedAt = DateTimeOffset.UtcNow,
                    Nodes = newNodes,
                };
                savedSources.Add(created);
                activeSourceKey = created.Key;
            }

            page = 0; last = null;
            hint = $"已导入（{(data.Remember ? "本机保存" : "仅本次")}） {data.Name}（{data.Result.Format}，共 {list.Length} 个节点，可选 {list.Count(n => n.Reason.Length == 0)}）。";
            SaveSources();
        }
        else
        {
            hint = Failure(task) + (savedSources.Count > 0 ? "  已保留原列表。" : "");
        }
        cts?.Dispose(); cts = null; importing = null;
    }

    private string? ToggleSavedNode(string sourceKey, int nodeId, bool selected)
    {
        if (bridge != null) return "分流运行中，请先停止分流后再修改节点。";
        var src = savedSources.FirstOrDefault(s => s.Key == sourceKey);
        var node = src?.Nodes.FirstOrDefault(n => n.Id == nodeId && !n.Deleted);
        if (node == null) return "未找到该节点。";
        if (node.Reason.Length > 0) return $"该节点不可用：{node.Reason}";
        if (selected && !node.Selected && Total >= MaxSelectedProxies)
            return $"每次最多选择 {MaxSelectedProxies} 个代理节点（另可加 1 条直连）。";
        node.Selected = selected;
        consent = false;
        SaveSources();
        return null;
    }

    private string? DeleteSavedNode(string sourceKey, int nodeId)
    {
        if (bridge != null) return "分流运行中，请先停止分流后再删除节点。";
        var src = savedSources.FirstOrDefault(s => s.Key == sourceKey);
        var node = src?.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node == null) return "未找到该节点。";
        node.Deleted = true;
        node.Selected = false;
        consent = false;
        SaveSources();
        return null;
    }

    private string? RestoreHiddenNodes(string sourceKey)
    {
        if (bridge != null) return "分流运行中，请先停止分流。";
        var src = savedSources.FirstOrDefault(s => s.Key == sourceKey);
        if (src == null) return "未找到该订阅。";
        foreach (var n in src.Nodes) n.Deleted = false;
        SaveSources();
        return null;
    }

    private string? DeleteSource(string sourceKey)
    {
        if (bridge != null) return "分流运行中，请先停止分流后再删除订阅。";
        int removed = savedSources.RemoveAll(s => s.Key == sourceKey);
        if (removed == 0) return "未找到该订阅。";
        if (activeSourceKey == sourceKey) activeSourceKey = "";
        consent = false; last = null;
        SaveSources();
        return null;
    }

    private string? ClearAllSelections()
    {
        if (bridge != null) return "分流运行中，请先停止分流。";
        foreach (var n in nodes) n.Selected = false;
        foreach (var s in savedSources)
            foreach (var n in s.Nodes) n.Selected = false;
        consent = false;
        Save();
        SaveSources();
        return null;
    }

    private void SubscriptionUi()
    {
        ImGui.TextUnformatted("订阅 / 节点导入   /   Clash · Mihomo · Base64 · URI");
        ImGui.Checkbox("在本机明文保存本次导入的订阅链接和节点凭据", ref rememberImport);
        ImGui.SetNextItemWidth(150);
        ImGui.InputTextWithHint("##subname", "名称（可选）", ref sourceName, 64);
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-190);
        ImGui.InputTextWithHint("##link", "HTTPS 订阅链接", ref source, 8193, ImGuiInputTextFlags.Password);
        ImGui.SameLine();
        if (ImGui.Button("导入订阅"))
        {
            var err = StartImportUrl(source, sourceName, remember: rememberImport);
            if (err != null) hint = err;
            else { rememberImport = false; source = ""; sourceName = ""; }
            if (importing != null) return;
        }
        ImGui.SameLine();
        if (ImGui.Button(showRawImport ? "收起粘贴" : "粘贴节点"))
            showRawImport = !showRawImport;

        if (showRawImport)
        {
            ImGui.TextDisabled("支持直接粘贴 vless:// / vmess:// / trojan:// / ss:// / hy2:// 多行或 Base64 / Clash YAML：");
            ImGui.InputTextMultiline("##rawimport", ref rawText, 1024 * 256, new Vector2(-1, 90));
            if (ImGui.Button("解析粘贴节点"))
            {
                var err = StartImportRaw(rawText, sourceName, rememberImport);
                if (err != null) hint = err;
                else { rememberImport = false; rawText = ""; sourceName = ""; showRawImport = false; }
                if (importing != null) return;
            }
        }

        if (savedSources.Count == 0)
        {
            ImGui.TextDisabled("暂无导入节点。可在上方导入订阅、粘贴节点，或开启 WebUI 在浏览器中批量管理。");
            return;
        }

        // Source selector chips
        if (ImGui.SmallButton(activeSourceKey == "" ? "[全部来源]" : "全部来源")) { activeSourceKey = ""; page = 0; }
        for (int i = 0; i < savedSources.Count; i++)
        {
            var s = savedSources[i];
            int avail = s.Nodes.Count(n => !n.Deleted);
            ImGui.SameLine();
            ImGui.PushID("src_" + s.Key);
            string tag = activeSourceKey == s.Key ? $"[{s.Name} ({avail})]" : $"{s.Name} ({avail})";
            if (ImGui.SmallButton(tag)) { activeSourceKey = s.Key; page = 0; }
            ImGui.PopID();
        }

        var selectedSrc = string.IsNullOrEmpty(activeSourceKey) ? null : savedSources.FirstOrDefault(s => s.Key == activeSourceKey);
        if (selectedSrc != null)
        {
            int hiddenCnt = selectedSrc.Nodes.Count(n => n.Deleted);
            ImGui.TextDisabled($"{(selectedSrc.Remember ? "本机保存" : "仅本次")} · {selectedSrc.Format} · 更新于 {selectedSrc.UpdatedAt.ToLocalTime():MM-dd HH:mm} · 共 {selectedSrc.Nodes.Count - hiddenCnt} 个");
            if (!string.IsNullOrWhiteSpace(selectedSrc.Url))
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("刷新订阅"))
                {
                    var err = RefreshSavedSource(selectedSrc.Key);
                    if (err != null) hint = err;
                    if (importing != null) return;
                }
            }
            if (hiddenCnt > 0)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton($"恢复已删({hiddenCnt})")) RestoreHiddenNodes(selectedSrc.Key);
            }
            ImGui.SameLine();
            if (ImGui.SmallButton("删除此来源"))
            {
                DeleteSource(selectedSrc.Key);
                return;
            }
        }

        ImGui.SetNextItemWidth(295);
        if (ImGui.InputTextWithHint("##filter", "筛选名称、地区或协议", ref filter, 128)) page = 0;
        ImGui.SameLine();
        if (ImGui.SmallButton("清空已选")) ClearAllSelections();

        var scopeSources = selectedSrc != null ? new[] { selectedSrc } : savedSources.ToArray();
        var visible = scopeSources
            .SelectMany(s => s.Nodes.Where(n => !n.Deleted).Select(n => (Source: s, Node: n)))
            .Where(x => x.Node.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)
                     || x.Node.Kind.Contains(filter, StringComparison.OrdinalIgnoreCase)
                     || x.Source.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .ToList();

        int pages = Math.Max(1, (visible.Count + PageSize - 1) / PageSize);
        page = Math.Clamp(page, 0, pages - 1);

        if (ImGui.BeginTable("nodes", 5, ImGuiTableFlags.RowBg | ImGuiTableFlags.Resizable | ImGuiTableFlags.BordersInnerV))
        {
            ImGui.TableSetupColumn("选择", ImGuiTableColumnFlags.WidthFixed, 42);
            ImGui.TableSetupColumn("节点");
            ImGui.TableSetupColumn("协议", ImGuiTableColumnFlags.WidthFixed, 88);
            ImGui.TableSetupColumn("状态", ImGuiTableColumnFlags.WidthFixed, 120);
            ImGui.TableSetupColumn("操作", ImGuiTableColumnFlags.WidthFixed, 54);
            ImGui.TableHeadersRow();
            foreach (var item in visible.Skip(page * PageSize).Take(PageSize))
            {
                var e = item.Node;
                ImGui.PushID($"{item.Source.Key}_{e.Id}");
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                bool tick = e.Selected;
                if (e.Reason == "" && ImGui.Checkbox("##pick", ref tick))
                {
                    var err = ToggleSavedNode(item.Source.Key, e.Id, tick);
                    if (err != null) hint = err;
                }
                ImGui.TableNextColumn();
                ImGui.TextUnformatted(e.Name);
                if (ImGui.IsItemHovered()) { ImGui.BeginTooltip(); ImGui.TextUnformatted($"{item.Source.Name} · {e.Name}"); ImGui.EndTooltip(); }
                ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Kind);
                ImGui.TableNextColumn(); ImGui.TextUnformatted(e.Reason != "" ? e.Reason : e.Selected ? "已选择" : "可用");
                ImGui.TableNextColumn();
                if (ImGui.SmallButton("删除")) DeleteSavedNode(item.Source.Key, e.Id);
                ImGui.PopID();
            }
            ImGui.EndTable();
        }
        if (ImGui.SmallButton("上一页") && page > 0) page--;
        ImGui.SameLine(); ImGui.TextUnformatted($"{page + 1} / {pages}   筛选 {visible.Count}   已选 {SavedSelectedCount}");
        ImGui.SameLine(); if (ImGui.SmallButton("下一页") && page + 1 < pages) page++;
    }

    private static async Task<Sample[]> RunSelection(string path, string data, Listing[] selected, Uri url, CancellationToken stop)
    {
        if (selected.Length == 0) return [];
        var r = await Subscription.Run(path, EngineHash.Value, data, url.AbsoluteUri, selected.Select(x => x.Id).ToArray(), stop).ConfigureAwait(false);
        var rows = r.Samples?.ToDictionary(x => x.Id) ?? throw new ImportError("组件未返回测试数据。");
        return selected.Select(e =>
        {
            var s = rows[e.Id];
            return new Sample($"{e.Name} [{e.Kind}]", s.Bytes, TimeSpan.FromMilliseconds(s.Millis), s.Status);
        }).ToArray();
    }
}
