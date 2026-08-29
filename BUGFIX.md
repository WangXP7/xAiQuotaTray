# GLM-5.3 Token Monitor — Bug 修复报告

> 本文档记录对 StepFun 3.7 Flash 模型所写托盘监控程序（`glm53_monitor.py`）的全面复查结论。
> 修复原则：**只修 Bug，不增加新功能，不做需求变更**。
> 行号以修复前版本（git 历史中的原始版本）为准。

---

## BUG-1（严重）今日余额永远为空 —— 数据源选错

- **位置**：`QuotaFetcher.fetch_balance()`（原 L192–216）、常量 `BILLING_BALANCE_PATH`（原 L87）
- **现象**：弹窗"今日余额"长期显示"暂未获取到配额数据"，或显示配置文件里的假默认值（如 50%）
- **原因**：ZCode 桌面客户端于 2026-08 末对 `billing/balance` 接口启用了请求签名校验（X-Client-\* 系列请求头）。第三方携带 Bearer Key 直连该接口，服务端返回 `{'code': 0, 'data': {'plans': [], 'balances': []}}`——请求"成功"但数据为空，代码无从分辨。
- **修复**：改为解析 ZCode 客户端自身日志（`~/.zcode/v2/logs/YYYY-MM-DD.log`，或脚本位于 `.zcode` 目录内时自动推导的对应 `v2/logs`）。客户端每 1~2 分钟自行拉取一次余额并写入日志（`billing/balance 请求完成 {...}`），取时间戳最新的一条，与客户端界面显示完全同步；原直连接口保留为兜底。日志跨天场景同时扫描当天与昨天两份日志。
- **验证**：本机实测解析出 `GLM-5.3-Flash: 225,810,206 / 300,000,000 = 75.3%`。

## BUG-2（严重）窗口高度 1100px 超过 1080p 屏幕高度，底部内容被截断

- **位置**：`MonitorWindow._center_window()`（原 L521–526）
- **现象**：弹窗最底部"模型用量"区块（如 `stealth/ox-alpha` 行）显示不全
- **原因**：窗口高度硬编码 `h = 1100`，定位公式 `y = sh - h - 60`。在 1920×1080 屏幕上 `y = 1080 - 1100 - 60 = -80`，窗口顶部越出屏幕上方 80px，底部随之被任务栏裁掉。硬编码高度也未考虑 `resizable(False, False)` 下用户无法自行调整。
- **修复**：高度改为自适应屏幕：`h = min(1100, 屏幕高 - 100)`；定位改为 `y = max(0, min(sh - h - 60, (sh - h) // 3))`，任何分辨率下窗口完整落在屏幕内。

## BUG-3（严重）"连续使用天数"计算必然抛异常，显示错误的 1718 天

- **位置**：`UsageFetcher.fetch_usage_summary()`（原 L324–344）
- **现象**：用量统计卡片显示"连续使用天数 1718 天"（或 0 天），明显错误
- **原因**：三处叠加错误：
  1. `SELECT DISTINCT datetime(started_at/1000, 'unixepoch')` 返回的是 `YYYY-MM-DD HH:MM:SS` 完整时间戳字符串，`COUNT(DISTINCT ...)` 统计的是"不同秒数"而非"不同天数"；
  2. 后续 `datetime.strptime(day_str, "%Y-%m-%d")` 用纯日期格式解析带时分秒的字符串，必然抛 `ValueError: unconverted data remains`；
  3. 该异常被裸 `except Exception: pass` 吞掉，`distinct_days` 保留了第 1 步算出的"不同时间戳数"（1718）直接展示。
  另有一处隐患：`unixepoch` 默认按 UTC 取日，与本地日期比较存在时区偏移（东八区早于 08:00 的使用会被记到前一天）。
- **修复**：SQL 改为 `SELECT DISTINCT date(started_at/1000, 'unixepoch', 'localtime')`，直接得到本地日期；连续天数从今天向回逐天数，今天尚未使用时从昨天起算（保留连续性语义）。实测本机结果为 **5 天**，正确。

## BUG-4（严重）"每日 Token 趋势"展示硬编码假数据

