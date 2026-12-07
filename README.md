# HubRoute

**用已有代理启动 Unity Hub，把时间留给项目本身。**

HubRoute 是一款轻量、开源、跨平台的 Unity Hub 代理启动器。它可以自动发现系统代理或本机常见的 HTTP 代理，也支持手动填写地址，并将网络设置仅应用到 Unity Hub 及其子进程，而不是修改系统全局代理。

从 HubRoute 启动 Unity Hub 后，再打开 Unity Editor、Unity Package Manager 或通过 HTTPS 拉取 Git 依赖，通常都会沿用同一条网络链路。HubRoute 同时提供 Unity 官方 Hub 4.x MSIX 下载入口，不再指向旧版 3.x 安装程序。

[**下载最新版**](https://github.com/HinataYoki/Unity_HubRoute/releases/latest) · [快速开始](#快速开始) · [常见问题](#常见问题)

> **当前版本 0.2.3**
>
> HubRoute 不提供代理节点或网络隧道，使用前请先准备可用的本地或企业 HTTP 代理。

![HubRoute 主窗口](docs/screenshots/main-window.png)

## 主要功能

- **自动发现代理**：读取系统代理，并探测常见的本地 HTTP 代理端口。
- **三种连接方式**：自动代理、手动代理和直连，随时切换。
- **只影响 Unity**：代理设置仅作用于 Unity Hub 及其子进程，不改系统全局代理。
- **一条链路直达编辑器**：通过 Hub 打开的 Unity Editor、Package Manager 和 Git HTTPS 请求通常也会继承代理。
- **下载源预检**：测试连接和启动 Hub 前检查 Unity 国际下载 CDN，提前发现中国镜像分流、代理认证、TLS 和 HTTP 错误。
- **兼容新旧 Hub**：支持 Unity Hub 3.x 常规安装和 4.x MSIX 应用包，也可手动选择程序。
- **官方下载入口**：Windows 直达 Unity 官方 Hub 4.x MSIX，macOS 打开官方 DMG 下载页。
- **路径清楚可见**：自动定位 Hub 安装位置，长路径支持悬停查看和一键复制。
- **轻量便携**：Windows 版为单个 EXE，无需安装 .NET Runtime。
- **设置自动恢复**：记住连接方式、手动代理地址、Hub 路径和启动后退出选择。

## 快速开始

1. **启动代理。** 打开 Clash、Mihomo、V2Ray 等本地代理软件，或确认企业 HTTP 代理可用。
2. **打开 HubRoute。** 等待系统代理和 Unity Hub 环境检测完成。
3. **选择连接方式。** 通常选择“自动检测”；需要指定地址时选择“手动代理”；不需要代理时选择“直连”。
4. **准备 Unity Hub。** 已安装时确认程序路径；未安装时点击“浏览器下载”获取官方 Hub 4.x MSIX。
5. **启动 Unity Hub。** 点击“启动 Unity Hub”后会先用当前连接预检国际下载源；通过后继续启动，未通过时可选择取消或仍然启动。

点击“连接方式”右侧的“测试连接”会先检测代理端口，再检查 Unity 国际下载源；结果与检测结果并排显示。预检不会下载完整安装包，对安装包仅发送响应头请求。

![通过 Unity Hub 下载 Unity 编辑器](docs/screenshots/unity-hub-editor-download.png)

> **首次启动小提示**
>
> 为确保代理设置生效，HubRoute 会先关闭正在运行的 Unity Hub，再启动一个新的 Hub 进程；Unity Editor 不会被关闭。如果检测到 Editor 正在运行，HubRoute 会先询问是否继续。

## 支持平台

| 平台 | 启动 Unity Hub | 官方下载入口 | 支持状态 |
|---|---:|---:|---|
| Windows 10 21H1+ / Windows 11，x64 或 ARM64 | 支持 | Hub 4.x MSIX | 推荐 |
| macOS 13+，Intel 或 Apple Silicon | 支持 | 官方 DMG | 实验支持 |
| Linux x64 或 ARM64 | 支持 | 官方软件源说明 | 实验支持 |

Windows 版已针对主流使用场景完成实机验证；macOS 和 Linux 版仍会继续完善，欢迎反馈使用中遇到的问题。

## Windows 使用说明

### 下载与运行

从 [Releases](https://github.com/HinataYoki/Unity_HubRoute/releases/latest) 下载与系统架构匹配的 Windows 版本：

- `HubRoute-win-x64.exe`：适用于绝大多数 64 位 Windows 电脑。
- `HubRoute-win-arm64.exe`：适用于 Windows on Arm 设备。

每个版本都只有一个 EXE，下载后放到任意目录即可运行，不需要安装器，也不需要预装 .NET。

### Unity Hub 4.x 安装

HubRoute 当前打开 Unity 官方 **4.0.2** MSIX。安装后，后续版本由 Windows App Installer 托管更新。

Unity Hub 4.x 使用 MSIX 安装包，系统需要具备 Microsoft Store 的“应用安装程序 / App Installer”。大多数 Windows 10 21H1 及以上系统已经内置；如缺失，可先从 Microsoft Store 安装 App Installer，再重新点击 HubRoute 中的“浏览器下载”。

### 系统提示与运行库

- Windows SmartScreen 可能显示“未知发布者”。请只从本仓库 Releases 下载，并核对文件来源。
- 少数精简系统可能提示缺少 `VCRUNTIME140.dll`。安装 Microsoft Visual C++ 2015–2022 Redistributable 后即可运行。

## 代理是如何生效的

Unity 下载编辑器和包时会经过多层进程。HubRoute 会把选定的代理设置传递给 Unity Hub，之后的子进程通常会继续继承：

~~~text
HubRoute → Unity Hub → Unity Editor → Unity Package Manager → Git (HTTPS)
~~~

- **自动检测**会优先使用系统代理；系统没有显式代理时，会尝试常见本地 HTTP 代理端口。
- **手动代理**适合自定义端口、局域网代理或需要认证的企业代理。
- **直连**不会使用代理，并会清除从父进程继承的相关代理设置。
- 已经运行的 Unity Editor 不会继承新的代理。请保存并关闭项目，再从重新启动后的 Hub 打开 Editor。

## 常见问题

### HubRoute 是代理软件吗？

不是。HubRoute 不提供代理节点、订阅或网络隧道，只负责把已有代理应用到 Unity Hub 及其后续子进程。你仍然需要 Clash、Mihomo、V2Ray 或可用的企业代理。

### 为什么启动 HubRoute 时会关闭 Unity Hub？

为了让新启动的 Unity Hub 获得当前选择的代理设置，HubRoute 会关闭旧的 Hub 进程。Unity Editor 不受影响；如果检测到 Editor 正在运行，HubRoute 会先提醒你。

### 为什么 Editor 没有走代理？

请确认 Editor 是在 HubRoute 启动 Unity Hub 之后，再由该 Hub 打开的。直接通过快捷方式、Unity Version Control 或之前已经运行的 Hub 打开的 Editor 不会自动继承设置。

### 端口测试正常，为什么仍无法登录或下载？

端口测试只表示代理端口可以连接，不代表 Unity 登录、许可证或下载接口都能正常访问。实际效果取决于代理节点、规则、DNS 和当前网络环境。

### “请求被分流到中国镜像”是什么意思？

Unity Hub 请求的是 `download.unity3d.com`，但 Akamai 会根据连接出口和代理规则返回 `download.unitychina.cn`；中国大陆和港澳出口都可能触发该分流。Hub 4.x 不会跟随这个镜像重定向，随后可能表现为 `Validation Failed`、`404` 或 TLS 连接中断。

HubRoute 会在“测试连接”和启动 Hub 前检查这一跳。看到该提示时，请确认下载域名没有命中 `DIRECT` 规则，并尝试把节点固定到美国、日本或新加坡等地后重新检测。

### 预检通过后，Hub 下载仍会失败吗？

会。预检只验证当前时刻、当前代理链路上的 Unity 官方安装包响应头，不能覆盖完整下载期间的网络波动、节点切换、登录或许可证请求，也不能替代 Hub 对下载文件的完整性校验。出现 `Validation Failed` 时，仍应检查下载源、节点稳定性和代理规则。

预检未通过不会强制阻止启动。HubRoute 会显示原因和处理建议，你可以取消启动，也可以确认后继续启动 Hub。

### 自动检测没有找到代理怎么办？

HubRoute 暂不解析 PAC / WPAD 自动配置脚本。请切换到“手动代理”，填写完整的 HTTP 代理地址，例如：

~~~text
http://127.0.0.1:7890
~~~

代理地址支持经过百分号编码的用户名和密码。界面与运行记录不会显示这些凭据。

### macOS 和 Linux 可以使用吗？

可以下载对应的实验版本，但目前重点验证平台是 Windows。若遇到启动或界面问题，欢迎提交 Issue。

## 隐私与安全

- HubRoute 不包含遥测、账户系统或远程配置。
- 不修改 Windows 注册表中的系统代理设置，也不修改 macOS / Linux 的系统代理。
- 代理设置仅存在于 Unity Hub 子进程树中。
- 代理凭据只用于当前启动，不写入磁盘或运行记录。
- 下载入口只打开 Unity 官方 HTTPS 下载页。

遇到安全问题时，请按 [SECURITY.md](SECURITY.md) 私下报告，不要创建公开 Issue。

## 参与与反馈

发现 Bug、兼容性问题或有功能建议，欢迎提交 Issue。开发与提交说明见 [CONTRIBUTING.md](CONTRIBUTING.md)。

## 许可证与声明

HubRoute 使用 [MIT License](LICENSE)。

Unity、Unity Hub 及相关商标归 Unity Technologies 或其关联公司所有。HubRoute 是独立的社区项目，与 Unity Technologies 没有隶属、授权、赞助或认可关系。HubRoute 不分发 Unity Hub 二进制文件，只打开 Unity 官方下载页。
