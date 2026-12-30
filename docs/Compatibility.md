# SyncFlow-Mod 0.8.0 技术说明

安装与状态判读见同目录的使用说明.txt。docs/SyncFlow-Design.zh-CN.md 记录 0.1 的历史范围。

## Lightless 更新后的判断

每次点“开启分流”时检查 Lightless 3.x。3.3.3.0 和 3.3.3.7 分别使用 SendDownloadRequestAsync 和 OpenDownloadBodyAsync，两套入口均已加入。Compatibility.cs 以只读方式检查 DLL，先确认文件与已加载模块的 MVID 一致，再解析下载和发送方法、相关异步状态机与部分回调的 IL。它将元数据编号换成名称与签名，对编译器生成的部分序号做归一化，计算 SHA-256，与内置的两份下载逻辑指纹比对。版本号、模块标识和无关类型不会直接参与指纹计算。没有联网下载规则或执行远程脚本。

若更新保留了已核对的下载逻辑和对象结构，沿用此插件即可。Lightless 重载时停止原分流，用户再次点击开启后重新检测。指纹只覆盖选定的方法，不保证未来构建的全部行为相同，也不能验证发行方身份。请只安装可信来源的 Lightless。新编译器、日志或内部流程的改变也可能触发保护。沿用仓库对 3.3.3.1 和 MVID 8992dc8b-852e-4a6d-be74-5160de996d0d 的精确匹配例外，该构建通过版本与模块标识匹配后仍须通过运行期结构检查，本次没有该版本实物复测。其他版本若无法读取对应 DLL、指纹不符、实际网络处理器不符或主版本变化，保持原版。新增逻辑仍需复核、修改适配代码或内置指纹并重新构建。卫月 API 大版本变更另行适配。

## 运行路径

LightlessBridge.cs 通过反射从宿主取得 FileTransferOrchestrator 单例，确认 _httpClient 字段类型、处理器和默认头后，临时替换这一处 HttpClient 引用。仅选择无账号认证或额外请求头、无请求体的 HTTPS 443 GET，要求 Accept-Encoding 为 identity，目标为域名或 2000::/3 内无作用域的 IPv6 地址。未识别的请求交回原处理器。Lightless 负责重定向、重试、限速、解压、缓存和文件验证。不改磁盘上的 Lightless 文件。

订阅节点会将带方括号的 IPv6 主机名标准化，保留 ip-version 选项。出站组件通过 Go 系统解析路径支持 A / AAAA 和本机 hosts，目标域名交给代理时由代理决定实际出口。IPv6 字面量通过 DstIP 传递。手填 HTTP、SOCKS5 和直连使用 .NET 自身的网络栈。IPv6 节点并不保证最终 CDN 也是 IPv6，地址族、连通性与时延取决于本机和服务端。

MoonTrial.cs 从当前 DownloadCatalog.Servers 读取服务器列表，按 IdnHost 去重。使用月海的 SendRequestAsync 创建原生测速 GET。只有指定异步调用中目的地址与当前目录的 speedtest/run 完全一致时才送入候选线路。不同目的地址、重定向、非预期响应、过短样本和中途换会话的结果均不采用。其余并发请求走原处理器。测速结束后恢复引用，再安装按主机固定的下载分流。没有从磁盘读取账号信息，也不存储原生测量请求的认证头。

HostRouting.cs 每轮最多记录 64 个主机，择优表保存各主机的固定首选、测速延迟与吞吐量。域名比较忽略大小写。实际文件只更新流量与任务统计，不产生新测速样本。未测通主机使用原路径。手动分流按忙闲分配。配置不持久化主机映射、下载地址或测速样本。

ParallelFiles.cs 负责统计。在响应体结束或被释放时才交还占用。已建立的连接不做迁移，分流入口异常时新请求走原处理器。直链出口的 HTTP 版本最高 2，支持退到 1.1。原路径保留原有版本策略。若运营方把签名与出口 IP 绑定，可能出现 403 并退回原版。

FilePipe.cs 与 engine/filepipe.go 通过单次连接专用的匿名管道连接订阅节点。仅转发 HTTPS 握手和密文。每个连接先校验随包工具摘要。传给本地组件的是内存中的订阅、选中序号及目标主机，不包含文件 URL 或账号认证头。手填和直连走独立 .NET 处理器。出站工具不监听端口。用户开启 WebUI 后，插件会监听本机 IPv4 回环地址。较多节点或频繁建立新连接会增加处理器、内存、握手开销，首次建议两节点。关闭后在途任务可以完成，未结束前不会再次开启。

