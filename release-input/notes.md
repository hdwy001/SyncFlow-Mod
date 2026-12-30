国服卫月 API 15 · Windows x64。原卫月订阅源可直接更新。

- 登录月海，打开 Lightspeed downloads。输入 `/syncflow`，先停止旧分流，勾选可信节点并点击「月海专属测速并开启分流」。游戏内与本地 WebUI 均可操作。
- 自动读取月海当前下载目录，按主机访问月海自己的测速服务，各自择优并固定。已移除后台学习和定时重新采样。未测通的主机默认使用月海原路线。重新测速需要先停止分流。
- 每个主机与每条候选线路组合读取两轮共 1 MiB 样本，另有连接和预读开销。默认只测已勾选的节点，也可选择全部可用节点。专属测速不改变登录勾选。通用测速保留 Cloudflare 供独立初筛。
- 已复测 IPv6 的 HTTPS 订阅导入、YAML、节点链接和 Base64，以及本地代理传输。已对照 3.3.3.0 和 3.3.3.7 发布程序集验证接口，3.3.3.1 仅确认已知构建标识。未使用真实账号或用户公网节点进行游戏实测。

[验证记录](https://github.com/hdwy001/SyncFlow-Mod/blob/v0.8.0-mod/docs/verification.txt) · [使用说明](https://github.com/hdwy001/SyncFlow-Mod/blob/v0.8.0-mod/README.md)

SHA-256 `e9195e50b00bc054cdea17a59e47f753d904ac6b8b63d612f872e680c3927604`