- **位置**：`MonitorWindow._build_trend_section()`（原 L825–828）
- **现象**：趋势图数值恒为 `[39487000, 58175000, 11040000, 8630000, 0, 0, 1962149]`，与实际使用无关
- **原因**：开发期的占位数据（注释自述 "Placeholder daily trend data"）从未接入真实数据源。
- **修复**：新增 `UsageFetcher.fetch_daily_trend(7)`，从本地 SQLite 按本地日期聚合近 7 天 `SUM(computed_total_tokens)`，缺 day 补 0；柱状图改为按画布实际宽度均分槽位绘制（顺带修复原实现固定 `width=460` 背景与实际画布不符的问题）。实测输出真实分布：`08/23: 58.2M … 08/29: 78.5M`。

## BUG-5（严重）后台线程直接操作 Tkinter —— 跨线程 UI 调用

- **位置**：`GLM53Monitor.refresh_data()`（原 L1046–1052 调用 `self.window.refresh()`）、`toggle_popup()`（原 L976–990 直接调 `winfo_viewable()/hide()/show()`）、`MonitorWindow.show()/hide()` 被 pystray 回调线程与 `auto_refresh` 线程直接调用
- **现象**：偶发"左键点击没反应"、弹窗闪退、刷新时界面崩溃
- **原因**：Tkinter 非线程安全，所有控件操作必须在创建 `Tk()` 的线程内执行。原实现中 pystray 菜单回调线程、60 秒自动刷新线程直接调用 `destroy()/withdraw()/deiconify()/mainloop()`，属未定义行为；且 `show()` 每次在"当前线程"跑新的 `mainloop()`，多线程多 mainloop 相互干扰。
- **修复**：`MonitorWindow` 改为——窗口在自建线程中创建并运行 mainloop；对外仅暴露线程安全的命令接口（`request_hide()/request_destroy()`，入 `queue.Queue`），窗口线程内 `after(100)` 周期任务 `_pump()` 消费命令执行；可见性以布尔标志 `is_visible()` 暴露。`refresh_data()` 只更新数据与托盘图标，不再触碰窗口（弹窗每次打开时以最新数据重建，"打开前刷新"行为保持不变）。`on_exit` 同样通过命令队列销毁窗口。

## BUG-6（主要）打包成 exe 后"编辑配置"功能失效

- **位置**：`load_config()`（原 L119–122）与 `GLM53Monitor.on_edit_config()`（原 L1084–1088）
- **现象**：exe 模式下用户通过菜单打开并修改 `config.json`，重启后完全不生效
- **原因**：为单文件分发加入的内置默认配置逻辑写成了"frozen 模式无条件使用内置配置"，而 `on_edit_config` 仍打开 exe 旁边的 `config.json` 让用户编辑——编辑一个永远不会被读取的文件。
- **修复**：frozen 模式下若 exe 旁存在 `config.json` 则加载之，否则使用内置默认；`on_edit_config` 在文件不存在时先导出当前内置默认再打开，保证菜单功能闭环。

## BUG-7（主要）今日余额进度条长度与实际宽度不符

- **位置**：`MonitorWindow._quota_row()`（原 L674–678）
- **现象**："今日余额的百分比进度条长度不对"——进度条右侧留有一段无边界空白，条长与窗口宽度不匹配
- **原因**：绘制宽度硬编码 `w = 360`，而 canvas 实际 `fill=tk.X` 铺满约 468–488px；边框矩形也只画到 360px 处。
- **修复**：绑定 `<Configure>` 事件按 `canvas.winfo_width()` 实际宽度重绘填充与边框，宽度自适应窗口。

## BUG-8（主要）托盘图标百分比匹配不到真实模型名

- **位置**：`GLM53Monitor._icon_percentage()`（原 L943–958）、`_apply_api_data()` 回写逻辑
- **现象**：即使拿到了真实余额，角标仍显示 0%
- **原因**：服务端返回的模型名为 `GLM-5.3-Flash`（带后缀），代码用 `mid == "GLM-5.3"` 精确相等匹配字典 key，必然 miss，回落到配置文件中 `remaining_tokens=0` 的默认值。
- **修复**：改为 `name.startswith("GLM-5.3")` 前缀匹配（回写 `models` 同理）。实测角标百分比 75.3%，正确。

