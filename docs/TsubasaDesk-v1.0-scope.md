# Tsubasa Desk v1.0.0 升级范围与验收记录

> 当前发布版本：**v1.0.1**。数据源核对到 2026-12-27：官方 Yamabiko／tsubasa **v313.05**，Android 仓库 **v1.0.18**。
> 本轮以 v0.10.0 为基础，继续使用官方 `yamabiko.exe` 和官方 Wintun，不重写传输协议。

## 已完成

### v1.0.0 新增

- **可选 TUN 全流量**：设置 →「连接方式」选择系统代理（默认）或 TUN。TUN 只支持规则分流或全局代理；使用核心 adapter 模式，创建 `TsubasaDesk` Wintun 适配器，配置 IPv4、DNS 和路由，不启动本地 SOCKS 前端、不接管 Windows 系统代理。Direct 模式、已启用的其他系统代理或已知 VPN/虚拟网卡会阻止启动并给出说明；不会修改其它程序设置。规则分流将自定义 `domain`/`exact`/`keyword`/CIDR 转为官方 `rules`；官方采用“最具体优先”和国内网络表，界面明确提示与系统代理的“首条命中”不同。IPv6 仅可选 block 或 direct（绕过），不承诺经隧道。
- **管理员引擎宿主**：`TsubasaDesk.exe --engine-host` 无界面模式，同一 `TsubasaDesk.exe` 通过 `runas` UAC 启动。主界面保持普通用户；宿主在本次程序运行期间复用，自动重连和切换节点不再次 UAC。命名管道限制当前用户/本机；宿主校验核心只能在应用目录、只接收结构化节点、规则和启停命令；密码不在日志/配置/命令行。宿主设置管道断开清理和 Windows Job Object kill-on-close；断开后核心与临时配置清理，宿主继续待机到退出。登录自动连接遇管理员模式不自动弹 UAC，改为显示窗口提示。
- **Fake-TCP / faketcp-auto**：纳入官方 WinDivert **2.2.2 x64**（`WinDivert.dll`、已签名 `WinDivert64.sys`、LGPL/GPL 双许可），随包和每个激活的核心版本目录自动保存；链接解析、编辑器运输方式、look=quic/tls 组合和需要管理员判定全部接入。系统代理模式下仍使用本地分流与命中统计；TUN 可与 UDP/Fake-TCP 同用。加载驱动可能被游戏反作弊拒绝。
- **诊断与修复**：诊断增加连接方式、管理员宿主状态、WinDivert 文件及虚拟网卡；一键修复对残留 `TsubasaDesk` TUN 适配器提示重新连接核心或重启，不直接改路由/网卡。

### 此前已并入的升级

- v0.10.0：官方核心 **313.05**、真实零填充版号、更新器接受新 Windows 包并忽略 GUI/Flutter、`312.25→313.05` 更新/回滚；313.05 不再写 `[obfs] prefix`（回滚旧核保留）；QUIC 缺站点默认、旧站点警告、服务端版本提示、遥测“运行总览”与原始丢包。

### v1.0.1 修复

- 本机 Fake-TCP 一直握手的原因是系统中残留的 `WinDivert` 驱动服务仍指向一个已不存在的旧加速器驱动文件。Windows 服务日志报告 Event 7000“WinDivert 服务启动失败: 系统找不到指定的文件”。已备份注册表项并删除过期服务，使用随包 **WinDivert 2.2.2 x64** 重新注册到当前安装目录的有效驱动文件；之后真实节点 `faketcp + look=tls` 握手约 0.1 秒成功，SOCKS 返回成功。
- 管理员宿主日志改为写入 `<data>\logs\app.log`，与主界面共用；之前误写到 `<data>\app.log`，运行日志窗口看不到核心错误。
- 增加 `WinDivertServiceHealth` 前置检查：`faketcp` / `faketcp-auto` 启动核心前，如 `WinDivert` 服务指向不存在的文件，立即提示清理，而不是一直显示握手中。此行为覆盖全部 274 项测试。

## 字段与验证边界

- 官方 CLI `/status` 仍不返回顶层 `sent`、`RTTVar` 或逐路径 `rateBps`。Android v1.0.17 的“应用层丢包”、精确抖动和本地体验分依赖其修改过的 Go 桥接层（`Stats.Sent` 等），Windows 不伪造这些指标；继续使用官方 `score`、FEC 后 `loss_pct`、原始路径 `loss`/`loss_in` 和本机采样 RTT 波动。
- 真实 313.05 核心已通过 `-check` 接受 TUN、普通 Fake-TCP、faketcp-auto+QUIC 的生成配置。宿主用真实 `TsubasaDesk.exe --engine-host` 启动/停止/重启真实核心（系统代理 + UDP，本地丢弃地址），验证后无残留 `yamabiko`。当前会话权限缺少 Wintun 所需的 Windows 特权，实际 TUN 网卡创建在本地测试中失败并由宿主正常清理；真实 TUN 数据流量和 FakeTCP 驱动加载保留给管理员 UAC 下的本机验收，需要人工逐项确认。
- TUN 的真实路由/DNS/网卡清理和 FakeTCP 驱动安装是上游 Yamabiko/WinDivert 行为；客户端负责提权、配置、正常停止与失败清理。FakeTCP 已在清理旧服务后实网验证成功；TUN 仍未实网验证。成功验收前，不把“已接受配置”写成“实网通过”。

## 仍未实施

- `also=` 多地址：上游需要 `nodes=` 链接并在运行配置内写密码；与当前“密码不写入运行配置”安全边界冲突，只校验导入，不启用额外地址。
- Mesh/Machines、节点模式应用分流、按应用分流（`[apps]`）的正式支持、通过 TUN 的 IPv6 隧道、`via` 中继链、Windows 服务与核心自更新、代码签名。
- Android 专属省电/快捷磁贴/二维码/TUN More 不移植。

## 后续验收门槛

1. 在普通用户上下文从资源管理器启动，确认 UAC 只出现一次；拒绝 UAC 时不变更代理/路由/网卡。
2. 用真实节点打开 TUN：浏览器、DNS、规则直连正常，断开后 `TsubasaDesk` 适配器与核心均退出，系统代理状态不变；强制终止界面时宿主会自动清理。
3. 用真实节点测试 Fake-TCP 或 faketcp-auto，确认日志加载 WinDivert 并可正常断开；检查反作弊警告文案。
4. 保留默认系统代理+UDP 的无 UAC 回归、核心更新/回滚、自动重连和节点切换测试。
5. 用户确认本机 v1.0.0 后再同步 Git、打 tag、发 Release 并更新交接笔记。
