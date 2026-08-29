#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
GLM-5.3 Token Monitor (StepFun 3.7 Flash 版)
功能:
  - 托盘角标显示 GLM-5.3 剩余 Token 百分比
  - 左键点击切换弹窗显示/隐藏，失焦 1.2 秒后自动隐藏
  - 右键菜单: 刷新数据 / 编辑配置 / 退出
  - 每 60 秒自动刷新
数据来源:
  - 今日余额: 解析 ZCode 桌面客户端日志 (v2\\logs\\YYYY-MM-DD.log) 中客户端
    自己拉取的 billing/balance 响应 (客户端 2026-08 末对该接口启用请求签名,
    第三方直连只会返回空 balances, 因此不能直连接口)
  - 套餐/活动: https://zcode.z.ai/api/v1/zcode-plan/billing/current (接口,
    失败时活动区自动回退显示余额信息)
  - 用量统计/趋势/模型占比: ~/.zcode/cli/db/db.sqlite (只读)
"""

import json
import os
import queue
import re
import sqlite3
import sys
import threading
import time
from datetime import datetime, timedelta
from pathlib import Path
from urllib.request import Request, urlopen

import pystray
from PIL import Image, ImageDraw, ImageFont
import tkinter as tk


# ============ 路径配置 ============

CONFIG_PATH = Path(__file__).parent / "config.json"
if getattr(sys, "frozen", False):
    CONFIG_PATH = Path(sys.executable).parent / "config.json"

LOG_PATH = Path(__file__).parent / "glm53_monitor.log"
if getattr(sys, "frozen", False):
    LOG_PATH = Path(sys.executable).parent / "glm53_monitor.log"

ZCODE_DB_PATH = Path.home() / ".zcode" / "cli" / "db" / "db.sqlite"


def _client_log_dirs():
    """ZCode 桌面客户端日志目录候选列表"""
    dirs = []
    env = os.environ.get("ZCODE_LOG_DIR")
    if env:
        dirs.append(Path(env))
    dirs.append(Path.home() / ".zcode" / "v2" / "logs")
    # 脚本/exe 位于 <...>/.zcode/workspace/xxx 时, 客户端根为 <...>/.zcode
    for parent in Path(__file__).resolve().parents:
        if parent.name == ".zcode":
            dirs.append(parent / "v2" / "logs")
            break
    seen, result = set(), []
    for d in dirs:
        if d not in seen:
            seen.add(d)
            result.append(d)
    return result


# ============ 内置默认配置 ============

DEFAULT_CONFIG_DATA = {
    "version": 1,
    "models": [
        {"id": "GLM-5.3", "name": "GLM-5.3", "provider": "BigModel Coding Plan",
         "total_tokens": 100000000, "remaining_tokens": 0},
        {"id": "GLM-5-Turbo", "name": "GLM-5-Turbo", "provider": "BigModel Coding Plan",
         "total_tokens": 2000000, "remaining_tokens": 0},
    ],
    "glm53_open_source": {
        "release_date": "2026-08-14",
        "expected_open_source_date": "2026-08-28",
        "safety_evaluation_status": "进行中 - 安全评估与加固",
    },
    "zcode_plan_api_base": "https://zcode.z.ai/api/v1/zcode-plan",
}

DEFAULT_ZCODE_API_BASE = "https://zcode.z.ai/api/v1/zcode-plan"
BILLING_BALANCE_PATH = "/billing/balance"
BILLING_CURRENT_PATH = "/billing/current"

DEFAULT_ICON_SIZE = 64
COLORS = {
    "bg": "#0f0f23",
    "card_bg": "#1a1a2e",
    "text": "#e0e0e0",
    "text_secondary": "#a0a0a0",
    "accent": "#00d4ff",
    "accent2": "#7c3aed",
    "green": "#10b981",
    "red": "#ef4444",
    "yellow": "#f59e0b",
    "border": "#2d2d44",
    "progress_bg": "#2d2d44",
}


def _log(msg):
    try:
        line = f"[{datetime.now().strftime('%Y-%m-%d %H:%M:%S')}] {msg}"
        with open(LOG_PATH, "a", encoding="utf-8") as f:
            f.write(line + "\n")
    except Exception:
        pass


# ============ 配置加载 ============

def get_default_models():
    return [dict(m) for m in DEFAULT_CONFIG_DATA["models"]]


def get_default_global_config():
    cfg = {k: v for k, v in DEFAULT_CONFIG_DATA.items() if k != "models"}
    cfg["zcode_plan_api_base"] = DEFAULT_ZCODE_API_BASE
    return cfg


def load_config():
    """加载配置。exe 模式下优先使用 exe 旁边的 config.json (用户可通过菜单编辑),
    不存在时使用内置默认, 保证单文件分发可用。"""
    if not CONFIG_PATH.exists():
        if getattr(sys, "frozen", False):
            return get_default_models(), get_default_global_config()
        print("[警告] 配置文件不存在，使用内置默认值")
        return get_default_models(), get_default_global_config()
    try:
        with open(CONFIG_PATH, "r", encoding="utf-8") as f:
            data = json.load(f)
        models = data.get("models", [])
        if not models:
            return get_default_models(), data
        return models, data
    except Exception as e:
        print(f"[错误] 读取配置失败: {e}")
        return get_default_models(), get_default_global_config()


# ============ 今日余额: 解析 ZCode 客户端日志 ============

_BALANCE_RE = re.compile(r"billing/balance 请求完成 (\{.*\})")
_TS_RE = re.compile(r"^\[(\d{4}-\d{2}-\d{2}) (\d{2}:\d{2}:\d{2})[.\d]*\]")


def _parse_log_ts(d, t):
    try:
        return datetime.strptime(f"{d} {t}", "%Y-%m-%d %H:%M:%S")
    except ValueError:
        return None


def read_balance_from_log():
    """解析 ZCode 桌面端日志里的 billing/balance 响应。
    客户端运行时每 1~2 分钟自己拉取一次并写入日志, 与客户端显示完全同步。
    返回 {"data": {...}, "data_ts": datetime}, 无数据时返回 None。"""
    today = datetime.now().date()
    files = []
    for d in _client_log_dirs():
        if not d.is_dir():
            continue
        for delta in (0, 1):  # 当天 + 昨天 (凌晨跨天场景)
            p = d / f"{(today - timedelta(days=delta)).isoformat()}.log"
            if p.exists():
                files.append(p)
    best = None  # (sort_ts, data)
    for path in files:
        try:
            with open(path, encoding="utf-8", errors="replace") as f:
                for line in f:
                    if "billing/balance 请求完成" not in line:
                        continue
                    m = _BALANCE_RE.search(line)
                    ts_m = _TS_RE.match(line)
                    if not m or not ts_m:
                        continue
                    try:
                        body = json.loads(m.group(1))
                    except ValueError:
                        continue
                    payload = body.get("payload") if isinstance(body.get("payload"), dict) else body
                    data = payload.get("data") if isinstance(payload, dict) else None
                    data = data if isinstance(data, dict) else {}
                    balances = data.get("balances")
                    if balances is None:
                        balances = body.get("balances") or []
                    if not balances:
                        continue
                    sort_ts = _parse_log_ts(ts_m.group(1), ts_m.group(2))
                    if sort_ts is None:
                        continue
                    if best is None or sort_ts > best[0]:
                        best = (sort_ts, data if data.get("balances") else
                                {"balances": balances,
                                 "plans": data.get("plans") or body.get("plans") or []})
        except OSError:
            continue
    if best is None:
        return None
    return {"data": best[1], "data_ts": best[0]}


# ============ 配额数据获取 ============

class QuotaFetcher:
    """今日余额: 客户端日志 (主) / balance 接口 (备); 套餐: billing/current 接口"""

    def __init__(self, global_config):
        self.global_config = global_config
        self.api_base = (global_config.get("zcode_plan_api_base") or DEFAULT_ZCODE_API_BASE).rstrip("/")

    def _http_get_json(self, url, headers):
        req = Request(url, headers=headers, method="GET")
        with urlopen(req, timeout=10) as resp:
            return json.loads(resp.read().decode("utf-8", errors="ignore"))

    def fetch_balance(self):
        """返回 (balances原始data, 数据时间) 或 (None, None)"""
        # 1) 客户端日志 (与客户端显示完全同步, 无需凭据/签名)
        try:
            log_result = read_balance_from_log()
            if log_result:
                _log(f"[余额] 来自客户端日志, 数据时间 {log_result['data_ts']}")
                return log_result["data"], log_result["data_ts"]
        except Exception as e:
            _log(f"[余额] 读取客户端日志失败: {e}")
        # 2) 直连接口 (2026-08 后需要签名, 通常返回空; 保留作为兜底)
        headers = {"Content-Type": "application/json"}
        url = f"{self.api_base}{BILLING_BALANCE_PATH}"
        try:
            data = self._http_get_json(url, headers)
            if isinstance(data, dict) and data.get("code") == 0:
                payload = data.get("data") or {}
                if payload.get("balances"):
                    _log("[余额] 来自 balance 接口")
                    return payload, datetime.now()
        except HTTPError as e:
            _log(f"[余额] balance HTTP {e.code}")
        except Exception as e:
            _log(f"[余额] balance 接口失败: {e}")
        return None, None

    def fetch_current_plan(self):
        """billing/current 接口; 失败返回 None"""
        headers = {"Accept": "application/json"}
        url = f"{self.api_base}{BILLING_CURRENT_PATH}"
        try:
            data = self._http_get_json(url, headers)
            if isinstance(data, dict) and data.get("code") == 0:
                return data.get("data", {})
            return None
        except Exception as e:
            _log(f"[套餐] current 接口失败: {e}")
            return None

    def parse_balances(self, data):
        """返回 {model_name: {total, remaining, used, percent, period_start, period_end}}"""
        result = {}
        if not isinstance(data, dict):
            return result
        for b in data.get("balances") or []:
            if not isinstance(b, dict):
                continue
            name = b.get("show_name") or (b.get("capabilities") or [""])[0] or "未知模型"
            total = int(b.get("total_units") or 0)
            used = int(b.get("used_units") or 0)
            remaining = int(b.get("remaining_units") or (total - used))
            pct = (remaining / total * 100) if total > 0 else 0.0
            result[name] = {
                "total": total,
                "remaining": remaining,
                "used": used,
                "percent": pct,
                "period_start": b.get("period_start"),
                "period_end": b.get("period_end"),
                "expires_at": b.get("expires_at"),
            }
        return result

    def fetch_model_balances(self):
        data, ts = self.fetch_balance()
        balances = self.parse_balances(data) if data else {}
        return balances, ts

    def get_plan_info(self):
        data = self.fetch_current_plan()
        if not data:
            return None
        plans = data.get("plans") or []
        return plans[0] if plans else None


# ============ 历史用量: 本地 SQLite ============

class UsageFetcher:
    """从 ZCode 本地 SQLite 读取累计/每日用量 (只读)"""

    def __init__(self, db_path=ZCODE_DB_PATH):
        self.db_path = db_path

    def _connect(self):
        if not self.db_path.exists():
            return None
        try:
            return sqlite3.connect(str(self.db_path))
        except Exception as e:
            print(f"[用量] 打开 SQLite 失败: {e}")
            return None

    def fetch_cumulative_usage(self):
        """{model: {cumulative_tokens, request_count, peak_tokens, max_duration_ms}}"""
        result = {}
        conn = self._connect()
        if conn is None:
            return result
        try:
            c = conn.cursor()
            c.execute(
                "SELECT provider_id, model_id, SUM(computed_total_tokens), COUNT(*), "
                "MAX(computed_total_tokens), MAX(duration_ms) "
                "FROM model_usage GROUP BY provider_id, model_id"
            )
            for provider_id, model_id, total_tokens, count, peak, max_ms in c.fetchall():
                name = model_id or provider_id or "未知模型"
                result[name] = {
                    "cumulative_tokens": total_tokens or 0,
                    "request_count": count or 0,
                    "peak_tokens": peak or 0,
                    "max_duration_ms": max_ms or 0,
                }
        except Exception as e:
            print(f"[用量] 读取 SQLite 失败: {e}")
        finally:
            conn.close()
        return result

    def fetch_usage_summary(self, cumulative=None):
        """汇总: 累计/峰值/最长耗时/连续使用天数。
        连续天数按本地日期从今天往回数; 今天尚未使用时从昨天起算。"""
        if cumulative is None:
            cumulative = self.fetch_cumulative_usage()
        total_used = sum(v["cumulative_tokens"] for v in cumulative.values())
        total_requests = sum(v["request_count"] for v in cumulative.values())
        peak = max((v["peak_tokens"] for v in cumulative.values()), default=0)
        max_ms = max((v["max_duration_ms"] for v in cumulative.values()), default=0)

        consecutive_days = 0
        conn = self._connect()
        if conn is not None:
            try:
                c = conn.cursor()
                # 用 date(..., 'localtime') 取本地日期, 只取日期部分
                c.execute(
                    "SELECT DISTINCT date(started_at/1000, 'unixepoch', 'localtime') AS day "
                    "FROM model_usage ORDER BY day DESC"
                )
                days = {row[0] for row in c.fetchall()}
            except Exception as e:
                print(f"[用量] 读取使用日期失败: {e}")
                days = set()
            finally:
                conn.close()
            if days:
                expected = datetime.now().date()
                if expected.isoformat() not in days:
                    expected -= timedelta(days=1)  # 今天还没用, 从昨天起算
                while expected.isoformat() in days:
                    consecutive_days += 1
                    expected -= timedelta(days=1)
        return {
            "total_used": total_used,
            "total_requests": total_requests,
            "peak_tokens": peak,
            "longest_session_min": max_ms // 60000,
            "distinct_days": consecutive_days,
            "models": cumulative,
        }

    def fetch_daily_trend(self, days=7):
        """近 N 天每日 token 总量 (本地日期), 返回 [(label, value), ...] 旧→新"""
        conn = self._connect()
        daily = {}
        if conn is not None:
            try:
                c = conn.cursor()
                c.execute(
                    "SELECT date(started_at/1000, 'unixepoch', 'localtime') AS day, "
                    "SUM(computed_total_tokens) FROM model_usage "
                    "WHERE day >= date('now', 'localtime', ?) "
                    "GROUP BY day",
                    (f"-{days - 1} days",),
                )
                daily = {row[0]: (row[1] or 0) for row in c.fetchall()}
            except Exception as e:
                print(f"[用量] 读取每日趋势失败: {e}")
            finally:
                conn.close()
        today = datetime.now().date()
        result = []
        for i in range(days - 1, -1, -1):
            d = today - timedelta(days=i)
            result.append((d.strftime("%m/%d"), daily.get(d.isoformat(), 0)))
        return result


# ============ 图标 ============

def _try_font(size):
    for name in ["msyh.ttc", "arial.ttf", "segoeui.ttf", "Consolas.ttf"]:
        try:
            return ImageFont.truetype(name, size)
        except Exception:
            continue
    return ImageFont.load_default()


def create_percentage_icon(percentage, size=DEFAULT_ICON_SIZE):
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)

    margin = 3
    draw.ellipse(
        [margin, margin, size - margin, size - margin],
        fill="#1a1a2e",
        outline="#00d4ff",
        width=2,
    )

    text = f"{int(round(percentage))}%"
    font = _try_font(max(10, int(size * 0.36)))
    # anchor="mm" 保证文字在圆内真正居中
    draw.text((size / 2, size / 2), text, fill="#00d4ff", font=font, anchor="mm")
    return img


# ============ UI ============

class MonitorWindow:
    """弹窗。所有 tkinter 操作都发生在窗口自己的线程内:
    外部线程只能通过命令队列请求 hide/destroy, 由窗口线程的 _pump
    周期任务执行, 避免跨线程操作 Tk 导致的崩溃/无响应。"""

    def __init__(self, models, global_config, on_close=None):
        self.models = models
        self.global_config = global_config
        self.on_close = on_close
        self.window = None
        self._hide_job = None
        self._cmdq = queue.Queue()
        self._visible = False

    # ---- 外部线程接口 (仅入队, 不触碰 tkinter) ----

    def start(self):
        threading.Thread(target=self._run, daemon=True).start()

    def is_visible(self):
        return self._visible

    def request_hide(self):
        self._cmdq.put(("hide", None))

    def request_destroy(self):
        self._cmdq.put(("destroy", None))

    # ---- 窗口线程 ----

    def _run(self):
        try:
            self._build_window()
            self._center_window()
            self.window.after(100, self._pump)
            self._start_focus_watch()
            self.window.mainloop()
        except Exception as e:
            _log(f"[弹窗] 窗口线程异常: {e}")
        finally:
            self._visible = False
            if callable(self.on_close):
                try:
                    self.on_close()
                except Exception:
                    pass

    def _pump(self):
        """窗口线程内每 100ms 消费一次外部命令"""
        try:
            while True:
                cmd, _ = self._cmdq.get_nowait()
                if cmd == "hide":
                    self._do_hide()
                elif cmd == "destroy":
                    self._do_destroy()
                    return  # mainloop 将退出
        except queue.Empty:
            pass
        if self.window is not None:
            try:
                self.window.after(100, self._pump)
            except Exception:
                pass

    def _do_hide(self):
        if self.window is not None:
            try:
                self.window.withdraw()
            except Exception:
                pass
        self._visible = False

    def _do_destroy(self):
        self._cancel_hide()
        if self.window is not None:
            try:
                self.window.destroy()
            except Exception:
                pass
        self.window = None
        self._visible = False

    def _build_window(self):
        # 预取一次数据, 供各区块共用, 避免重复查库
        fetcher = UsageFetcher()
        self._cumulative = fetcher.fetch_cumulative_usage()
        self._summary = fetcher.fetch_usage_summary(self._cumulative)
        self._trend = fetcher.fetch_daily_trend(7)

        w = tk.Tk()
        w.title("GLM-5.3 Token 监控")
        w.resizable(False, False)
        w.attributes("-topmost", True)
        w.configure(bg=COLORS["bg"])
        w.protocol("WM_DELETE_WINDOW", self.request_hide)
        w.bind("<FocusOut>", lambda e: self._schedule_hide())
        w.bind("<FocusIn>", lambda e: self._cancel_hide())
        self.window = w
        self._visible = True

        main = tk.Frame(w, bg=COLORS["bg"], padx=6, pady=4)
        main.pack(fill=tk.BOTH, expand=True)

        self._build_header(main)
        self._build_quota_section(main)
        self._build_activity_section(main)
        self._build_usage_stats(main)
        self._build_trend_section(main)
        self._build_model_consumption(main)

        tk.Label(
            main,
            text="点击托盘图标可隐藏弹窗 | 右键托盘图标退出",
            font=("Microsoft YaHei UI", 7),
            bg=COLORS["bg"],
            fg=COLORS["text_secondary"],
        ).pack(pady=(4, 0))

    def _center_window(self):
        self.window.update_idletasks()
        w = 520
        # 窗口高度不超过屏幕可用高度, 定位保证完整可见
        h = min(1100, self.window.winfo_screenheight() - 100)
        sw = self.window.winfo_screenwidth()
        sh = self.window.winfo_screenheight()
        x = max(0, sw - w - 20)
        y = max(0, min(sh - h - 60, (sh - h) // 3))
        self.window.geometry(f"{w}x{h}+{x}+{y}")

    # ---- 焦点监视 ----

    def _start_focus_watch(self):
        if self.window is None:
            return
        try:
            self.window.after(800, self._check_focus)
        except Exception:
            pass

    def _check_focus(self):
        if self.window is None:
            return
        try:
            if not self.window.winfo_viewable():
                return  # 已隐藏, 停止轮询; 重新显示时由 start 流程重启
            if not self.window.focus_displayof():
                self._schedule_hide()
            else:
                self._start_focus_watch()
        except Exception:
            pass

    def _schedule_hide(self):
        self._cancel_hide()
        try:
            self._hide_job = self.window.after(1200, self._do_hide)
        except Exception:
            pass

    def _cancel_hide(self):
        if self._hide_job and self.window is not None:
            try:
                self.window.after_cancel(self._hide_job)
            except Exception:
                pass
        self._hide_job = None

    # ---- 各区块 ----

    def _section_header(self, parent, text):
        tk.Label(
            parent, text=text,
            font=("Microsoft YaHei UI", 9, "bold"),
            bg=COLORS["bg"], fg=COLORS["text"],
        ).pack(anchor=tk.W, pady=(3, 1))

    def _build_header(self, parent):
        row = tk.Frame(parent, bg=COLORS["bg"])
        row.pack(fill=tk.X, pady=(0, 2))

        tk.Label(
            row, text="🚀 GLM-5.3 Token 监控",
            font=("Microsoft YaHei UI", 11, "bold"),
            bg=COLORS["bg"], fg=COLORS["accent"],
        ).pack(side=tk.LEFT)

        tk.Label(
            row, text=datetime.now().strftime("%Y-%m-%d %H:%M"),
            font=("Microsoft YaHei UI", 7),
            bg=COLORS["bg"], fg=COLORS["text_secondary"],
        ).pack(side=tk.RIGHT)

    def _build_quota_section(self, parent):
        self._section_header(parent, "📊 今日余额")
        quotas = self.global_config.get("_balances") or {}
        if not quotas:
            tk.Label(
                parent, text="暂未获取到配额数据\n请确认 ZCode 客户端已启动并稍候片刻",
                font=("Microsoft YaHei UI", 9),
                bg=COLORS["card_bg"], fg=COLORS["text_secondary"], padx=12, pady=10
            ).pack(fill=tk.X)
            return
        for name, info in quotas.items():
            self._quota_row(parent, name, info)

    def _quota_row(self, parent, name, info):
        total = info.get("total", 0)
        remaining = info.get("remaining", 0)
        pct = info.get("percent", 0.0)

        pct_color = COLORS["green"] if pct > 50 else (COLORS["yellow"] if pct > 20 else COLORS["red"])

        def fmt(n):
            if n >= 1_000_000:
                return f"{n/1_000_000:.1f}M"
            if n >= 1_000:
                return f"{n/1_000:.0f}K"
            return str(n)

        row = tk.Frame(parent, bg=COLORS["card_bg"], padx=10, pady=3)
        row.pack(fill=tk.X, pady=1)

        header = tk.Frame(row, bg=COLORS["card_bg"])
        header.pack(fill=tk.X, pady=(0, 1))

        tk.Label(
            header, text=f"{name} · 每日额度", font=("Microsoft YaHei UI", 9, "bold"),
            bg=COLORS["card_bg"], fg=COLORS["text"]
        ).pack(side=tk.LEFT)

        period_end = info.get("period_end") or info.get("expires_at")
        reset_text = ""
        if period_end:
            try:
                reset_text = datetime.fromtimestamp(int(period_end)).strftime("%m月%d日 %H:%M 重置")
            except Exception:
                pass
        tk.Label(
            header, text=reset_text, font=("Microsoft YaHei UI", 8),
            bg=COLORS["card_bg"], fg=COLORS["text_secondary"]
        ).pack(side=tk.RIGHT)

        pct_row = tk.Frame(row, bg=COLORS["card_bg"])
        pct_row.pack(fill=tk.X, pady=(0, 1))

        tk.Label(
            pct_row, text=f"{pct:.0f}%", font=("Microsoft YaHei UI", 16, "bold"),
            bg=COLORS["card_bg"], fg=pct_color
        ).pack(side=tk.LEFT)

        # 进度条: 按 canvas 实际宽度绘制 (窗口创建时宽度未定, 监听 Configure 重绘)
        canvas = tk.Canvas(row, bg=COLORS["progress_bg"], height=10,
                           highlightthickness=0, bd=0)
        canvas.pack(fill=tk.X, pady=(0, 3))

        def draw_bar(event=None):
            canvas.delete("all")
            cw = max(canvas.winfo_width(), 2)
            fill_w = int((cw - 2) * max(0.0, min(1.0, pct / 100.0)))
            if fill_w > 0:
                canvas.create_rectangle(1, 1, 1 + fill_w, 9, fill=pct_color, outline="")
            canvas.create_rectangle(0, 0, cw, 10, outline=COLORS["border"], width=1)

        canvas.bind("<Configure>", draw_bar)

        tk.Label(
            row, text=f"剩余 {fmt(remaining)} / {fmt(total)}", font=("Consolas", 8),
            bg=COLORS["card_bg"], fg=COLORS["text_secondary"]
        ).pack(anchor=tk.E)

    def _build_activity_section(self, parent):
        self._section_header(parent, "📈 活动")
        plan = self.global_config.get("_plan") or {}
        entitlements = plan.get("entitlements") or []
        balances = self.global_config.get("_balances") or {}

        card = tk.Frame(parent, bg=COLORS["card_bg"], padx=10, pady=4)
        card.pack(fill=tk.X, pady=1)

        top = tk.Frame(card, bg=COLORS["card_bg"])
        top.pack(fill=tk.X, pady=(0, 2))

        plan_name = plan.get("name", "")
        if not plan_name and entitlements:
            plan_name = entitlements[0].get("show_name", "ZCode Start Plan")
        elif not plan_name:
            plan_name = "ZCode Start Plan"

        tk.Label(
            top, text=plan_name,
            font=("Microsoft YaHei UI", 10, "bold"),
            bg=COLORS["card_bg"], fg=COLORS["text"]
        ).pack(side=tk.LEFT)

        status = plan.get("status", "active")
        status_text = "进行中" if status == "active" else status
        tk.Label(
            top, text=status_text, font=("Microsoft YaHei UI", 9, "bold"),
            bg=COLORS["card_bg"], fg=COLORS["green"]
        ).pack(side=tk.RIGHT)

        desc = plan.get("description", "")
        if not desc and balances:
            desc = f"已启用 {len(balances)} 个模型"
        if not desc:
            desc = "ZCode Start Plan 活动"
        tk.Label(
            card, text=desc, font=("Microsoft YaHei UI", 9),
            bg=COLORS["card_bg"], fg=COLORS["text_secondary"]
        ).pack(anchor=tk.W, pady=(0, 2))

        if entitlements:
            ent = entitlements[0]
            grant = ent.get("grant_units", 0)
            show_name = ent.get("show_name", "")
            tk.Label(
                card, text=f"免费 {show_name} 每日 {grant:,} tokens",
                font=("Microsoft YaHei UI", 9),
                bg=COLORS["card_bg"], fg=COLORS["text_secondary"]
            ).pack(anchor=tk.W)

            period_end = ent.get("period_end") or plan.get("ends_at")
            if period_end:
                try:
                    countdown = datetime.fromtimestamp(int(period_end)).strftime("到期 %m月%d日 %H:%M")
                except Exception:
                    countdown = ""
                if countdown:
                    tk.Label(
                        card, text=countdown, font=("Microsoft YaHei UI", 9),
                        bg=COLORS["card_bg"], fg=COLORS["text_secondary"]
                    ).pack(anchor=tk.W)
        elif balances:
            total_remaining = sum(v.get("remaining", 0) for v in balances.values())
            total_grant = sum(v.get("total", 0) for v in balances.values())
            tk.Label(
                card, text=f"剩余额度: {total_remaining:,} / {total_grant:,}",
                font=("Microsoft YaHei UI", 9),
                bg=COLORS["card_bg"], fg=COLORS["text_secondary"]
            ).pack(anchor=tk.W)
        else:
            tk.Label(
                card, text="当前没有可用的活动计划\n请打开 ZCode 客户端后重试",
                font=("Microsoft YaHei UI", 9),
                bg=COLORS["card_bg"], fg=COLORS["text_secondary"]
            ).pack(anchor=tk.W)

    def _build_usage_stats(self, parent):
        self._section_header(parent, "📉 用量统计")
        summary = self._summary or {}

        grid = tk.Frame(parent, bg=COLORS["bg"])
        grid.pack(fill=tk.X, pady=1)

        cards = [
            ("累计 Token 数", self._fmt_large(summary.get("total_used", 0))),
            ("峰值 Token 数", self._fmt_large(summary.get("peak_tokens", 0))),
            ("最长会话时长", f"{summary.get('longest_session_min', 0)} 分钟"),
            ("连续使用天数", f"{summary.get('distinct_days', 0)} 天"),
        ]

        for idx, (label, value) in enumerate(cards):
            card = tk.Frame(grid, bg=COLORS["card_bg"], padx=8, pady=6)
            card.grid(row=idx // 2, column=idx % 2, sticky="nsew", padx=2, pady=2)

            tk.Label(
                card, text=value, font=("Microsoft YaHei UI", 13, "bold"),
                bg=COLORS["card_bg"], fg=COLORS["text"]
            ).pack(anchor=tk.W)

            tk.Label(
                card, text=label, font=("Microsoft YaHei UI", 9),
                bg=COLORS["card_bg"], fg=COLORS["text_secondary"]
            ).pack(anchor=tk.W, pady=(2, 0))

        grid.columnconfigure(0, weight=1)
        grid.columnconfigure(1, weight=1)

    def _fmt_large(self, n):
        if n >= 100_000_000:
            return f"{n/100_000_000:.1f}亿"
        if n >= 10_000:
            return f"{n/10_000:.1f}万"
        return f"{n:,}"

    def _build_trend_section(self, parent):
        self._section_header(parent, "📊 每日 Token 趋势")
        card = tk.Frame(parent, bg=COLORS["card_bg"], padx=10, pady=6)
        card.pack(fill=tk.X, pady=2)

        # 真实历史数据: 本地 SQLite 按天聚合 (近 7 天)
        trend = self._trend or []
        max_value = max((v for _, v in trend), default=0)

        canvas = tk.Canvas(card, bg=COLORS["progress_bg"], height=100,
                           highlightthickness=0, bd=0)
        canvas.pack(fill=tk.X, pady=4)

        def draw_chart(event=None):
            canvas.delete("all")
            width = max(canvas.winfo_width(), 2)
            height = 100
            baseline = height - 18
            canvas.create_rectangle(0, 0, width, height, fill=COLORS["progress_bg"], outline="")
            if not trend:
                return
            n = len(trend)
            slot = width / n
            bar_width = max(8, int(slot * 0.55))
            for idx, (label, value) in enumerate(trend):
                cx = int(slot * idx + slot / 2)
                x = cx - bar_width // 2
                bar_h = int((value / max_value) * (baseline - 10)) if max_value > 0 else 0
                if value > 0 and bar_h < 2:
                    bar_h = 2
                canvas.create_rectangle(x, baseline - bar_h, x + bar_width, baseline,
                                        fill=COLORS["accent"], outline="")
                if value > 0:
                    canvas.create_text(cx, baseline - bar_h - 8, text=self._fmt_large(value),
                                       font=("Microsoft YaHei UI", 8), fill=COLORS["text_secondary"])
                canvas.create_text(cx, baseline + 12, text=label,
                                   font=("Microsoft YaHei UI", 8), fill=COLORS["text_secondary"])

        canvas.bind("<Configure>", draw_chart)

    def _build_model_consumption(self, parent):
        self._section_header(parent, "🧩 模型用量（累计消耗）")
        cumulative = self._cumulative or {}
        balances = self.global_config.get("_balances") or {}

        if not cumulative and not balances:
            tk.Label(
                parent, text="暂无数据", font=("Microsoft YaHei UI", 9),
                bg=COLORS["card_bg"], fg=COLORS["text_secondary"], padx=12, pady=10
            ).pack(fill=tk.X)
            return

        all_models = {}
        for name, info in cumulative.items():
            all_models[name] = {
                "cumulative_tokens": info.get("cumulative_tokens", 0),
                "request_count": info.get("request_count", 0),
            }
        for name, info in balances.items():
            if name not in all_models:
                all_models[name] = {
                    "cumulative_tokens": info.get("used", 0),
                    "request_count": 0,
                }

        total_cumulative = sum(v["cumulative_tokens"] for v in all_models.values()) or 1

        for name, info in sorted(all_models.items()):
            cumulative_tokens = info["cumulative_tokens"]
            request_count = info["request_count"]
            pct = (cumulative_tokens / total_cumulative * 100) if total_cumulative > 0 else 0.0

            row = tk.Frame(parent, bg=COLORS["card_bg"], padx=10, pady=3)
            row.pack(fill=tk.X, pady=1)

            header = tk.Frame(row, bg=COLORS["card_bg"])
            header.pack(fill=tk.X, pady=(0, 1))
            tk.Label(
                header, text=name, font=("Microsoft YaHei UI", 9, "bold"),
                bg=COLORS["card_bg"], fg=COLORS["text"], width=16, anchor=tk.W
            ).pack(side=tk.LEFT)
            if request_count > 0:
                tk.Label(
                    header, text=f"{request_count} 次请求", font=("Microsoft YaHei UI", 8),
                    bg=COLORS["card_bg"], fg=COLORS["text_secondary"]
                ).pack(side=tk.RIGHT)

            canvas = tk.Canvas(row, bg=COLORS["progress_bg"], width=140, height=11,
                               highlightthickness=0, bd=0)
            canvas.pack(side=tk.LEFT, padx=6)

            fill_w = int(138 * max(0.0, min(1.0, pct / 100)))
            if fill_w > 0:
                canvas.create_rectangle(1, 1, 1 + fill_w, 10, fill=COLORS["accent2"], outline="")
            canvas.create_rectangle(0, 0, 140, 11, outline=COLORS["border"], width=1)

            right_text = f"累计 {self._fmt_large(cumulative_tokens)} · {pct:.0f}%"
            tk.Label(
                row, text=right_text, font=("Consolas", 9),
                bg=COLORS["card_bg"], fg=COLORS["text_secondary"], anchor=tk.E
            ).pack(side=tk.RIGHT)


# ============ 主程序 ============

class GLM53Monitor:
    def __init__(self):
        self.models, self.global_config = load_config()
        self.fetcher = QuotaFetcher(self.global_config)
        self.tray_icon = None
        self.window = None
        self.running = True
        self.lock = threading.Lock()

    # ---- 托盘图标 ----

    def _icon_percentage(self):
        balances = self.global_config.get("_balances") or {}
        # 服务端模型名可能是 GLM-5.3 / GLM-5.3-Flash 等, 用前缀匹配
        for name, info in balances.items():
            if name.startswith("GLM-5.3"):
                total = info.get("total", 0)
                remaining = info.get("remaining", 0)
                return (remaining / total * 100) if total > 0 else 0
        for m in self.models:
            if (m.get("id") or m.get("name", "")) == "GLM-5.3":
                total = m.get("total_tokens", 0)
                remaining = m.get("remaining_tokens", 0)
                return (remaining / total * 100) if total > 0 else 0
        return 0

    def _update_icon(self):
        if self.tray_icon is not None:
            self.tray_icon.icon = create_percentage_icon(self._icon_percentage())

    # ---- 弹窗切换 ----

    def toggle_popup(self, icon=None, item=None):
        """pystray 回调线程: 只入队命令 / 重建窗口, 不直接操作 tkinter"""
        try:
            win = self.window
            if win is not None and win.is_visible():
                _log("[弹窗] 隐藏")
                win.request_hide()
            else:
                self._open_popup()
        except Exception as e:
            _log(f"[弹窗] 切换失败: {e}")
            self._open_popup()

    def _open_popup(self):
        try:
            old = self.window
            if old is not None:
                old.request_destroy()
            # 打开前刷新数据 (仅更新数据, 不触碰窗口)
            try:
                self.refresh_data()
            except Exception as e:
                _log(f"[弹窗] 刷新数据失败: {e}")
            self.window = MonitorWindow(self.models, self.global_config,
                                        on_close=self._on_popup_closed)
            self.window.start()
            _log("[弹窗] 已打开")
        except Exception as e:
            _log(f"[弹窗] 打开失败: {e}")

    def _on_popup_closed(self):
        self.window = None

    # ---- 数据刷新 (可在任意线程调用, 只更新数据与图标) ----

    def refresh_data(self):
        with self.lock:
            models, new_config = load_config()
            # 保留现有动态数据, 拉取成功才覆盖
            new_config["_balances"] = self.global_config.get("_balances", {})
            new_config["_plan"] = self.global_config.get("_plan", {})
            self.models = models
            self.global_config = new_config
            self.fetcher = QuotaFetcher(self.global_config)
            self._apply_api_data()
        self._update_icon()

    def _apply_api_data(self):
        balances, _ts = self.fetcher.fetch_model_balances()
        plan = self.fetcher.get_plan_info()
        if plan is not None:
            self.global_config["_plan"] = plan
        if balances:
            self.global_config["_balances"] = balances
            _log("[数据] balances: "
                 + ", ".join(f"{k}={v['remaining']}/{v['total']}" for k, v in balances.items()))
        else:
            _log("[数据] 未获取到 balance 数据 (请确认 ZCode 客户端已运行)")

        for m in self.models:
            mid = m.get("id") or m.get("name", "")
            for bname, binfo in balances.items():
                if bname.startswith(mid):
                    m["remaining_tokens"] = binfo.get("remaining", m.get("remaining_tokens", 0))
                    m["total_tokens"] = binfo.get("total", m.get("total_tokens", 0))
                    break

    # ---- 菜单回调 ----

    def on_refresh(self, icon, item):
        self.refresh_data()
        _log("[菜单] 数据已刷新")

    def on_edit_config(self, icon, item):
        try:
            if not CONFIG_PATH.exists():
                # 从内置默认导出一份, 保证"编辑配置"始终有效
                data = dict(DEFAULT_CONFIG_DATA)
                data["models"] = self.models
                with open(CONFIG_PATH, "w", encoding="utf-8") as f:
                    json.dump(data, f, ensure_ascii=False, indent=2)
            os.startfile(str(CONFIG_PATH))
        except Exception as e:
            _log(f"[错误] 无法打开配置: {e}")

    def on_exit(self, icon, item):
        _log("[托盘] 退出")
        self.running = False
        try:
            if self.window is not None:
                self.window.request_destroy()
        except Exception:
            pass
        try:
            icon.stop()
        except Exception:
            pass
        os._exit(0)

    # ---- 运行 ----

    def run(self):
        print("[启动] 开始初始化...")
        try:
            print("[启动] 正在获取配额数据...")
            self._apply_api_data()
            print("[启动] 配额数据获取完成")
        except Exception as e:
            print(f"[启动] 读取配额数据失败, 将使用本地配置: {e}")

        menu = pystray.Menu(
            pystray.MenuItem("🔄 刷新数据", self.on_refresh),
            pystray.MenuItem("📊 显示 / 隐藏详情", self.toggle_popup, default=True),
            pystray.MenuItem("⚙️ 编辑配置", self.on_edit_config),
            pystray.MenuItem("❌ 退出", self.on_exit),
        )

        self.tray_icon = pystray.Icon(
            name="GLM-5.3 Token Monitor",
            icon=create_percentage_icon(self._icon_percentage()),
            title="GLM-5.3 Token 监控",
            menu=menu,
        )

        def auto_refresh():
            while self.running:
                time.sleep(60)
                if self.running:
                    try:
                        self.refresh_data()
                    except Exception as e:
                        _log(f"[刷新] 自动刷新失败: {e}")

        threading.Thread(target=auto_refresh, daemon=True).start()

        print("=" * 50)
        print("  GLM-5.3 Token Monitor")
        print("  左键点击: 显示/隐藏弹窗")
        print("  失焦 1.2 秒后自动隐藏")
        print("  右键菜单: 刷新 / 退出")
        print("  配置文件:", CONFIG_PATH)
        print("=" * 50)
        self.tray_icon.run()


def main():
    try:
        app = GLM53Monitor()
        app.run()
    except KeyboardInterrupt:
        print("\n👋 程序已中断")
        sys.exit(0)
    except Exception as e:
        print(f"[致命错误] {e}")
        import traceback
        traceback.print_exc()
        sys.exit(1)


if __name__ == "__main__":
    main()
