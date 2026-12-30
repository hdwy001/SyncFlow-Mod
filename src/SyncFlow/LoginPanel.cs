using System.Net;
using Dalamud.Bindings.ImGui;

namespace SyncFlow;

public sealed partial class Plugin
{
    private bool loginStartup, loginOnLoad;
    private long loginCheck, nextLoginTest;
    private int loginRetries;
    private LoginRoute.Latency[] loginReport = [];
    private string? LoginAction(bool enabled)
    {
        if (!enabled) { StopLogin("已恢复原线路。"); return null; }
        if (TestingNodes || login != null || measuring != null || loginOnLoad) return "请先完成当前操作。";
        if (Environment.TickCount64 < nextLoginTest) return "两次主站检测请至少间隔 30 秒。";
        if (Lightless() is not { } p) return "请先加载月海。";
        loginRetries = 0;
        StartLogin(p);
        return login != null || loginOnLoad ? null : loginText;
    }
    private string loginText = "未启用";
    private CancellationTokenSource? loginStop;
    private Task<LoginRoute.Result>? measuring;
    private LoginBridge? login;

    private static object? Lightless() => Pi.InstalledPlugins.FirstOrDefault(
        p => p.InternalName == "LightlessSync" && p.IsLoaded);

    private void StartLogin(object exposed)
    {
        var choices = new List<FileLane>();
        try
        {
            if (login != null || measuring != null) return;
            if (Total is < 1 or > MaxSelectedProxies || importing != null || pending != null)
            { loginText = "先选择 1～5 个可信节点，等待导入或测速结束。"; return; }
            loginReport = [];
            if (SavedSelectedCount > 0 && !File.Exists(engine))
                throw new LoginIssue("L09 · 缺少 SyncFlow.Check.exe，请重新安装插件。");
            var candidate = new LoginBridge(exposed);
            foreach (var src in savedSources)
                foreach (var n in src.Nodes.Where(n => n.Selected && !n.Deleted && n.Reason.Length == 0))
                    choices.Add(FileLane.SubscriptionNode(n.Name, engine, EngineHash.Value, src.Content, n.Id, login: true));
            foreach (var node in nodes.Where(n => n.Selected))
                choices.Add(FileLane.Manual(node.Route, node.User.Length == 0 ? null :
                    new NetworkCredential(node.User, node.Password), login: true));
            if (choices.Count != Total) throw new LoginIssue("L10 · 所选节点已失效，请重新勾选。");
            login = candidate;
            var ctsLogin = loginStop = new CancellationTokenSource();
            var snapshot = choices.ToArray();
            measuring = Task.Run(() => LoginRoute.Choose(candidate.Stock, snapshot, ctsLogin.Token));
            nextLoginTest = Environment.TickCount64 + 30000;
            loginText = "正在比较月海原线路和所选节点…";
        }
        catch (Exception ex)
        {
            foreach (var lane in choices) lane.Release();
            StopLogin(ex is LoginIssue issue ? issue.Message : $"L01 · 读取月海组件失败（{ex.GetType().Name}），请重新加载。");
            if (ex is LoginIssue { Retry: true } && loginRetries++ < 8)
            {
                loginOnLoad = true;
                loginCheck = Environment.TickCount64 + 1500;
                loginText = $"正在等待月海服务就绪（{loginRetries}/8）…";
            }
        }
    }

    private void StopLogin(string reason)
    {
        loginOnLoad = false;
        loginText = reason;
        if (loginStop is { } stop && measuring is { } task)
        {
            stop.Cancel();
            _ = task.ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) t.Result.Winner?.Release();
                _ = t.Exception;
                stop.Dispose();
            }, TaskScheduler.Default);
        }
        measuring = null;
        loginStop = null;
        try { login?.Dispose(); login = null; }
        catch { loginText = "加速已停止，恢复引用失败，请重载月海。"; }
    }

    private void LoginTick()
    {
        if ((!loginOnLoad && login == null) || Environment.TickCount64 < loginCheck) return;
        loginCheck = Environment.TickCount64 + 600;
        try
        {
            var plugin = Lightless();
            if (loginOnLoad)
            {
                if (plugin == null) return;
                loginOnLoad = false;
                StartLogin(plugin);
                return;
            }
            if (plugin == null || !login!.Matches(plugin))
            { StopLogin("月海已重载或网络组件改变，请重新检测。"); return; }
            if (measuring is { IsCompleted: true } task)
            {
                var result = task.GetAwaiter().GetResult();
                measuring = null;
                loginStop?.Dispose();
                loginStop = null;
                loginReport = result.Results;
                if (result.Winner == null) { StopLogin(result.Message); return; }
                login.Bind(result.Winner);
                loginText = result.Message;
            }
            if (login.Session?.Stopped == true) StopLogin("线路异常，后续请求已交回月海。");
        }
        catch { StopLogin("登录检查未完成，使用月海原线路。"); }
    }

    private void LoginPanel()
    {
        string state = login?.Session is { } session && !session.Stopped
            ? (session.InUse ? "主站加速中" : "等待月海下次自动选路")
            : measuring != null ? "检测中" : "原线路";
        if (!ImGui.CollapsingHeader($"登录加速   /   {state}###stable-login")) return;
        ImGui.TextWrapped("月海线路请选 Automatic。使用当前勾选的可信节点，单节点也可用，无需开启下载分流。仅主站就绪检查、认证和 WebSocket 建连参与，其他网关和协商保持原样。");
        ImGui.TextWrapped(loginText);
        foreach (var row in loginReport)
            ImGui.TextUnformatted($"{(row.Chosen ? "当前" : "候选")}  {row.Name}   {row.Success}/3   " +
                (row.Success == 3 ? $"中位 {row.MedianMs} ms   波动 {row.SpreadMs} ms" : "未通过"));
        if (login != null || loginOnLoad)
        {
            if (ImGui.Button("停止登录加速")) StopLogin("已恢复原线路，不断开现有连接。");
        }
        else if (Environment.TickCount64 < nextLoginTest)
            ImGui.TextUnformatted("请稍后再检测，避免频繁请求主站。");
        else if (ImGui.Button("测试主站并自动择优登录"))
        {
            if (LoginAction(true) is { } err) loginText = err;
        }
        if (ImGui.Checkbox("下次加载时用已保存的勾选节点检测", ref loginStartup))
        {
            if (!loginStartup) loginOnLoad = false;
            Save();
        }
        ImGui.TextWrapped("节点仅在检测时读取。更改选择后需停止并重新检测。已建立的连接不会迁移，手填密码不会保存。");
    }
}
