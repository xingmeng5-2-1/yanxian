# 沿线 · yanxian

沿线 1.4 是一个 Windows x64 桌面启动器。它把指定应用的**新连接**转发到本机 SOCKS5 代理，不需要开启 TUN。不同应用可以单独开关，也可以同时开启。

> 本仓库只提供源码和说明，不含安装包、驱动二进制文件或个人配置。沿线本身不提供代理节点。

## 使用方法

1. 启动 Clash 或其他本地代理工具，确认它在 `127.0.0.1` 提供免认证 SOCKS5 服务。在沿线中填写对应端口（默认 `7897`），先测试端口。
2. 将目标应用的可执行文件添加到列表，打开右侧开关，再启动应用或让它重新连接。若要转发 UDP，本机代理和所选节点都需要支持 UDP。
3. 需要彻底重启应用时，先保存工作，再使用该应用的「结束运行」。确认前核对进程和路径，强制结束可能丢失未保存的数据。

首次开启转发时，中继程序会请求管理员权限来加载 WinDivert 驱动。驱动在系统网络层工作，可能与其他网络工具或游戏保护程序冲突。关闭最后一个开关会停止中继；退出后重新打开沿线，需要手动开启所需应用的开关。

端口测试通过只表示本机代理能够响应，不代表目标应用已经走代理。已建立的连接可能需要重连，关闭转发后新连接可能直连。

## 源码结构

| 目录 | 内容 |
| --- | --- |
| [src](src/) | WPF 界面、应用管理、中继程序及构建脚本 |
| [src/upstream](src/upstream/) | ProxyBridge 转发引擎源码及 [MIT 许可证](src/upstream/LICENSE) |
| [src/driver](src/driver/) | WinDivert 头文件及 [许可证](src/driver/LICENSE) |
| [setup/src](setup/src/) | 安装器界面、安装与升级逻辑、构建脚本 |

## 构建启动器

在 Windows x64 上准备 PowerShell 7、Visual Studio Build Tools（MSVC x64、Roslyn 和 .NET 桌面工具）、Windows SDK 及 .NET Framework 4.8 WPF。

从 [WinDivert 官方发行页](https://github.com/basil00/WinDivert/releases) 获取 2.2.2-A 的 x64 文件，将 `WinDivert.dll`、`WinDivert.lib` 和 `WinDivert64.sys` 放入 `src/driver/`。在仓库根目录执行：

```powershell
pwsh -File .\src\icon.ps1
pwsh -File .\src\build.ps1
```

输出目录为 `build/Line/`。主程序与同级的 `runtime/` 应一起使用。构建脚本会校验驱动、动态库和上游入口源文件的 SHA-256。如果校验失败，请核对版本和文件内容，包括源文件的换行格式。

## 安装器与升级

安装器需要单独准备发行文件，不能仅凭本仓库直接生成。请在 `setup/src/` 中准备启动器发行包 `沿线启动器-1.4.zip`、图标 `Line.ico`、文件清单 `payload.sha256` 和旧版识别表 `legacy.sha256`。核对实际发行包的内容和摘要，更新 [安装器构建脚本](setup/src/build.ps1) 中对应的校验值后再构建。

升级时先退出沿线，选择原安装根目录，而不是 `runtime/`。1.4 只保留一个 `runtime/`，会复用校验一致的组件。旧文件仅在名称和摘要符合迁移清单时才会处理。安装器遇到未知文件或文件占用时可能停止或回退；回退不等同于断电恢复，也不会自动保存历史版本。
