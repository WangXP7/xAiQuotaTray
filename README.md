# GLM-5.3 配额托盘角标

右下角托盘小工具：角标实时显示 **GLM-5.3 今日剩余配额百分比**，左键弹出详情面板（今日余额 / 活动 / 用量统计 / 每日趋势 / 模型用量）。

## 使用

直接双击 `dist\GLM-TrayBadge.exe` 即可（无需安装 Python）。

- **左键点击角标**：弹出 / 收起详情面板（Esc 或点击面板外也可关闭）
- **右键点击角标**：
  - 「立即刷新」
  - 「**随 Windows 启动**」（勾选后开机自动运行，取消勾选即关闭自启）
  - 「**固定显示额度窗口**」（勾选后面板常驻不自动关闭，重启程序也会自动弹出；也可点面板右上角的「固定 📌」按钮切换）
  - 「退出」
- 角标数字每 **60 秒**自动刷新；颜色规则：绿 ≥50% · 黄 20~50% · 红 <20%
- 鼠标悬停角标可看到剩余量明细，如 `GLM-5.3 剩余 97% · 96,926,533 / 100,000,000`

勾选项状态会保存（注册表 HKCU Run 键 + `%APPDATA%\GLM-TrayBadge\settings.json`）。

## 数据来源

| 数据 | 来源 |
| --- | --- |
| 今日余额（角标百分比） | 解析 ZCode 桌面客户端日志（`v2\logs\YYYY-MM-DD.log`）中客户端自己拉取的 `billing/balance` 响应——与客户端显示**完全同步**，无需网络请求和凭据 |
| 套餐 / 活动（到期时间等） | `https://zcode.z.ai/api/v1/zcode-plan/billing/current`（公开接口，无需凭据） |
| 用量统计 / 趋势 / 模型占比 | `C:\Users\<用户>\.zcode\cli\db\db.sqlite`（只读） |

> 背景：ZCode 客户端 2026-08 末对余额接口启用了请求签名校验（X-Client-* 系列头），第三方直接调用 `billing/balance` 会返回 HTTP 400。本程序因此改为解析客户端自己写入日志的余额数据（客户端运行时每 1~2 分钟刷新），面板会标注数据对应的客户端刷新时间；客户端长时间未运行时数字为最后快照。

## 开机自启

最简单：右键托盘角标 → 勾选「随 Windows 启动」。

手动方式（等效）：`Win + R` 输入 `shell:startup` 回车，把 `GLM-TrayBadge.exe` 的**快捷方式**放进去。

## 重新打包（改代码后）

双击 `打包.bat`，或在项目目录执行：

```
pip install pillow pyinstaller
pyinstaller --onefile --noconsole --name GLM-TrayBadge --icon icon.ico glm_tray.py
```

产物在 `dist\GLM-TrayBadge.exe`（约 30MB，含 Python 运行时）。

> 若杀毒软件误报，请将 exe 加入信任列表——PyInstaller 单文件壳常见现象，源码就在本目录可自行审查。

## 状态说明

| 角标 | 含义 |
| --- | --- |
| 绿/黄/红数字 | GLM-5.3 系列剩余百分比（绿 ≥50 · 黄 20~50 · 红 <20） |
| 黄色 `?` | 日志中暂无 balance 数据——请打开 ZCode 客户端并稍等其完成一次刷新 |
| 红色 `!` | 日志读取异常等错误，稍后自动重试 |

## 自定义

改 `glm_tray.py` 顶部常量后重新打包：

- `REFRESH_SECS`：刷新间隔（默认 60 秒）
- `BADGE_MODEL`：角标关注的模型（默认 GLM-5.3，按名称包含匹配，多个额度取总量最大的一次性包）
- `LOG_DIR_CANDIDATES` / `USAGE_DB_CANDIDATES`：日志与数据库路径（也可用环境变量 `GLM_TRAY_LOGDIR` 指定日志目录）
