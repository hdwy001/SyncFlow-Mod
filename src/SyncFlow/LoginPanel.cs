using System.Net;
using Dalamud.Bindings.ImGui;

namespace SyncFlow;

public sealed partial class Plugin
{
    private bool loginStartup, loginOnLoad;
    private long loginCheck, nextLoginTest;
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
            var candidate = new LoginBridge(exposed);
            foreach (var src in savedSources)
                foreach (var n in src.Nodes.Where(n => n.Selected && !n.Deleted && n.Reason.Length == 0))
                    choices.Add(FileLane.SubscriptionNode(n.Name, engine, EngineHash.Value, src.Content, n.Id, login: true));
            foreach (var node in nodes.Where(n => n.Selected))
                choices.Add(FileLane.Manual(node.Route, node.User.Length == 0 ? null :
                    new NetworkCredential(node.User, node.Password), login: true));
            if (choices.Count != Total) throw new InvalidOperationException();
            login = candidate;
            var ctsLogin = loginStop = new CancellationTokenSource();
            var snapshot = choices.ToArray();
            measuring = Task.Run(() => LoginRoute.Choose(candidate.Stock, snapshot, ctsLogin.Token));
            nextLoginTest = Environment.TickCount64 + 30000;
            loginText = "正在比较月海原线路和所选节点…";
        }
        catch
        {
            foreach (var lane in choices) lane.Release();
            StopLogin("月海构建或网络组件不匹配，未启用登录加速。");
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
        ImGui.TextWrapped("月海线路请选 Automatic。使用下方勾选的可信节点，单节点也可用，无需开启下载分流。仅主站就绪检查、认证和 WebSocket 建连参与，其他网关和协商保持原样。");
        ImGui.TextWrapped(loginText);
        if (login != null || loginOnLoad)
        {
            if (ImGui.Button("停止登录加速")) StopLogin("已恢复原线路，不断开现有连接。");
        }
        else if (Environment.TickCount64 < nextLoginTest)
            ImGui.TextUnformatted("请稍后再检测，避免频繁请求主站。");
        else if (ImGui.Button("检测并启用登录加速"))
        {
            if (Lightless() is { } p) StartLogin(p);
            else loginText = "请先加载月海。";
        }
        if (ImGui.Checkbox("下次加载时用已保存的勾选节点检测", ref loginStartup))
        {
            if (!loginStartup) loginOnLoad = false;
            Save();
        }
        ImGui.TextWrapped("节点仅在检测时读取。更改选择后需停止并重新检测。已建立的连接不会迁移，手填密码不会保存。");
    }
}
