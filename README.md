# 小笨龙工具箱

两个可以一起使用的工具。**小笨龙挂件**是 Windows 桌宠，带任务气泡、用量账本与笔记面板。**学习与工作笔记**是 Codex 插件，可以把一节课、一段代码或一次项目改动整理成本机 Markdown 笔记。

## Windows 快速开始

1. 下载 [Windows x64 安装包 v2.4.0](https://raw.githubusercontent.com/gdufs-htll/little-dragon-tools/windows/little-dragon-tools-windows-x64-v2.4.0.zip)，完整解压到想长期保留的文件夹。
2. 打开 ChatGPT 桌面应用，再双击 `Start-Widget.cmd`。人物旁的三横图标打开设置，上方的笔记本图标打开笔记面板。
3. 想在对话里直接说「记这课」或「把刚才的改动记成工作笔记」，在解压目录运行下面的命令。需要 PATH 上的 Codex CLI。笔记查找和回读脚本使用 Python 3.10 或更新版本。

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\Install-Plugins.ps1
   ```

挂件使用 Windows x64 和 .NET Framework 4.8。预编译包可以直接运行。安装完成后，开一个新的 Codex 对话，可以说「启动小笨龙挂件」「这节课学完了，记这课」「考我上一课」或「把这次改动记成工作笔记」。保存到本机的权限由当前会话决定。

桌宠可以跟随 ChatGPT 桌面窗口显示 Work 和 Codex 状态。本仓库的对话技能通过上述 Codex 命令安装。气泡一直不更新时，可以在挂件菜单里检查「气泡来源」是否与当前模式一致。

## 笔记存在哪里

默认是当前用户主目录下的 `DragonNotes`。学习笔记放在 `学习笔记` 子目录，项目记录放在 `Codex工作笔记` 子目录。挂件启动时会创建这两个目录。搜索、进度和复习清单都读取这里的 Markdown。学习计划和挂件设置保存在 `%LOCALAPPDATA%\LittleDragonTools\Widget`。

想换目录，可以将用户环境变量 `DRAGON_NOTES_ROOT` 设置为一个绝对路径，然后重新打开桌宠和 Codex 或终端。学习和工作两个子目录的名字保持如上。桌宠的「标为已掌握」会更新原笔记复习记录里的状态，可撤销最近一次标记。

挂件通过 Windows 窗口可访问性接口读取当前 ChatGPT 窗口的状态，通过本机 Codex 数据读取用量和任务记录。这些文件、笔记和计划由本机保存。

## 从源码构建

开发机需准备 .NET SDK 和 .NET Framework 4.8 Developer Pack。在 Windows PowerShell 中运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\Build.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\Package.ps1
```

`Build.ps1` 编译挂件并验证嵌入的立绘，输出到 `plugins/dragon-girl-widget/bin/`。`Package.ps1` 生成 Windows 压缩包和 SHA-256 校验文件。构建后，可以在源码目录直接运行 `Install-Plugins.ps1` 安装这两个插件。

- `src/DragonGirlWidget` 是挂件的 C# / WPF 源码。
- `plugins/dragon-girl-widget` 是挂件插件入口和立绘。
- `plugins/study-notes` 是笔记技能、Markdown 约定和 Python 辅助脚本。

使用 [MIT 许可证](LICENSE)。
