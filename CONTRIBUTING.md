# 开发与贡献说明

## 项目结构

| 目录或文件 | 用途 |
| --- | --- |
| [src](src/) | 画笔应用、WPF 界面资源和 Windows 应用清单 |
| [tests](tests/) | 每个 `*Test.cs` 文件都是一个独立的测试程序 |
| [tools/MakeIcon.cs](tools/MakeIcon.cs) | 用 System.Drawing 生成多尺寸图标 |
| [docs](docs/) | 中文使用说明和可离线打开的 HTML 练习页 |
| [build.ps1](build.ps1) | 编译应用、嵌入资源、生成图标及运行测试 |
| [LICENSE](LICENSE) | MIT 许可全文，构建时随应用一并复制 |

应用入口和模式切换在 [App.cs](src/App.cs)。[DailyMode.cs](src/DailyMode.cs) 识别日常画笔手势。[Standby.cs](src/Standby.cs) 处理等候与唤醒，[LaunchSettings.cs](src/LaunchSettings.cs) 管理当前用户的启动快捷方式。[ReadyPen.cs](src/ReadyPen.cs) 和 [DualPointer.cs](src/DualPointer.cs) 分别处理鼠标事件与虚拟笔尖。[ShapeGesture.cs](src/ShapeGesture.cs)、[TextInput.cs](src/TextInput.cs) 和 [Pinning.cs](src/Pinning.cs) 负责图形、文字和固定标注。

## macOS 构建

[macos](macos/) 使用 Swift 与 AppKit。运行 `bash macos/build.sh --test` 构建 arm64 和 x86_64 通用应用，验证签名并运行合成事件自测。构建产物在 `macos/build/`。自测不请求辅助功能权限，不代表实体鼠标与 Skydive 已联调。发布前请同步修改 Info.plist 的版本号及 README 链接。

## Windows 本地构建

使用 Windows x64、.NET Framework 4.8 和 PowerShell。构建脚本以 C# 5 语法编译，XAML 以具名资源嵌入应用。新增源码时，请同步更新构建脚本中的源文件或资源列表。

```powershell
.\build.ps1 -OutputFolder .\bin\local
.\build.ps1 -SmokeTests
```

`-OutputFolder` 选择应用、文档和许可证的输出目录，默认使用仓库下的 `bin\`。中间文件保存在 `obj\`，测试程序和测试生成的渲染图位于 `obj\tests\`。如果要重新构建正在运行的程序，先从托盘菜单退出该副本，或选择其他输出目录。

## 发布 Windows 更新

使用正式版本号 `vX.Y.Z`，确保应用的程序集版本为 `X.Y.Z.0`。从干净源码构建，将 `bin/` 中的四个文件直接放在 ZIP 根目录，使用 UTF-8 文件名，将 `HereInk-X.Y.Z-win-x64.zip` 作为 GitHub 正式发布的附件。同步修改 README 的下载链接和更新说明。

[UpdateFeed.cs](src/UpdateFeed.cs) 固定读取本项目的 GitHub 正式发布信息。[UpdateInstaller.cs](src/UpdateInstaller.cs) 只替换已知文件。维护分支或派生项目时，请先按需修改发布源及项目标识。发布后可运行 `.\obj\tests\UpdateFeedTest.exe --live` 检查实际下载及摘要，不会启动安装。常规测试不访问更新服务。

## 验证改动

[ButtonMapTest.cs](tests/ButtonMapTest.cs) 在应用内模拟鼠标消息，覆盖日常画笔、双光标、工具栏文字输入和单次画布。默认和互换两种布局都要验证清空后续画、取消草稿以及退出。该测试需要交互桌面，不会注册全局鼠标钩子。

快速检查可运行 `.\build.ps1 -SmokeTests`。它会编译所有测试，再执行以下 14 组。

| 覆盖范围 | 测试程序 |
| --- | --- |
| 笔迹、文字和图形渲染 | InkTest、LabelTest、FigureTest |
| 圆盘布局、滑选与放置 | RadialTest、SweepTest |
| 配置读写、按键校验与临时目录中的启动快捷方式 | OptionsTest、LaunchSettingsTest |
| 双光标事件处理 | DualPointerTest |
| 版本信息、下载校验、安装回滚与更新对话框 | UpdateFeedTest、UpdateInstallerTest、UpdateUiTest |
| 合成音量、进程归属与会话判定 | ReplyGateTest、VoicePathTest、CaptureTest |

要检查桌面交互，可在空闲的 Windows 桌面运行 `.\build.ps1 -Tests`。完整测试会创建置顶窗口，可能改变焦点，临时注册快捷键或鼠标钩子，读取音频会话并检查测试窗口的局部画面。部分检查依赖系统缩放、音频设备和窗口是否被遮挡。

新增测试时，沿用 `HereInk` 命名空间和独立的 `Main` 入口，并将测试名称加入构建脚本的 `$all`。只有无需可见窗口、真实输入注册和音频设备的测试才适合加入 `$smoke`。

## 反馈问题

请说明 Windows 版本、显示缩放比例、使用的画笔模式、复现步骤和预期效果。可以用 [练习页](docs/练习一下.html) 复现问题，避免截图带入工作文档、通话内容或通知。贴出日志前，请移除用户名、本机路径、进程号、个人按键配置和任何敏感内容。
