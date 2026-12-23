# Thing4

Windows x64 单机版 GTD 应用。双击 `bin\Thing4\Thing4.exe`，请保留同目录的依赖文件。当前发布目录包含 .NET 运行时，仍需 Windows App Runtime 2.7.2 x64。

## 使用

- Ctrl + N 聚焦录入框，Enter 添加，Esc 清空当前输入。在日志或废纸篓按 Ctrl + N 会返回收件箱。
- 点击「今天」快速安排，点击标题或「编辑」设置备注、计划日期和截止日期。直接在「即将到来」添加会默认安排在明天。
- 「随时」包含已整理且可以开始的任务。「有朝一日」用于搁置任务，截止日仍生效。编辑时改回收件箱会清除两个日期，改到有朝一日会清除计划日期。
- 勾选任务后可在日志取消勾选。删除后可到废纸篓恢复。Ctrl + F 搜索当前列表的标题与备注。
- 数据保存在 `%LOCALAPPDATA%\Thing4\tasks.db`。退出应用后可复制此文件备份。测试时可设置环境变量 THING4_DATA_DIR 来替换本地数据根目录。

## 开发

本机验证环境为 Windows 11 x64 10.0.26300、.NET SDK 10.0.405、Windows App SDK 2.7.2、Microsoft.Data.Sqlite 10.0.16。项目声明的最低系统版本为 10.0.19041，未在该版本实测。

从项目根目录运行以下 PowerShell 命令，各行可独立使用。重新发布前关闭发布版窗口。

```powershell
dotnet build Thing4.csproj
dotnet run --project Thing4.csproj
dotnet run --project Tests/Tests.csproj
dotnet publish Thing4.csproj -c Release --self-contained true -o bin\Thing4
Start-Process .\bin\Thing4\Thing4.exe
```

Tests 是使用临时 SQLite 数据库的控制台测试，断言失败时以非零状态退出。当前版本不含项目、领域、重复任务、提醒和同步。
