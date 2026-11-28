# Contributing to HubRoute

感谢参与 HubRoute。项目优先接受能够提高代理兼容性、跨平台可靠性、安全性和可验证性的改动。

## 开发环境

- .NET 10 SDK
- Windows、macOS 或 Linux
- 可选：Unity Hub，用于端到端启动验证
- 严格 NativeAOT 所需的本机 C/C++ 工具链；Windows 还必须安装 LLVM，并把 `llvm-ar`、`lld-link` 所在目录加入 `PATH`

~~~powershell
dotnet restore HubRoute.slnx
dotnet test HubRoute.slnx
dotnet run --project src/HubRoute/HubRoute.csproj
~~~

## 提交要求

1. 修改范围与问题直接相关，不顺手重构无关模块。
2. 不提交 bin、obj、安装包、代理配置、日志或凭据。
3. 新增平台分支时，提供不依赖当前主机的参数化测试。
4. 涉及网络或进程启动时，不修改系统全局代理，不记录代理凭据。
5. 公开和私有方法使用简短 XML 注释说明职责与约束。
6. 提交前运行测试、Release 构建和本机 RID 的严格 NativeAOT 发布，确保 0 警告。

~~~powershell
dotnet test HubRoute.slnx
dotnet build HubRoute.slnx -c Release
dotnet publish src/HubRoute/HubRoute.csproj -c Release -r win-x64 --warnaserror -o artifacts/HubRoute-win-x64-aot
~~~

Windows 和 Linux 的严格 NativeAOT 发布目录必须只包含一个主可执行文件。macOS 的 `.app` 会随主可执行文件一同携带 Avalonia 12.2 官方 `libAvaloniaNative.dylib`；除此之外不允许附带原生 DLL、PDB/DBG 或 dSYM。不得通过关闭 AOT/裁剪分析器、添加 `NoWarn`、改用运行时解压或忽略警告来通过发布。

修改 macOS 打包或签名流程时，至少运行：

~~~bash
bash eng/macos/package.sh artifacts/HubRoute-osx-arm64 artifacts/release osx-arm64 0.0.0
~~~

没有 Apple Developer ID 与公证凭据时只能验证未签名 ZIP 的结构；正式签名和 Gatekeeper 验收必须在配置了相应 Secrets 的 macOS runner 上完成。

## 拉取请求

拉取请求请说明：

- 解决的问题与用户场景
- 受影响的平台和架构
- 验证命令及结果
- 无法在本机验证的环境
- UI 变化截图（如适用）

安全漏洞不要提交公开 Issue，请遵循 [SECURITY.md](SECURITY.md)。
