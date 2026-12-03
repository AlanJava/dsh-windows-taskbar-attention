# DSH 任务栏与托盘提醒（Windows 桌面版）

DSH 在后台时，需要人工授权、审批计划、回答问题或顶层任务结束，会让 **DSH 任务栏按钮闪烁**。右下角独立的 **「DSH 提醒」托盘图标**会大面积明暗交替，红点始终可见，直到切回 DSH。

新提醒会在右下角自动显示 **约 4 秒**的灰黑底白字摘要卡，不用悬浮。默认尺寸为 252 × 54（100% 缩放），随显示器缩放。卡片内只显示类别，例如「收到审批请求、收到提问、任务已结束」，不显示会话名、消息内容或数量。卡片显示期间来新提醒时，类别合并去重，并从最新提醒重新计时。卡片到期只会收起卡片；悬浮在独立图标上，仍可以查看离开 DSH 后收到的类别。切回 DSH 后，闪烁、红点、卡片和悬浮摘要一并清除。摘要不是待办清单：从其他设备回答过的请求仍会保留到切回本机 DSH 为止。

卡片不抢焦点、不拦截鼠标、不发声，不进入 Windows 通知中心；此插件也不修改 DSH 官方托盘图标。

左键单击独立的「DSH 提醒」图标，可回到现有 DSH Desktop 窗口，即使它已最小化或关闭到托盘。右键和悬浮不会打开窗口。完全退出 DSH 后，提醒图标随之移除，不会作为常驻启动器。

## 安装与回退

1. 升级或回退前先停用 `dsh-windows-taskbar-attention`，释放正在运行的原生助手。然后在 DSH 的 **Desktop** 配置安装本地 `dsh-windows-taskbar-attention-1.4.1.tgz`，或使用 `plugin_manager` 的 `install_bundle` 并传入安装包的绝对路径。安装包包含已编译的助手，不需要 npm 安装脚本或下载依赖。
2. 最小化 DSH 或切到其他程序，等待任务结束或触发一个需要人工回答的请求。确认卡片自动出现约 4 秒，当前程序不失焦；卡片消失后，托盘图标仍带红点持续闪烁。左键单击托盘图标，确认回到 DSH 后红点和闪烁清除。即使图标在 `^` 折叠区域，卡片也会显示；可将图标设为常显以随时看到闪烁。
3. 设 `trayBlink: false` 可保留静态红点和自动摘要卡；关闭 `trayBadge` 会一并移除独立图标和卡片。要退回上一版，可重新安装保留的 `1.4.0` 本地包。

## 配置

在同一插件条目覆盖 Host 配置。随包提供的 `desktopExePath` 是当前这台机器的路径；在其他机器请改为实际安装路径。

| 配置键 | 默认值 | 用途 |
| --- | --- | --- |
| `enabled` | `true` | 总开关 |
| `taskbarFlash` | `true` | 闪烁 DSH 任务栏按钮 |
| `trayBadge` | `true` | 启用独立托盘图标、点击、红点、悬浮摘要和 4 秒摘要卡 |
| `trayBlink` | `true` | 独立托盘图标持续闪烁至切回 DSH；不影响任务栏闪烁、红点或摘要卡 |
| `confirmation` | `true` | 工具授权、计划审批 |
| `question` | `true` | 普通问题 |
| `taskEnd` | `true` | 顶层回合正常完成、出错或达到 token 上限 |
| `interactionDelayMs` | `1200` | 请求至少挂起这么久才提示；有效范围 0–60000 毫秒 |
| `desktopExePath` | `D:/alan_software/dsh/DeepSeek Harness.exe` | 本机 DSH Desktop 程序的完整路径 |

自动快速处理的请求、回答动作本身、手动取消、阻塞、中断、分叉和子智能体自己的回合结束不触发提醒。

## 排查

- 最小化与关闭到托盘不同。只要 DSH Desktop 进程仍在当前 Windows 会话中，托盘红点不要求可见窗口；任务栏闪烁则需要可用的 DSH 任务栏按钮，并受 Windows 任务栏设置影响。纯浏览器使用不受支持。
- 若图标没出现，先检查 `^` 折叠区域，确认没有停用插件，并确认 `desktopExePath`。托盘注册和任务栏识别的问题分别记录在 Host 日志，不会回退到系统通知。
- 可以在**实际 Windows 桌面的 PowerShell** 中执行以下只读的任务栏窗口检查，不会触发闪烁，也不会创建托盘图标：

  ```powershell
  & .\TaskbarAttention.exe 'D:\alan_software\dsh\DeepSeek Harness.exe' --probe
  ```

  `available` 表示找到后台窗口，`foreground` 表示窗口在前台，`no-target` 表示没有符合条件的窗口，`ambiguous` 表示候选窗口不唯一，`no-foreground` 表示暂时不能可靠读取前台窗口。

## 从源码构建

在 Windows 10/11 和 Node.js 24 下运行 `npm run build`、`node --test --test-isolation=none`、`npm pack --ignore-scripts`。原生助手使用 Windows 的 .NET Framework C# 编译器构建。
