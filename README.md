<p align="center"><img src="assets/icon.png" width="96" height="96" alt="SyncFlow 双向水晶箭头"></p>

<h1 align="center">SyncFlow-Mod</h1>

<p align="center">Lightless 模组并行下载 · 卫月 API 15 · Windows x64</p>

当多份模组同时下载时，SyncFlow 将新文件分给不同线路。你可以让两条普通线路分担下载，也可以把直连加进来。单个文件不会拆分，节点共用同一个出口时，实际速度可能没有变化。

## 获取插件

- **卫月国服订阅版现为 [0.8.0-Mod](https://github.com/hdwy001/SyncFlow-Mod/releases/tag/v0.8.0-mod)**。在卫月插件安装器检查更新，无需更换订阅地址。可查看[本版源码](https://github.com/hdwy001/SyncFlow-Mod/tree/v0.8.0-mod)和[验证记录](https://github.com/hdwy001/SyncFlow-Mod/blob/v0.8.0-mod/docs/verification.txt)。
- 登录月海并开启 Lightspeed downloads，输入 `/syncflow`。先停止旧分流，选好可信节点，点「月海专属测速并开启分流」。插件自动读取当前月海下载目录，每个下载主机分别选出最快且稳定的线路，本轮保持固定。默认只测勾选的节点，也可以选择全部可用节点。
- 每个主机与每个候选节点读取两轮共 1 MiB 样本，另有连接与预读开销。未测通的主机走原版，停止后可重测。专属测速不改变登录勾选。通用测速仍用 Cloudflare，供单独初筛使用。
- 已完成本地 IPv6 订阅导入和传输测试，覆盖 YAML、节点链接及 Base64。详见[使用说明](https://github.com/hdwy001/SyncFlow-Mod/blob/v0.8.0-mod/README.md)。
- [月海主站登录加速](https://github.com/hdwy001/SyncFlow-Mod/blob/v0.8.0-mod/docs/Login.zh-CN.md)默认关闭。月海服务线路选 Automatic，勾选可信节点，点「测试主站并自动择优登录」。已补上 3.3.3.1 已知构建的登录识别。3.3.3.0 和 3.3.3.7 通过本地程序集检查，3.3.3.1 仅验证已知构建标识。尚未验证真实账号的公网长期表现。
- 使用自定义插件库时，在卫月设置中添加以下地址。若已经手动装了开发版，请避免重复加载。

```text
https://raw.githubusercontent.com/hdwy001/SyncFlow-Mod/main/pluginmaster.json
```

## 下载分流设置

主分支保留 0.4.0 源码。下列说明适用于下载功能。0.8.0 的下载分流另支持按实际下载主机自动选路。

1. 在 Lightless 打开 Lightspeed downloads，把最大并行下载数设为至少 2。初次建议 3 或 4。
2. 游戏内输入 `/syncflow`。导入 Clash / Mihomo HTTPS 订阅、粘贴节点文本，或手填 HTTP / SOCKS5。也可点“开启 WebUI”和“浏览器打开”进行管理。
3. 专属测速会自动开启分流。手动分流可勾选 1～5 条可信线路，另可加入直连，按忙闲分配。已有的传输会沿用原路径。
4. 在多人同时加载未缓存文件时，观察“峰值同时使用”和各线路“已读 MiB”。峰值至少为 2 且两条线路都有流量，说明多条线路参与了下载。

## 0.4.0 的兼容范围

| 项目 | 行为 |
| --- | --- |
| Lightless 3.x 更新 | 每次开启时核对下载逻辑和实际对象。兼容的小更新可沿用现有插件。重载后需要再次手动开启。 |
| 已检查的构建 | 使用 3.3.3.0 和 3.3.3.7 的发布程序集做了本地桥接测试。沿用 0.3.1-Mod 对指定 3.3.3.1 构建的匹配规则，本次未复测该构建。 |
| IPv6 | 支持 IPv6 节点、双栈域名和符合条件的 HTTPS IPv6 直链。手填示例为 `socks5://[2001:db8::10]:1080`，请换成自己的地址。 |
| 请求范围 | 仅分配符合特征的匿名 HTTPS 文件直链。登录、上传、续传、排队等走原路径。不会修改 Lightless DLL 或系统代理。 |
| 异常 | 未知下载逻辑不启用。分流出错后新请求走原路径，失败请求由原版决定是否重试。 |

### 订阅和隐私

新导入的订阅或粘贴内容默认只供本次使用。勾选保存会把这一组的链接、节点数据及其中的凭据**明文写入本机**的 `subscriptions.json`，请勿分享此文件。原有已保存分组会保留。手填代理仅保存地址和选择，用户名和密码只在本次会话使用。可选 WebUI 仅监听本机 IPv4 回环地址，默认为 127.0.0.1 端口 17890，端口被占用时会顺延。页头及标签页图标随 DLL 提供。

## 构建与验证

[使用说明](docs/使用说明.txt) · [兼容判断、构建与测试](docs/Compatibility.md) · [本地传输记录](docs/BridgeChecks.log) · [WebUI 检查](docs/WebChecks.log)

构建需要 .NET 10 SDK、Go 1.25.5 和对应的卫月依赖。Git 仓库不含 vendor，首次构建需下载 Go 依赖。源码压缩包附带 vendor。国服和国际服都已编译，本地测试未启动游戏或连接真实模组服务器，公网 IPv6 和晚高峰性能仍需实机验证。

基于 SyncFlow 与 Mihomo v1.19.36，遵循 [GPL-3.0-only](LICENSE)。参见 [第三方声明](ThirdPartyNotices.txt)。
