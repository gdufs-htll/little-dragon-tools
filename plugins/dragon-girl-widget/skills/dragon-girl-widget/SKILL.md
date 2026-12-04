---
name: dragon-girl-widget
description: 在本机 Windows 启动、关闭或查询小笨龙挂件。适用于用户提到小笨龙的运行状态、启动或退出时。
---

# 小笨龙挂件

把本技能目录下的 `scripts/widget.ps1` 解析为绝对路径并用引号包裹，从 Windows PowerShell 调用。

- 用户要求启动时传入 `-Action Start`。
- 用户要求退出时传入 `-Action Stop`。
- 用户要求查询时传入 `-Action Status`。只提到挂件时查询状态。

根据脚本返回的 `running` 或 `stopped` 回答。挂件跟随 ChatGPT 桌面应用。人物旁的三横菜单可调节大小、问候、音效及气泡来源。菜单上方的笔记本按钮提供本地笔记搜索、学习进度、待复习和学习计划。

桌宠和学习与工作笔记技能共享当前用户主目录下的 `DragonNotes`。若设置了 `DRAGON_NOTES_ROOT`，使用该目录。笔记为本机 Markdown 文件。