## BUG-9（次要）焦点轮询在窗口隐藏后永久空转

- **位置**：`MonitorWindow._check_focus()`（原 L536–545）
- **现象**：无直接视觉故障；隐藏后每 800ms 仍唤醒一次 Tk 事件循环，白耗资源
- **原因**：`winfo_viewable()` 为假（已隐藏）时走 `else` 分支无限重排 `after(800)`。
- **修复**：不可见时直接 `return` 停止轮询；重新打开弹窗时由启动流程重启轮询。

## BUG-10（次要）pystray `on_click`/`on_double_click` 赋值无效（死代码）及冗余导入/死函数

- **位置**：`run()` 中 `self.tray_icon.on_click = ...`（原 L1140–1148）；`import math`（L13）、`from tkinter import ttk`（L27）、`save_config()`（L165–172）、`calc_open_source_progress()`（L358–391）、`_toggle_popup_from_click()`（L968–970）
- **现象**：无直接故障，但属于无效代码
- **原因**：pystray 的 `Icon` 没有 `on_click`/`on_double_click` 回调属性（左键切换由 `MenuItem(..., default=True)` 机制承担），赋值只是挂了无用属性；`math`、`ttk` 从未使用；`save_config`/`calc_open_source_progress` 无任何调用点。
- **修复**：删除死代码与无效赋值，保留 `default=True` 菜单项机制（pystray 实现左键切换的正确方式）。

## 附带修正（非独立 Bug）

| 位置 | 问题 | 处理 |
| --- | --- | --- |
| `parse_balances()` | `b.get("capabilities", [""])[0]` 在 capabilities 字段存在但为 `null` 时抛 `TypeError` | 改为 `(b.get("capabilities") or [""])[0]`，并增加对 balance 条目的 `isinstance` 防御 |
| `create_percentage_icon()` | 文字垂直居中依赖 `-2` 像素魔法偏移，实际不居中 | 改用 `anchor="mm"` 真居中，字号随图标尺寸缩放 |
| `_build_trend_section()` | `__import__('datetime').timedelta` 绕路写法（顶部已 `from datetime import timedelta`） | 直接使用 `timedelta` |
| `on_exit()` | `import os`/`import sys` 函数内重复导入（顶部已有） | 直接使用顶部导入，`os._exit(0)` 收尾 |
| `fetch_usage_summary()`/`_build_usage_stats()`/`_build_model_consumption()` | 每次构建界面各建一个 `UsageFetcher` 并重复查询 SQLite（同一次打开查库 3 次） | 窗口构建时查询一次，结果共享给各区块 |
| `_build_quota_section()` 无数据分支 | 回退显示配置默认模型的"0% / 剩余 0"假行 | 改为明确的"暂未获取到配额数据"提示 |

## 已知但未改动的事项（避免需求变更）

- "峰值 Token 数"实为单次请求最大 token 数、"最长会话时长"实为单次请求最大耗时，文案语义与指标口径有出入；因涉及界面文案需求，未改动。
- `billing/current` 套餐接口现返回 401（同受签名策略影响），活动区自动回退显示余额汇总，属于既有兜底逻辑的正常工作。

## 修复验证结果（本机实测）

| 项目 | 修复前 | 修复后 |
| --- | --- | --- |
| 今日余额 | 空 / 假 50% | GLM-5.3-Flash 75.3%（与客户端同步） |
| 连续使用天数 | 1718 天（异常吞没产物） | 5 天 |
| 每日趋势 | 硬编码假数据 | SQLite 真实按日聚合 |
| 托盘角标 | 0%（模型名匹配失败） | 75.3% |
| 1080p 底部内容 | 被 taskbar 截断 | 窗口自适应屏幕，完整可见 |
| exe 右键退出 | 可能残留进程 | `os._exit(0)` 强制收尾 |
| 弹窗线程 | 跨线程操作 Tk，偶发无响应 | 命令队列 + 窗口自线程执行 |
