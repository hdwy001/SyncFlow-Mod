# SyncFlow-Mod (v0.3.1-Mod)

基于原版 **SyncFlow 0.3.0** 的 FFXIV（卫月 Dalamud API 15）多节点并行模组分流插件增强版，面向国服（CN）与 **LightlessSync 3.3.3.0 / 3.3.3.1** 稳定版优化。

> 🔌 **卫月自定义插件库链接（推荐直接添加安装）**：
> ```text
> https://raw.githubusercontent.com/hdwy001/SyncFlow-Mod/main/pluginmaster.json
> ```
>
> 📦 **手动下载压缩包**：请前往右侧 **[Releases](../../releases/latest)** 下载 `SyncFlow-0.3.1-Mod-CN-Windows-x64.zip`

---

## 主要新增与优化

1. **兼容 LightlessSync 3.3.3.0 / 3.3.3.1**
   - 经 .NET 元数据验证 `LightlessSync 3.3.3.1`（MVID `8992dc8b-852e-4a6d-be74-5160de996d0d`）与 `3.3.3.0` 内部托管结构完全一致；
   - 在 `LightlessBridge.cs` 中同时白名单放行 `3.3.3.0` 与 `3.3.3.1`，并完整保留所有运行期 `SocketsHttpHandler` 安全校验。
2. **订阅与节点持久化自动保存**
   - 所有导入的订阅分组、订阅链接、解析后的节点清单、勾选状态、单节点删除记录与手填 HTTP/SOCKS5 代理列表均自动保存至 `%APPDATA%\XIVLauncherCN\pluginConfigs\SyncFlow\subscriptions.json` 与卫月插件配置；
   - 重启游戏或重载插件自动恢复，无需反复导入；支持一键刷新订阅并保留原勾选的同名节点。
3. **支持多种节点导入与单节点增删**
   - 支持 **HTTPS 订阅链接**（Clash / Mihomo YAML、Base64、URI）；
   - 支持 **直接粘贴原始节点文本**（单条/多条 `vless://`、`vmess://`、`trojan://`、`ss://`、`hy2://`、Base64 或 Clash YAML）；
   - 支持 **手填 HTTP / SOCKS5 代理**（最多保存 20 个）；
   - 支持单个节点删除/恢复、整组删除与清空勾选。
4. **内置本地 WebUI（仅监听 `127.0.0.1`）**
   - 在游戏内 SyncFlow 顶部点击 **「开启 WebUI」→「浏览器打开」**（默认 `http://127.0.0.1:17890/`，端口冲突自动顺延）；
   - 无需管理员权限（纯托管 `TcpListener` 实现，严格校验本机 `Origin`）；
   - 可在浏览器中关键词实时搜索筛选、勾选、导入/粘贴/新增/删除节点，并直接开启/停止分流与实时查看每条线路并发和流量统计。

---

## 快速安装（国服 CN）

1. 从 [Releases](../../releases/latest) 下载 `SyncFlow-0.3.1-Mod-CN-Windows-x64.zip` 并解压到本地固定目录（不要放进 Lightless 目录）。
2. 确保 `CN/` 目录下同时包含 `SyncFlow.dll`、`SyncFlow.json`、`SyncFlow.Check.exe` 三个文件。
3. 游戏内输入 `/xlsettings` → **实验性功能 → 开发插件位置**，添加 `CN\SyncFlow.dll` 的完整路径并保存（如之前挂过旧版 SyncFlow 开发路径请先移除）。
4. 游戏内输入 `/xlplugins` → **开发工具 → 已安装开发插件**，启用 **SyncFlow · 模组分流**。
5. 在 Lightless 设置 → **传输设置** 中开启 **Lightspeed 下载**，将**最大并行下载数**设为至少 `2`（推荐 `4~6`），推荐开启 **优先下载 XUBC7 纹理**。
6. 游戏内输入 `/syncflow` 打开插件窗口即可使用。

---

## 从源码构建

需要 **.NET 10 SDK** 与本地卫月（Dalamud API 15）依赖目录（包含 `Dalamud.dll`、`Dalamud.Bindings.ImGui.dll`、`InteropGenerator.Runtime.dll`）：

```powershell
$env:DALAMUD_HOME = "$env:APPDATA\XIVLauncherCN\addon\Hooks\dev"
dotnet build src/SyncFlow/SyncFlow.csproj -t:Rebuild -c Release -o dist/CN
```

运行核心单测：

```powershell
dotnet run --project tests/CoreChecks.csproj -c Release
```

> Go 引擎位于 `engine/`（基于 Mihomo v1.19.36，未包含 `vendor/` 目录；构建 `SyncFlow.Check.exe` 后请按 `build.sh` 同步更新 `src/SyncFlow/EngineHash.cs` 中的 SHA-256）。

---

## 开源许可与致谢

本项目基于上游 **SyncFlow 0.3.0** 与 **Mihomo v1.19.36** 修改，遵循 **GPL-3.0-only** 开源协议，详见 [LICENSE](LICENSE) 与 [ThirdPartyNotices.txt](ThirdPartyNotices.txt)。
