# GLM-5.3 Token Monitor（StepFun 3.7 Flash 版）

右下角托盘小工具：角标实时显示 **GLM-5.3 剩余配额百分比**，左键弹出详情面板（今日余额 / 活动 / 用量统计 / 每日趋势 / 模型用量）。

> 本分支是 StepFun 3.7 Flash 模型实现的版本。
> Bug 修复记录见 [BUGFIX.md](BUGFIX.md)。

## 使用

双击 `dist\GLM53Monitor.exe` 即可（单文件，无需安装 Python，配置已内置）。

- **左键点击角标**：弹出 / 收起详情面板，失焦 1.2 秒后自动隐藏
- **右键菜单**：刷新数据 / 显示隐藏详情 / 编辑配置 / 退出
- 角标数字每 **60 秒**自动刷新

修改模型或额度：放一个 `config.json` 到 exe 同目录（菜单"编辑配置"会自动生成模板）。

## 数据来源

| 数据 | 来源 |
| --- | --- |
| 今日余额（角标百分比） | 解析 ZCode 桌面客户端日志（`v2\logs\YYYY-MM-DD.log`）中客户端自己拉取的 `billing/balance` 响应——与客户端显示完全同步，无需网络请求和凭据 |
| 套餐 / 活动 | `https://zcode.z.ai/api/v1/zcode-plan/billing/current`（接口，失败时活动区回退显示余额汇总） |
| 用量统计 / 趋势 / 模型占比 | `C:\Users\<用户>\.zcode\cli\db\db.sqlite`（只读） |

> 背景：ZCode 客户端 2026-08 末对 `billing/balance` 启用请求签名校验，第三方直连只会返回空 balances，因此本程序从客户端日志读取余额。

## 开发

```bash
pip install -r requirements.txt
python glm53_monitor.py        # 源码运行
pyinstaller --onefile --windowed --name GLM53Monitor glm53_monitor.py   # 打包
```
