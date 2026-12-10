# MemoVault 便签（Windows 客户端）

把 MemoVault 里的备忘录变成桌面上的一组半透明小卡片：每张对应一条备忘录，各自可拖动、
记住位置，按设定间隔自动同步。只读，凭**账号 API 密钥**访问，不需要在客户端里存密码。

## 环境要求

- Windows 10 / 11
- [.NET 8 桌面运行时](https://dotnet.microsoft.com/download/dotnet/8.0)（Desktop Runtime，不是 ASP.NET）
  - 想完全免安装依赖，用下面的 self-contained 发布方式

## 构建

```powershell
# 开发运行
dotnet run

# 发布（体积小，依赖系统已装的 .NET 8 桌面运行时）
dotnet publish -c Release -r win-x64 --self-contained false -o dist

# 发布（单文件、免安装运行时，约 150 MB）
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o dist-standalone
```

产物在 `dist\`，双击 `MemoVaultNote.exe` 即可。

## 首次使用

1. 打开网页端 MemoVault → 侧栏 **API 密钥** → 生成，复制 `mv_` 开头的那串（只显示一次）
2. 右键卡片或用右上角齿轮打开设置：
   - **服务器地址**：`https://vault-indol-xi.vercel.app`（自己部署的填自己的，不要带 `/api`）
   - **API 密钥**：粘贴上一步的密钥
   - **刷新间隔**：多少分钟拉一次，1–1440
   - **同时显示**：显示几张便签，1–10（按置顶与更新时间取前几条）
3. 点「测试连接」确认能读到条数，再保存

## 功能

- 无边框半透明卡片，圆角、阴影，可拖动到任意位置（**按备忘录 id 分别记住位置**）
- **可缩放**：拖任意边缘或右下角调整大小，尺寸按备忘录记住；不拖则高度随内容自适应
- **只在系统托盘出现，不占任务栏**：双击托盘图标 = 显示全部便签，右键托盘 = 显示全部 / 设置 / 退出
- **每张便签可换颜色**：右键 → 颜色，7 种色调或「跟随备忘录标签」；只改本地外观，不写回服务器
- **多条同时显示**：每条备忘录一个独立小窗，各自拖动、各自记住位置；条数在设置里调（1–10）
- **实时同步**：服务器支持 WebSocket 时改动秒级到达；连不上就自动退回轮询，
  每张卡片右下角的圆点用颜色表示当前是「实时」还是「轮询」
- 窗口置顶（默认开，右键菜单可切）
- 右上角：立即刷新 / 设置 / 关闭全部
- 底部：颜色标签、该条备忘录的最后更新时间
- 右键菜单：颜色 / 隐藏这张 / 显示全部 / 刷新 / 设置 / 置顶 / 退出
- 开机自启（写 `HKCU\...\Run`，不需要管理员）
- 卡片不透明度 50%–100%（只影响背景，文字始终不透明）

## 配置与安全

- 配置存放在 `%APPDATA%\MemoVaultNote\config.json`
- API 密钥用 **Windows DPAPI**（当前用户）加密后保存，明文只在内存里；
  文件拷到别的机器 / 别的用户下解不开
- 密钥是**只读**的：客户端不会写备忘录，也拿不到 2FA 数据
- 撤销或轮换密钥后，客户端会在下一次刷新时提示「API 密钥无效或已被撤销」

## 实现说明

- .NET 8 + WPF，无第三方 UI 库；托盘用 WinForms 的 `NotifyIcon`（WPF 自带没有），
  唯一 NuGet 依赖是 `System.Security.Cryptography.ProtectedData`
- **托盘**：窗口 `ShowInTaskbar = false`，全部隐藏后仍可从托盘找回；退出走托盘菜单或卡片上的 ✕
- **颜色**：调色板在 `NotePalette`，取色后与深色底按比例混合，颜色按备忘录 id 存在本地配置里
- **缩放**：8 个透明 `Thumb` 贴在边缘/角落接管拖拽；第一次拖动时把 `SizeToContent` 切成
  `Manual`（否则高度会被内容顶回去），尺寸按备忘录 id 存在配置里，重开还原
- **窗口管理**：`NoteManager` 负责「拉数据 → 按 id 对齐窗口」，`NoteWindow` 只画一张卡片；
  备忘录被删或掉出前 N 条时窗口自动关闭，新出现的自动补位（从右上角往下排）
- **实时优先**：启动就连 `ws(s)://<服务器>/api/ws`（`Authorization: Bearer <key>`），
  收到 `memos.changed` 就重新拉一次列表；断线按 1s→2s→5s→10s→30s 退避重连
- **轮询兜底**：`DispatcherTimer` 始终按设定间隔跑，WS 不可用（例如 Vercel 部署）时
  完全靠它，间隔改完立即生效，不用重启
- HTTP 只调 `GET /api/memos?limit=100`，带 `Authorization: Bearer <key>`
- 断网 / 服务端报错时保留上一次内容，只在卡片底部显示一行错误，不会清空
