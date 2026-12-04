# DSH 任务栏与托盘提醒（Windows 桌面版）

DSH Desktop 在后台时，需要人工授权、审批计划、回答问题或顶层任务结束，会让 DSH 任务栏按钮闪烁。独立的「DSH 提醒」托盘图标带红点持续闪烁，直到切回 DSH；左键单击可返回现有的 DSH 窗口。

新提醒会自动在右下角显示约 **4 秒**的灰黑色摘要卡，只显示「收到审批请求」「收到提问」「任务已结束」等类别，不显示会话名、聊天内容或数量。多条提醒在显示期间合并去重并重新计时，卡片消失后仍可悬停托盘图标查看类别。卡片不抢焦点、不拦鼠标、不发声，也不进入 Windows 通知中心；插件不更改 DSH 官方托盘图标。

## 安装

1. 使用 **Windows 版 DSH Desktop**，不支持仅用浏览器访问远端 DSH。下载 [GitHub Releases](https://github.com/AlanJava/dsh-windows-taskbar-attention/releases) 中的 `dsh-windows-taskbar-attention-1.4.1.tgz` 附件（不是 GitHub 自动生成的 Source code 压缩包）。安装包含已编译的 `TaskbarAttention.exe`，无需在安装时编译。
2. 在 DSH 的 Desktop profile 安装本地 `.tgz`；也可以让 `plugin_manager` 执行 `install_bundle`，`target` 填安装包的绝对路径。升级或回退前先停用此插件，以免原生助手锁住旧版文件。
3. **配置本机 `desktopExePath`。** 1.4.1 随包设置的是作者电脑的路径，通常不适用于其他电脑。下方给出持久化覆盖方式。
4. 发起一个回合，完成前切到其他应用：应该看到摘要卡、托盘红点和闪烁。卡片约 4 秒后收起；单击托盘图标返回 DSH，红点和闪烁应清除。图标不在任务栏右下角时，先检查 `^` 折叠区。

## 配置本机路径

在 Windows 任务管理器里对 **DeepSeek Harness** 选择「打开文件所在的位置」，找到实际的 `DeepSeek Harness.exe`。备份你当前 Desktop profile 的 `cordis.patch.yml`，在用户配置中加入下列覆盖行；如果已有相同 `id`，就编辑那一行，不要重复插入，也不要修改安装目录 `node_modules` 下的随包配置。`C:/Path/To/...` 只是示例，必须替换为实际完整路径。若 DSH 已打开，保存后重启 Desktop 并验证。

```yaml
- id: dsh-windows-taskbar-attention
  name: dsh-windows-taskbar-attention
  config:
    enabled: true
    taskbarFlash: true
    trayBadge: true
    trayBlink: true
    confirmation: true
    question: true
    taskEnd: true
    interactionDelayMs: 1200
    desktopExePath: 'C:/Path/To/DeepSeek Harness.exe'
```

此覆盖按条目 ID 匹配，`config` 整体替换，不是逐键合并。用户配置所在目录可以在对应 DSH 会话的 Shell 中查看 `$DSH_PROFILE_DIR`（Bash）或 `$env:DSH_PROFILE_DIR`（PowerShell）。

| 键 | 用途 |
| --- | --- |
| `enabled` | 总开关 |
| `taskbarFlash` | 闪烁 DSH 的 Windows 任务栏按钮 |
| `trayBadge` | 独立托盘图标、点击唤起、悬浮摘要与自动摘要卡 |
| `trayBlink` | 持续闪烁；设为 `false` 时仍有静态红点和摘要卡 |
| `confirmation`、`question`、`taskEnd` | 分别启用授权/计划审批、提问、顶层任务结束提醒 |
| `interactionDelayMs` | 交互请求至少等待多久才提醒；默认 1200 ms，范围 0–60000 ms |
| `desktopExePath` | 当前电脑上的 DSH Desktop 可执行文件绝对路径 |

## 排查与构建

- 托盘提醒可以在最小化或隐藏到托盘后工作。任务栏按钮闪烁要求 DSH 有可用的任务栏按钮；退出 DSH 后插件不会作为常驻启动器。
- 自动快速处理的请求、手动取消和子智能体自己的回合结束不触发提醒。摘要只记录离开 DSH 后收到的类别，不等同于待办清单。
- 如果没有提醒，确认插件已启用、配置指向实际的 EXE、DSH 确实处于后台。也可以在实际 Windows 桌面的 PowerShell 中运行 `& .\TaskbarAttention.exe 'C:\Path\To\DeepSeek Harness.exe' --probe`；该命令只诊断任务栏目标，不会发出提醒。
- 从源码构建：在 Windows 上使用 Node.js 24 和 .NET Framework C# 编译器，依次运行 `npm run build`、`node --test --test-isolation=none`、`npm pack --ignore-scripts`。
