# 沿线 · Yanxian

Windows x64 按应用代理启动器。把需要代理的应用加入列表，为每个应用单独打开开关。可以直接导入订阅和选择节点，无需额外安装 Clash Verge，也不要求开启 TUN。

**[下载最新正式版](https://github.com/xingmeng5-2-1/yanxian/releases/latest)**　·　[所有版本与 SHA-256](https://github.com/xingmeng5-2-1/yanxian/releases)

## 开始使用

需要 Windows 10 / 11 x64 和 .NET Framework 4.8。请选择一种版本：安装版可选择目录及快捷方式，免安装版直接打开即可。两者使用同一个启动器和同一份当前用户数据。**不提供代理订阅或节点。**

1. 退出正在运行的旧版沿线。首次安装请选择空目录，不要选择 1.x 的安装目录或 `runtime` 子目录。安装版文件名含 `Setup`，免安装版含 `Portable`。
2. 在「代理出口」选择「内置节点」，点击「导入订阅，选择节点」。可以输入订阅链接、粘贴内容或选择本地文件。
3. 点击「读取节点」，按名称、地区或协议搜索，选中节点后点击「保存并使用」。游戏需要 UDP 时可勾选「仅显示 UDP」筛选。
4. 添加应用的 EXE，或「从运行中选择」。打开应用旁的开关，或点击「启动并代理」。首次开启转发时，中继会申请管理员权限加载 WinDivert。
5. 只接管**新连接**。应用已有连接时，请让它重连；如需结束后台进程，可右键选择「结束并重启」。强制结束前请保存工作。

## 关于项目和在线更新

- 从 **2.0.0** 升级：先退出旧版。使用新版安装器时，浏览并选中仅含官方 2.0.0「沿线启动器.exe」的原安装目录，确认后原位升级。使用免安装版时，手动换用新版 EXE 即可。两者都沿用当前用户的列表和订阅。
- 从 **2.1.0** 开始：点击右上角「关于项目」查看作者、版本、仓库和版本记录。只有点击「检查更新」才请求 GitHub，不在后台自动下载。若有新正式版，点击「下载更新」，校验完成后点「重启并更新」。取消或关闭弹窗即放弃本次下载。
- 更新过程使用系统网络设置，仅从本仓库的 GitHub Releases 获取 Windows x64 免安装版。安装版也只替换启动器本身，保留路径和快捷方式，不更改订阅与应用列表。重启会中断转发，需要重新打开开关。
- 下载后核对文件大小、GitHub 提供的 SHA-256、程序集名称及版本；不安装预发布版或旧版。更新组件不申请额外权限。替换时先保留旧文件，新窗口出现后清理备份；如果新版未能启动或过早退出，会尝试恢复原版。若目录不可写、使用重定向目录或无法校验，请从「版本记录」手动下载。

## 节点与连接

| 入口 | 使用方式 |
| --- | --- |
| 内置节点 | 独立运行 Mihomo，自动分配回环端口。多个应用的开关相互独立，共用当前节点。 |
| 外部 SOCKS5 | 使用其他客户端在 `127.0.0.1` 提供的免密代理，端口可改。 |
| 检测入口 | 检查本地 SOCKS5 握手和所选模式的 UDP 关联，不等同于节点测速或端到端测试。 |

支持 Clash / Mihomo YAML、通用 Base64 订阅、多行分享链接、常见 sing-box 和 Xray / V2Ray JSON 出站配置，以及部分 Surge、Loon 和 Quantumult X 静态节点。常用协议包括 SS、SSR、VMess、VLESS、Trojan、Hysteria 2、TUIC、AnyTLS、SOCKS5 和 HTTP。仅导入可识别的单个节点，不照搬原配置的规则、脚本、监听端口和 TUN 设置。特殊插件、链式代理或非标准字段可能不兼容。

- 在线订阅直接访问服务商，不使用第三方转换站。请只导入可信来源，优先使用 HTTPS。无法直连时，可使用本地文件。导入内容最大 6 MB。
- 订阅链接和节点使用 Windows 当前用户的数据保护功能加密保存在 `%LOCALAPPDATA%\Yanxian\data`。运行组件按需释放到同级的 `runtime`。免安装版也会写入这些目录。
- 更新或更换正在使用的节点前会提示停止转发，保存后需要重新开启应用开关。关闭最后一个开关或退出软件后，新连接可能直连。
- 内置模式不写系统代理、防火墙或其他客户端配置。其他软件的全局 TUN、系统代理或应用自身代理仍可能改变实际出口。WinDivert 可能与其他网络工具或游戏保护机制冲突。

## 从源码构建

在 Windows x64 上准备 PowerShell 7、Visual Studio Build Tools（MSVC x64、Roslyn、.NET 桌面生成工具）、Windows SDK 和 .NET Framework 4.8 WPF。在仓库根目录执行：

```powershell
pwsh -NoProfile -File .\build.ps1
```

默认构建启动器和安装器，输出到 `build/dist/`。只需要免安装版时添加 `-PortableOnly`。首次构建需联网下载固定版本的依赖；缓存准备好后可以添加 `-Offline`。

构建后可运行 `pwsh -NoProfile -File .\tests\Update.Tests.ps1`，用隔离测试程序检查下载取消、校验失败、进程交接、重启和回退。不安装或启动真实客户端。

维护者发布新版时修改根目录 `VERSION`（三段数字），使用 `vX.Y.Z` 标签，上传构建输出中的 `Yanxian-X.Y.Z-Portable-x64.exe` 和 `Yanxian-X.Y.Z-Setup-x64.exe`，再设为 GitHub 最新正式版。在线更新需要免安装版文件名与标签一致且 GitHub API 提供 `sha256:` 摘要。自行维护分支时请同步更换 `ReleaseClient.cs` 中的项目路径及关于页链接，否则检查的仍是原仓库。

- [src/](src/)：WPF 界面、订阅解析、核心管理、进程控制及中继。
- [src/upstream/](src/upstream/)：基于 ProxyBridge 的 Windows 转发引擎源码。构建时在副本上应用本地调整。
- [src/driver/](src/driver/)：WinDivert 头文件和许可证。
- [setup/src/](setup/src/)：Windows 安装器及打包脚本。

## 许可与上游

Copyright (C) 2026 xingmeng5-2-1。沿线原创代码按 [GNU GPL v3.0](LICENSE)（`GPL-3.0-only`）发布，不提供担保。第三方组件保留各自的版权和许可。版本和源码地址另见 [Sources.txt](src/Sources.txt)。

| 组件 | 用途 | 源码与许可 |
| --- | --- | --- |
| Mihomo v1.19.36 | 独立运行的内置代理核心 | [对应源码](https://github.com/MetaCubeX/mihomo/archive/refs/tags/v1.19.36.zip) · [GPL v3](https://github.com/MetaCubeX/mihomo/blob/v1.19.36/LICENSE) |
| YamlDotNet 16.3.0 | YAML 解析 | [源码](https://github.com/aaubry/YamlDotNet/tree/v16.3.0) · [MIT](https://github.com/aaubry/YamlDotNet/blob/v16.3.0/LICENSE.txt) |
| ProxyBridge v4.4.0 Windows | 本地转发（有修改） | [上游](https://github.com/InterceptSuite/ProxyBridge/tree/v4.4.0_Windows/Windows/src) · [MIT](src/upstream/LICENSE) |
| WinDivert 2.2.2-A | Windows 网络驱动及库 | [源码](https://github.com/basil00/WinDivert/tree/v2.2.2) · [上游许可证](src/driver/LICENSE) |