## 核查范围（历史版本记录见下，本次结果见 verification.txt）

- tests/AdaptiveChecks.cs 检查固定映射、时间推进、手动指定与未测主机回退。tests/MoonChecks.cs 和 tests/moon_loop.py 检查按主机独立测速与选择。tests/IPv6Import.cs 和 tests/loopback.py 使用本地 IPv6 TLS 订阅源验证导入。

- 宿主依赖为国服和国际服 API 15.0.5.0。LightlessSync.dll 3.3.3.7 测试构建 SHA-256 为 127f9a97bb6db5a96305e9a0be14919763ac42b9d009731624a220c85492b010，3.3.3.0 稳定构建为 cadefc79566b59cd94ed164bc11de94a7f47bb74599a983703548d0519fa23bb。
- [原版源码 3.3.3.0](https://git.lightless-sync.org/Lightless-Sync/LightlessClient/archive/3.3.3.0.zip) 中 WebAPI/Files/FileDownloadManager.cs 的文件请求分支和 WebAPI/Files/FileTransferOrchestrator.cs 的 SendRequestInternalAsync 是稳定版的判定依据。另检查了测试分支的 FileDownloadManager.Response.cs 和 FileTransferOrchestrator.cs。仓库、游戏文件和第三方 DLL 没有做磁盘写入修改。
- 对照真实发布程序集的托管类型，在空白对象容器内安装和解除桥接，模拟符合该版本特征的请求。每组两条线路必须都到达本地 TLS 服务才返回不同文件，各 1.5 MiB。比较 SHA-256、流式读取、非文件旁路、关闭恢复、失败不重放及连接复用。该测试未启动游戏、登录、执行 Lightless 的完整调度或缓存管线。未测试 Windows 实机、真实模组、商用节点、国服网络表现。测试结果见 docs/BridgeChecks.log。每种卫月与 Lightless 组合包含 HTTP + SOCKS5 的 IPv4、IPv6、IPv6 字面量目标、localhost 限 IPv6 解析四组，以及 Trojan + VLESS 的 IPv4、IPv6 两组。测试仅经回环，2001:db8::12 为本地代理映射的文档地址，不验证公网 IPv6。
- Mihomo v1.19.36 出站模块随工具提供，GPL-3.0，见 engine/LICENSE 和 engine/vendor。没有使用其系统代理或规则管理功能。

## 构建

以下为 Linux x64 开发机项目根目录 Bash 命令，无需 sudo。准备 Go 1.25.5、.NET 10 SDK、Python 3.11+ 和 OpenSSL。将国服与国际服 API 15 依赖目录分别指定为 DALAMUD_CN 和 DALAMUD_GLOBAL 环境变量。每个目录应含 Dalamud.dll、Dalamud.Bindings.ImGui.dll、InteropGenerator.Runtime.dll。

```bash
bash build.sh
```

编译脚本同时更新 src/SyncFlow/EngineHash.cs。修改辅助程序后务必同步重新编译插件。国服和国际服各自使用对应依赖，输出在 dist 下。Windows 安装只需解压对应的预构建目录，无须安装开发工具。

## 测试

以下为 Linux 开发机项目根目录 Bash 命令，无需 sudo。请先确认本机 localhost 同时映射到 127.0.0.1 和 ::1。测试仅在本机启动临时回环服务，证书仅对此次测试进程生效。

```bash
export SYNCFLOW_ENGINE="$PWD/dist/check-linux"
python3 integration/profiles.py
dotnet run --project webchecks -- CN "$DALAMUD_CN"
dotnet run --project webchecks -- Global "$DALAMUD_GLOBAL"
python3 tests/loopback.py
python3 tests/tunnels.py
(cd engine && CGO_ENABLED=0 go test -buildvcs=false -mod=vendor -trimpath -v .)
```

另在同一 Linux 开发终端运行集成测试，普通用户无需 sudo。先将 LL_STOCK 环境变量指向解压后的 [Lightless 3.3.3.0 发布目录](https://git.lightless-sync.org/Lightless-Sync/LightlessClient/releases/download/3.3.3.0/LightlessClient.zip)，或对应的 3.3.3.7 测试构建，保持前述三个环境变量有效。该目录应直接包含 LightlessSync.dll 及其依赖。请只用可信的原版文件。

```bash
python3 integration/loop.py
```

原版 Lightless 和卫月二进制不随源码分发。tests/check_lightless.py 用于只读接口核查。

可选的 WebUI 模拟交互测试使用 jsdom 26。请在项目根目录让 Node.js 能解析 jsdom 后，运行 `node webchecks/host-ui.cjs`。
