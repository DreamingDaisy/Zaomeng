# 造梦行囊

《造梦西游4》的日常与物资工具。启动程序为 `造梦行囊.exe`，用户配置保存在程序目录的 `UserData` 文件夹。

## v0.76.2

执行方案的「全选」和「取消全选」只改变当前可见且能手动勾选的任务。搜索、分类和只看已勾选会影响范围。该操作不会提交游戏请求。

- 桌面界面位于 src/DreamAssistant.Desktop，方案操作见 PlannerWorkspace.cs。
- 执行队列与结果汇总位于 src/DreamAssistant.Core，离线回归检查位于 checks。
- Python 后端位于 backend，测试位于 backend/tests。
- 构建步骤见上级目录的 GitHub发布/发布说明.md。使用 Windows、.NET 10 SDK 和 Python 3.13。完整工作区的 local-feed 可供离线还原，纯源码包请使用 NuGet。
