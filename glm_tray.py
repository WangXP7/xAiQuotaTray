# -*- coding: utf-8 -*-
"""
GLM-5.3 配额托盘角标
- 系统托盘角标实时显示 GLM-5.3 今日剩余配额百分比
- 左键弹出面板：今日余额 / 活动 / 用量统计 / 每日趋势 / 模型用量
- 数据来源：zcode.z.ai 余额 API + ZCode CLI 本地 SQLite
"""
import ctypes
import ctypes.wintypes as wt
import json
import os
import queue
import re
import sqlite3
import sys
import threading
import time
import urllib.error
import urllib.request
import winreg
from datetime import datetime, timedelta

import tkinter as tk
from PIL import Image, ImageDraw, ImageFont

# ----------------------------------------------------------------------------
# 常量与配置
# ----------------------------------------------------------------------------
REFRESH_SECS = 60          # 自动刷新间隔（秒）
BADGE_MODEL = "GLM-5.3"    # 角标关注的模型（按名称包含匹配）
LOG_DIR_CANDIDATES = [     # ZCode 桌面端日志目录（含 balance 实时数据）
    r"D:\68.AIGC\xZCode\.zcode\v2\logs",
    r"C:\Users\xp772\.zcode\v2\logs",
]
ORIGIN_CANDIDATES = [      # billing/current 接口（补充套餐信息）
    "https://zcode.z.ai",
    "https://zcode.chatglm.site",
]
USAGE_DB_CANDIDATES = [
    r"C:\Users\xp772\.zcode\cli\db\db.sqlite",
    r"D:\68.AIGC\xZCode\.zcode\cli\db\db.sqlite",
]
LOG_ENV = "GLM_TRAY_LOGDIR"    # 环境变量可覆盖日志目录

# 深色主题
C_BG     = "#1b1d21"   # 面板背景
C_CARD   = "#26292f"   # 卡片背景
C_CARD2  = "#33373e"   # 进度条底
C_TEXT   = "#e8eaf0"
C_SUB    = "#9aa0ab"
C_ACCENT = "#4f8cff"
C_GREEN  = "#34d399"
C_AMBER  = "#fbbf24"
C_RED    = "#f87171"
FONT     = "Microsoft YaHei UI"

WM_APP_TRAY = 0x8000 + 1     # 托盘鼠标回调
WM_APP_UPDATE = 0x8000 + 2   # 数据刷新后通知托盘线程换图标

# ----------------------------------------------------------------------------
# Win32
# ----------------------------------------------------------------------------
NIM_ADD, NIM_MODIFY, NIM_DELETE = 0, 1, 2
NIF_MESSAGE, NIF_ICON, NIF_TIP = 0x01, 0x02, 0x04
WM_LBUTTONUP, WM_RBUTTONUP = 0x0202, 0x0205
WM_CLOSE, WM_DESTROY, WM_NULL = 0x0010, 0x0002, 0x0000
TPM_RETURNCMD, TPM_RIGHTBUTTON, TPM_NONOTIFY = 0x0100, 0x0002, 0x0080
MF_STRING, MF_SEPARATOR, MF_CHECKED = 0x0000, 0x0800, 0x0008
SPI_GETWORKAREA = 0x0030
SM_CXSMICON = 49
ERROR_ALREADY_EXISTS = 183

AUTOSTART_KEY = r"Software\Microsoft\Windows\CurrentVersion\Run"
AUTOSTART_NAME = "GLM-TrayBadge"

user32 = ctypes.windll.user32
kernel32 = ctypes.windll.kernel32
gdi32 = ctypes.windll.gdi32
shell32 = ctypes.windll.shell32

user32.DefWindowProcW.restype = ctypes.c_ssize_t
user32.DefWindowProcW.argtypes = [wt.HWND, wt.UINT, wt.WPARAM, wt.LPARAM]
user32.GetMessageW.restype = ctypes.c_int

WNDPROC = ctypes.WINFUNCTYPE(ctypes.c_ssize_t, wt.HWND, wt.UINT, wt.WPARAM, wt.LPARAM)


class NOTIFYICONDATAW(ctypes.Structure):
    _fields_ = [
        ("cbSize", wt.UINT), ("hWnd", wt.HWND), ("uID", wt.UINT),
        ("uFlags", wt.UINT), ("uCallbackMessage", wt.UINT), ("hIcon", wt.HICON),
        ("szTip", wt.WCHAR * 128),
        ("dwState", wt.DWORD), ("dwStateMask", wt.DWORD),
        ("szInfo", wt.WCHAR * 256), ("uVersion", wt.UINT),
        ("szInfoTitle", wt.WCHAR * 64), ("dwInfoFlags", wt.DWORD),
        ("guidItem", ctypes.c_char * 16), ("hBalloonIcon", wt.HICON),
    ]


class WNDCLASSW(ctypes.Structure):
    _fields_ = [
        ("style", wt.UINT), ("lpfnWndProc", WNDPROC),
        ("cbClsExtra", ctypes.c_int), ("cbWndExtra", ctypes.c_int),
        ("hInstance", wt.HINSTANCE), ("hIcon", wt.HICON),
        ("hCursor", wt.HANDLE), ("hbrBackground", wt.HBRUSH),
        ("lpszMenuName", wt.LPCWSTR), ("lpszClassName", wt.LPCWSTR),
    ]


class MSG(ctypes.Structure):
    _fields_ = [
        ("hwnd", wt.HWND), ("message", wt.UINT), ("wParam", wt.WPARAM),
        ("lParam", wt.LPARAM), ("time", wt.DWORD), ("pt", wt.POINT),
    ]


class ICONINFO(ctypes.Structure):
    _fields_ = [
        ("fIcon", wt.BOOL), ("xHotspot", wt.DWORD), ("yHotspot", wt.DWORD),
        ("hbmMask", wt.HANDLE), ("hbmColor", wt.HANDLE),
    ]


class BITMAPINFOHEADER(ctypes.Structure):
    _fields_ = [
        ("biSize", wt.UINT), ("biWidth", wt.LONG), ("biHeight", wt.LONG),
        ("biPlanes", wt.WORD), ("biBitCount", wt.WORD), ("biCompression", wt.DWORD),
        ("biSizeImage", wt.DWORD), ("biXPelsPerMeter", wt.LONG),
        ("biYPelsPerMeter", wt.LONG), ("biClrUsed", wt.DWORD), ("biClrImportant", wt.DWORD),
    ]


class RECT(ctypes.Structure):
    _fields_ = [("left", wt.LONG), ("top", wt.LONG), ("right", wt.LONG), ("bottom", wt.LONG)]


class POINT(ctypes.Structure):
    _fields_ = [("x", wt.LONG), ("y", wt.LONG)]


def make_hicon(img: Image.Image) -> int:
    """PIL RGBA 图像 -> HICON"""
    w, h = img.size
    buf = img.convert("RGBA").tobytes("raw", "BGRA")
    bmi = BITMAPINFOHEADER()
    bmi.biSize = ctypes.sizeof(BITMAPINFOHEADER)
    bmi.biWidth, bmi.biHeight = w, -h        # 负高 = 自上而下
    bmi.biPlanes, bmi.biBitCount = 1, 32
    bmi.biSizeImage = len(buf)
    ppv = ctypes.c_void_p()
    hdc = user32.GetDC(0)
    dib = gdi32.CreateDIBSection(hdc, ctypes.byref(bmi), 0, ctypes.byref(ppv), None, 0)
    user32.ReleaseDC(0, hdc)
    ctypes.memmove(ppv, buf, len(buf))
    mask = gdi32.CreateBitmap(w, h, 1, 1, None)
    ii = ICONINFO()
    ii.fIcon, ii.hbmMask, ii.hbmColor = True, mask, dib
    hicon = user32.CreateIconIndirect(ctypes.byref(ii))
    gdi32.DeleteObject(mask)
    gdi32.DeleteObject(dib)
    return hicon


def _load_font(text, size):
    """为角标数字挑一个放得下的粗体字体"""
    d = ImageDraw.Draw(Image.new("RGBA", (4, 4)))
    names = ("arialbd.ttf", "arial.ttf", "segoeuib.ttf", "segoeui.ttf")
    sizes = [int(size * s) for s in (0.82, 0.7, 0.6, 0.5, 0.42)]
    for fs in sizes:
        for name in names:
            try:
                f = ImageFont.truetype(name, fs)
            except OSError:
                continue
            box = d.textbbox((0, 0), text, font=f)
            if box[2] - box[0] <= size - 1 and box[3] - box[1] <= size - 1:
                return f
    return ImageFont.load_default()


def render_badge_icon(text: str, color: tuple) -> Image.Image:
    """圆角纯色底 + 白色粗体数字"""
    size = max(16, min(32, user32.GetSystemMetrics(SM_CXSMICON)))
    img = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([0, 0, size - 1, size - 1], radius=max(3, size // 4),
                        fill=color + (240,))
    font = _load_font(text, size)
    box = d.textbbox((0, 0), text, font=font)
    d.text(((size - box[2] + box[0]) / 2 - box[0], (size - box[3] + box[1]) / 2 - box[1]),
           text, font=font, fill=(255, 255, 255, 255))
    return img


def pct_color(pct):
    if pct is None:
        return (248, 113, 113)           # 红：错误
    if pct >= 50:
        return (52, 211, 153)            # 绿
    if pct >= 20:
        return (251, 191, 36)            # 黄
    return (248, 113, 113)               # 红


# ----------------------------------------------------------------------------
# 设置持久化与开机自启
# ----------------------------------------------------------------------------
def settings_path():
    base = os.environ.get("APPDATA") or os.path.expanduser("~")
    d = os.path.join(base, "GLM-TrayBadge")
    os.makedirs(d, exist_ok=True)
    return os.path.join(d, "settings.json")


class Settings:
    def __init__(self):
        self.pinned = False
        try:
            with open(settings_path(), encoding="utf-8") as f:
                self.pinned = bool(json.load(f).get("pinned"))
        except (OSError, ValueError):
            pass

    def set_pinned(self, v):
        self.pinned = bool(v)
        try:
            with open(settings_path(), "w", encoding="utf-8") as f:
                json.dump({"pinned": self.pinned}, f)
        except OSError:
            pass


SETTINGS = Settings()


def _autostart_cmd():
    if getattr(sys, "frozen", False):
        return f'"{sys.executable}"'
    pythonw = os.path.join(os.path.dirname(sys.executable), "pythonw.exe")
    if not os.path.exists(pythonw):
        pythonw = sys.executable
    return f'"{pythonw}" "{os.path.abspath(sys.argv[0])}"'


def autostart_enabled():
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, AUTOSTART_KEY) as k:
            winreg.QueryValueEx(k, AUTOSTART_NAME)
            return True
    except OSError:
        return False


def set_autostart(on):
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, AUTOSTART_KEY,
                            0, winreg.KEY_SET_VALUE) as k:
            if on:
                winreg.SetValueEx(k, AUTOSTART_NAME, 0, winreg.REG_SZ, _autostart_cmd())
            else:
                winreg.DeleteValue(k, AUTOSTART_NAME)
        return True
    except OSError:
        return False


# ----------------------------------------------------------------------------
# 数据层
# ----------------------------------------------------------------------------
class NoPlanError(Exception):
    """账户暂无有效套餐（全部到期/未开通），服务器返回 3001 或空 balances"""
    pass


_BALANCE_RE = re.compile(r"billing/balance 请求完成 (\{.*\})")
_TS_RE = re.compile(r"^\[(\d{4}-\d{2}-\d{2}) (\d{2}:\d{2}:\d{2})[.\d]*\]")


def _log_dirs():
    env = os.environ.get(LOG_ENV)
    return ([env] if env else []) + LOG_DIR_CANDIDATES


def _parse_log_ts(d: str, t: str):
    try:
        return datetime.strptime(f"{d} {t}", "%Y-%m-%d %H:%M:%S")
    except ValueError:
        return None


def read_balance_from_log() -> dict:
    """解析 ZCode 桌面端日志里的 billing/balance 响应（客户端每 1~2 分钟刷新一次）。

    返回 {"items": [...], "data_ts": datetime, "plans_raw": [...]}
    """
    today = datetime.now().date()
    files = []
    for d in _log_dirs():
        if not os.path.isdir(d):
            continue
        for delta in (0, 1):        # 当天 + 昨天（凌晨跨天场景）
            p = os.path.join(d, f"{(today - timedelta(days=delta)).isoformat()}.log")
            if os.path.exists(p):
                files.append(p)
    best = None                   # (sort_ts, data)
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
                                {"balances": balances, "plans": (data.get("plans")
                                                                 or body.get("plans") or [])})
        except OSError:
            continue
    if best is None:
        raise RuntimeError("日志中暂无 balance 数据，请打开 ZCode 客户端并等待片刻")
    return {"data": best[1], "data_ts": best[0]}


def fetch_current_plans(origin: str) -> list:
    """调 billing/current（无需签名），拿套餐定义；失败返回 []"""
    try:
        req = urllib.request.Request(origin + "/api/v1/zcode-plan/billing/current",
                                     headers={"Accept": "application/json"})
        with urllib.request.urlopen(req, timeout=10) as r:
            body = json.loads(r.read().decode("utf-8"))
        data = body.get("data", body) if isinstance(body, dict) else {}
        return data.get("plans") or []
    except (OSError, ValueError):
        return []


def fetch_balance() -> dict:
    # 1) 余额数据：桌面日志（与客户端完全同步）
    log_result = read_balance_from_log()
    data = log_result["data"]
    plans_raw = list(data.get("plans") or [])

    # 2) 套餐信息：billing/current 补充（含 description / entitlements period）
    ent_period = {}
    for origin in ORIGIN_CANDIDATES:
        remote = fetch_current_plans(origin)
        if remote:
            for p in remote:
                if p not in plans_raw:
                    plans_raw.append(p)
                for ent in p.get("entitlements") or []:
                    ent_period[ent.get("entitlement_id")] = ent.get("period") or ""
            break

    plan_by_id = {p.get("plan_id"): p for p in plans_raw if isinstance(p, dict)}
    items = []
    for b in data.get("balances") or []:
        total = b.get("total_units") or 0
        remaining = b.get("remaining_units")
        if remaining is None:
            remaining = max(0, total - (b.get("used_units") or 0))
        plan = plan_by_id.get(b.get("plan_id"), {})
        period = ent_period.get(b.get("entitlement_id")) or b.get("period") or ""
        daily = bool(period == "daily" or
                     (b.get("period_start") and b.get("period_end") and
                      (b.get("period_end") - b.get("period_start")) <= 90000))
        items.append({
            "name": b.get("show_name") or "未知模型",
            "total": total,
            "used": b.get("used_units") or 0,
            "remaining": remaining,
            "pct": round(remaining / total * 100) if total else 0,
            "daily": daily,
            "plan_name": plan.get("name") or "",
            "expiry_ts": b.get("expires_at") or plan.get("ends_at"),
        })
    items.sort(key=lambda x: -x["total"])
    if not items:
        raise NoPlanError("暂无有效套餐（可能已全部到期）")

    plan_cards = [{
        "name": p.get("name") or "",
        "desc": p.get("description") or "",
        "status": p.get("status") or "",
        "ends_at": p.get("ends_at"),
    } for p in plans_raw if isinstance(p, dict)]

    # 角标口径：优先"一次性"大包（真实总余量），避免每日包耗尽/重置造成角标跳变
    candidates = [it for it in items
                  if BADGE_MODEL.lower() in it["name"].lower() and not it["daily"]]
    if not candidates:
        candidates = [it for it in items if BADGE_MODEL.lower() in it["name"].lower()]
    primary = candidates[0] if candidates else (items[0] if items else None)
    primary["data_ts"] = log_result["data_ts"]
    return {"items": items, "plans": plan_cards, "primary": primary}


def find_usage_db():
    for p in USAGE_DB_CANDIDATES:
        if os.path.exists(p):
            return p
    return None


def _open_ro(path):
    last = None
    for _ in range(3):
        try:
            return sqlite3.connect("file:" + path.replace("\\", "/") + "?mode=ro", uri=True)
        except sqlite3.Error as e:
            last = e
            time.sleep(0.3)
    raise last


def fetch_stats() -> dict:
    """聚合 ZCode CLI 本地用量库；失败时降级为 ok=False"""
    out = {"ok": False, "total": None, "peak": None, "longest_min": None,
           "streak": None, "daily": [], "by_model": []}
    path = find_usage_db()
    if not path:
        return out
    try:
        con = _open_ro(path)
        cur = con.cursor()
        cols = {r[1] for r in cur.execute("PRAGMA table_info(model_usage)")}
        tok = ("computed_total_tokens" if "computed_total_tokens" in cols
               else "(input_tokens + output_tokens)")
        out["total"] = cur.execute(f"SELECT SUM({tok}) FROM model_usage").fetchone()[0] or 0
        out["peak"] = cur.execute(
            f"SELECT SUM({tok}) FROM model_usage GROUP BY session_id "
            "ORDER BY 1 DESC LIMIT 1").fetchone()[0] or 0
        span = cur.execute(
            "SELECT MAX(COALESCE(completed_at, started_at + duration_ms)) - MIN(started_at) "
            "FROM model_usage GROUP BY session_id ORDER BY 1 DESC LIMIT 1").fetchone()
        out["longest_min"] = round((span[0] or 0) / 60000)
        dates = {r[0] for r in cur.execute(
            "SELECT DISTINCT date(started_at/1000,'unixepoch','localtime') FROM model_usage")}
        day = datetime.now().date()
        if day not in dates and day - timedelta(days=1) in dates:
            day -= timedelta(days=1)          # 今天还没用量，从昨天起算连续天数
        streak = 0
        while day in dates:
            streak += 1
            day -= timedelta(days=1)
        out["streak"] = streak
        daily = dict(cur.execute(
            f"SELECT date(started_at/1000,'unixepoch','localtime'), SUM({tok}) "
            "FROM model_usage GROUP BY 1").fetchall())
        today = datetime.now().date()
        out["daily"] = [((today - timedelta(days=i)).isoformat(),
                         daily.get((today - timedelta(days=i)).isoformat(), 0))
                        for i in range(6, -1, -1)]
        out["by_model"] = [(r[0], r[1] or 0, r[2] or 0) for r in cur.execute(
            f"SELECT model_id, SUM({tok}), COUNT(*) FROM model_usage "
            "GROUP BY model_id ORDER BY 2 DESC LIMIT 6")]
        out["ok"] = True
        con.close()
    except sqlite3.Error:
        pass
    return out


class AppState:
    """跨线程共享状态"""

    def __init__(self):
        self.lock = threading.Lock()
        self.version = 0            # 每次刷新自增，弹窗据此重建
        self.balance = None
        self.stats = None
        self.last_ok = None
        self.error = None
        self.auth_error = False
        self.no_plan = False

    def snapshot(self):
        with self.lock:
            return (self.version, self.balance, self.stats,
                    self.last_ok, self.error, self.auth_error, self.no_plan)


STATE = AppState()
EVENTS = queue.Queue()          # 托盘线程 -> 主线程：("click",x,y) / ("quit",)
WAKE = threading.Event()        # 主线程 -> 刷新线程：立即刷新


def refresh_once():
    try:
        bal = fetch_balance()
        stats = fetch_stats()
        with STATE.lock:
            STATE.balance, STATE.stats = bal, stats
            STATE.last_ok = datetime.now()
            STATE.error, STATE.auth_error, STATE.no_plan = None, False, False
            STATE.version += 1
        if "--selftest" in sys.argv:
            print("refresh ok:", bal["primary"]["name"], bal["primary"]["pct"], "%",
                  "| stats ok:", stats["ok"], flush=True)
    except NoPlanError as e:
        with STATE.lock:
            STATE.error, STATE.no_plan = str(e), True
            STATE.version += 1
        print("refresh no-plan:", e, flush=True)
    except Exception as e:
        with STATE.lock:
            STATE.error = str(e) or type(e).__name__
            STATE.version += 1
        print("refresh error:", type(e).__name__, e, flush=True)


def refresh_loop(tray):
    while True:
        refresh_once()
        tray.request_update()
        WAKE.wait(REFRESH_SECS)
        WAKE.clear()


# ----------------------------------------------------------------------------
# 托盘后端（独立线程 + 消息循环）
# ----------------------------------------------------------------------------
class TrayIcon:
    def __init__(self):
        self.hwnd = None
        self.hicon = None
        self._wndproc_ref = None     # 防 GC
        self._nid = None
        self.thread = threading.Thread(target=self._run, daemon=True)
        self.started = threading.Event()

    def _run(self):
        hinst = kernel32.GetModuleHandleW(None)
        wndproc = WNDPROC(self._proc)
        self._wndproc_ref = wndproc
        wc = WNDCLASSW()
        wc.lpfnWndProc = wndproc
        wc.lpszClassName = "GLMTrayBadgeWnd"
        wc.hInstance = hinst
        user32.RegisterClassW(ctypes.byref(wc))
        self.hwnd = user32.CreateWindowExW(
            0, wc.lpszClassName, "GLM Tray Badge", 0, 0, 0, 0, 0,
            None, None, hinst, None)
        self._apply_icon("…", (120, 130, 145), "GLM-5.3 配额 · 加载中")
        self.started.set()
        msg = MSG()
        while user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
            user32.TranslateMessage(ctypes.byref(msg))
            user32.DispatchMessageW(ctypes.byref(msg))

    def _proc(self, hwnd, uMsg, wParam, lParam):
        if uMsg == WM_APP_TRAY:
            if lParam == WM_LBUTTONUP:
                pt = POINT()
                user32.GetCursorPos(ctypes.byref(pt))
                EVENTS.put(("click", pt.x, pt.y))
            elif lParam == WM_RBUTTONUP:
                self._popup_menu()
            return 0
        if uMsg == WM_APP_UPDATE:
            self._refresh_icon_from_state()
            return 0
        if uMsg == WM_CLOSE:
            if self._nid is not None:
                shell32.Shell_NotifyIconW(NIM_DELETE, ctypes.byref(self._nid))
            user32.DestroyWindow(hwnd)
            return 0
        if uMsg == WM_DESTROY:
            kernel32.PostQuitMessage(0)
            return 0
        return user32.DefWindowProcW(hwnd, uMsg, wParam, lParam)

    def _popup_menu(self):
        menu = user32.CreatePopupMenu()
        user32.AppendMenuW(menu, MF_STRING, 1, "立即刷新")
        user32.AppendMenuW(menu, MF_SEPARATOR, 0, None)
        user32.AppendMenuW(menu, MF_STRING | (MF_CHECKED if autostart_enabled() else 0),
                           3, "随 Windows 启动")
        user32.AppendMenuW(menu, MF_STRING | (MF_CHECKED if SETTINGS.pinned else 0),
                           4, "固定显示额度窗口")
        user32.AppendMenuW(menu, MF_SEPARATOR, 0, None)
        user32.AppendMenuW(menu, MF_STRING, 2, "退出")
        pt = POINT()
        user32.GetCursorPos(ctypes.byref(pt))
        user32.SetForegroundWindow(self.hwnd)
        cmd = user32.TrackPopupMenu(
            menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY,
            pt.x, pt.y, 0, self.hwnd, None)
        user32.PostMessageW(self.hwnd, WM_NULL, 0, 0)
        user32.DestroyMenu(menu)
        if cmd == 1:
            WAKE.set()
        elif cmd == 2:
            EVENTS.put(("quit",))
        elif cmd == 3:
            set_autostart(not autostart_enabled())
        elif cmd == 4:
            SETTINGS.set_pinned(not SETTINGS.pinned)
            EVENTS.put(("pin",))

    def _apply_icon(self, text, color, tip):
        nid = NOTIFYICONDATAW()
        nid.cbSize = ctypes.sizeof(NOTIFYICONDATAW)
        nid.hWnd, nid.uID = self.hwnd, 1
        nid.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP
        nid.uCallbackMessage = WM_APP_TRAY
        new_icon = make_hicon(render_badge_icon(text, color))
        nid.hIcon = new_icon
        nid.szTip = tip[:127]
        if self._nid is None:
            for _ in range(3):        # explorer 未就绪时重试
                if shell32.Shell_NotifyIconW(NIM_ADD, ctypes.byref(nid)):
                    break
                time.sleep(0.3)
        else:
            shell32.Shell_NotifyIconW(NIM_MODIFY, ctypes.byref(nid))
        if self.hicon:
            user32.DestroyIcon(self.hicon)
        self.hicon, self._nid = new_icon, nid

    def _refresh_icon_from_state(self):
        ver, bal, stats, last_ok, err, auth_err, no_plan = STATE.snapshot()
        if no_plan and bal is None:
            self._apply_icon("?", (251, 191, 36),
                             "GLM-5.3 配额 · 暂无有效套餐（可能已到期）")
        elif auth_err or (err and bal is None):
            self._apply_icon("!", (248, 113, 113), "GLM-5.3 配额 · " + (err or "出错")[:80])
        elif bal and bal.get("primary"):
            p = bal["primary"]
            tip = f"{p['name']} 剩余 {p['pct']}% · {p['remaining']:,} / {p['total']:,}"
            data_ts = p.get("data_ts")
            if data_ts:
                tip += f" · 客户端 {data_ts:%H:%M} 刷新"
            elif err and last_ok:
                tip += " · 上次成功 " + last_ok.strftime("%H:%M")
            self._apply_icon(str(p["pct"]), pct_color(p["pct"]), tip)
        else:
            self._apply_icon("?", (251, 191, 36), "GLM-5.3 配额 · " + (err or "暂无数据")[:80])

    def request_update(self):
        if self.hwnd:
            user32.PostMessageW(self.hwnd, WM_APP_UPDATE, 0, 0)

    def shutdown(self):
        if self.hwnd:
            user32.PostMessageW(self.hwnd, WM_CLOSE, 0, 0)


# ----------------------------------------------------------------------------
# 弹窗面板（tkinter，主线程）
# ----------------------------------------------------------------------------
def fmt_cn(n):
    """401234 -> 40.1万"""
    if n is None:
        return "—"
    if n >= 1e8:
        return f"{n / 1e8:.1f}亿"
    if n >= 1e4:
        return f"{n / 1e4:.1f}万"
    return str(n)


def fmt_expiry(ts):
    if not ts:
        return ""
    t = datetime.fromtimestamp(ts)
    return f"{t.month}月{t.day}日 {t:%H:%M}"


def hex2rgb(h):
    return tuple(int(h[i:i + 2], 16) for i in (1, 3, 5))


class Popup:
    W = 520

    def __init__(self, root):
        self.root = root
        self.win = None
        self._ver = -1
        self._x = None            # 记录位置，数据刷新后重建时保持
        self._bottom = None
        self._closed_at = 0.0

    def toggle(self, x=None, y=None):
        if self.win is not None:
            self.close()
        elif time.time() - self._closed_at > 0.35:   # 忽略失焦自动关闭后的这次点击
            self.show(x, y)

    def close(self):
        if self.win is not None:
            self._closed_at = time.time()
            self.win.destroy()
            self.win = None

    def show(self, x=None, y=None):
        self._ver = STATE.snapshot()[0]
        self.win = w = tk.Toplevel(self.root)
        w.overrideredirect(True)
        w.attributes("-topmost", True)
        w.configure(bg=C_BG)
        outer = tk.Frame(w, bg=C_BG, padx=14, pady=12)
        outer.pack(fill="both", expand=True)
        self._build(outer)
        self._place(x, y)
        w.bind("<Escape>", lambda e: self.close())
        w.bind("<FocusOut>", lambda e: None if SETTINGS.pinned else self.close())
        w.focus_force()
        self.root.after(1500, self._poll)

    def _place(self, x=None, y=None):
        w = self.win
        w.update_idletasks()
        h = w.winfo_reqheight()
        wa = RECT()
        user32.SystemParametersInfoW(SPI_GETWORKAREA, 0, ctypes.byref(wa), 0)
        if x is None:                                   # 自检/默认：右下角
            x = wa.right - self.W - 12
            y = wa.bottom - h - 12
        else:
            x = min(max(x - self.W // 2, wa.left + 8), wa.right - self.W - 8)
            y = y - h - 14
            if y < wa.top + 8:
                y = wa.bottom - h - 12
        self._x, self._bottom = x, y + h
        w.geometry(f"{self.W}x{h}+{x}+{y}")

    def _rebuild(self):
        """数据或设置变化后整体重建，保持底部锚点位置"""
        if self.win is None:
            return
        for child in self.win.winfo_children():
            child.destroy()
        outer = tk.Frame(self.win, bg=C_BG, padx=14, pady=12)
        outer.pack(fill="both", expand=True)
        self._build(outer)
        self.win.update_idletasks()
        h = self.win.winfo_reqheight()
        self.win.geometry(f"{self.W}x{h}+{self._x}+{self._bottom - h}")

    def _poll(self):
        if self.win is None:
            return
        ver = STATE.snapshot()[0]
        if ver != self._ver:                            # 数据更新 -> 整体重建
            self._ver = ver
            self._rebuild()
        self.root.after(1500, self._poll)

    # ---- 界面 ------------------------------------------------------------
    def _build(self, parent):
        ver, bal, stats, last_ok, err, auth_err, no_plan = STATE.snapshot()

        head = tk.Frame(parent, bg=C_BG)
        head.pack(fill="x")
        tk.Label(head, text="GLM 配额助手", font=(FONT, 13, "bold"),
                 bg=C_BG, fg=C_TEXT).pack(side="left")
        ts = "—" if last_ok is None else last_ok.strftime("%H:%M:%S")
        tk.Label(head, text=f"更新于 {ts}", font=(FONT, 8),
                 bg=C_BG, fg=C_SUB).pack(side="right")
        btn = tk.Label(head, text="刷新", font=(FONT, 9, "bold"),
                       bg=C_BG, fg=C_ACCENT, cursor="hand2")
        btn.pack(side="right", padx=(0, 10))
        btn.bind("<Button-1>", lambda e: WAKE.set())

        def toggle_pin(_e=None):
            SETTINGS.set_pinned(not SETTINGS.pinned)
            self._rebuild()

        pin = tk.Label(head, text="已固定 📌" if SETTINGS.pinned else "固定 📌",
                       font=(FONT, 9, "bold"), bg=C_BG,
                       fg=C_ACCENT if SETTINGS.pinned else C_SUB, cursor="hand2")
        pin.pack(side="right", padx=(0, 0))
        pin.bind("<Button-1>", toggle_pin)

        if no_plan and bal is None:
            tk.Label(parent, text="⏳ " + (err or "暂无有效套餐"), font=(FONT, 11, "bold"),
                     bg=C_BG, fg=C_AMBER, wraplength=self.W - 60,
                     justify="left").pack(anchor="w", pady=(12, 2))
            tk.Label(parent, text="账户下没有正在生效的套餐（之前的 ZCode 套餐已到期）。\n"
                                  "在 ZCode 客户端开通或续费套餐后，角标与面板会自动恢复。",
                     font=(FONT, 8), bg=C_BG, fg=C_SUB, wraplength=self.W - 60,
                     justify="left").pack(anchor="w")
            self._stats_block(parent, stats)
            return
        if auth_err or (err and bal is None):
            tk.Label(parent, text="⚠ " + (err or "数据不可用"), font=(FONT, 10, "bold"),
                     bg=C_BG, fg=C_RED, wraplength=self.W - 60,
                     justify="left").pack(anchor="w", pady=(12, 2))
            tk.Label(parent, text="请打开 ZCode 客户端确认登录状态，修复后会自动恢复。",
                     font=(FONT, 8), bg=C_BG, fg=C_SUB, wraplength=self.W - 60,
                     justify="left").pack(anchor="w")
            return
        if err:
            tk.Label(parent, text="⚠ " + err + "（显示上次成功数据）", font=(FONT, 8),
                     bg=C_BG, fg=C_AMBER, wraplength=self.W - 60,
                     justify="left").pack(anchor="w", pady=(6, 0))
        if not bal:
            tk.Label(parent, text="加载中…", font=(FONT, 10),
                     bg=C_BG, fg=C_SUB).pack(anchor="w", pady=12)
            return

        data_ts = bal["primary"].get("data_ts")
        if data_ts:
            tk.Label(parent, text=f"数据来自 ZCode 客户端日志（客户端 {data_ts:%H:%M} 刷新）",
                     font=(FONT, 8), bg=C_BG, fg=C_SUB).pack(anchor="w", pady=(2, 0))

        self._section(parent, "今日余额")
        for it in bal["items"]:
            self._balance_card(parent, it)

        if bal["plans"]:
            self._section(parent, "活动")
            for p in bal["plans"]:
                self._plan_card(parent, p)

        self._stats_block(parent, stats)

    def _stats_block(self, parent, stats):
        self._section(parent, "用量统计")
        grid = tk.Frame(parent, bg=C_BG)
        grid.pack(fill="x", pady=(2, 0))
        ok = stats and stats["ok"]
        cards = [
            ("累计 Token 数", fmt_cn(stats["total"]) if ok else "—"),
            ("峰值 Token 数", fmt_cn(stats["peak"]) if ok else "—"),
            ("最长会话时长", f"{stats['longest_min']} 分钟" if ok else "—"),
            ("连续使用天数", f"{stats['streak']} 天" if ok else "—"),
        ]
        for i, (label, value) in enumerate(cards):
            r, c = divmod(i, 2)
            cell = tk.Frame(grid, bg=C_CARD, padx=12, pady=9)
            cell.grid(row=r, column=c, sticky="nsew",
                      padx=(0 if c == 0 else 6, 0), pady=(0 if r == 0 else 6, 0))
            grid.columnconfigure(0, weight=1)
            grid.columnconfigure(1, weight=1)
            tk.Label(cell, text=value, font=(FONT, 13, "bold"),
                     bg=C_CARD, fg=C_TEXT).pack(anchor="w")
            tk.Label(cell, text=label, font=(FONT, 8),
                     bg=C_CARD, fg=C_SUB).pack(anchor="w")

        if ok and stats["daily"]:
            self._section(parent, "每日 Token 趋势")
            self._trend(parent, stats["daily"])

        if ok and stats["by_model"]:
            self._section(parent, "模型用量（累计消耗）")
            total = sum(r[1] for r in stats["by_model"]) or 1
            for name, tokens, cnt in stats["by_model"]:
                self._model_row(parent, name, tokens, tokens / total)

    def _section(self, parent, title):
        bar = tk.Frame(parent, bg=C_BG)
        bar.pack(fill="x", pady=(14, 5))
        tk.Frame(bar, bg=C_ACCENT, width=3, height=12).pack(side="left", padx=(0, 6))
        tk.Label(bar, text=title, font=(FONT, 10, "bold"),
                 bg=C_BG, fg=C_TEXT).pack(side="left")

    def _balance_card(self, parent, it):
        card = tk.Frame(parent, bg=C_CARD, padx=12, pady=9)
        card.pack(fill="x", pady=(0, 6))
        top = tk.Frame(card, bg=C_CARD)
        top.pack(fill="x")
        tk.Label(top, text=f"{it['name']}  ·  {'每日额度' if it['daily'] else '一次性额度'}",
                 font=(FONT, 9, "bold"), bg=C_CARD, fg=C_TEXT).pack(side="left")
        if it["expiry_ts"]:
            hint = (fmt_expiry(it["expiry_ts"]) + " 重置") if it["daily"] \
                else ("到期 " + fmt_expiry(it["expiry_ts"]))
            tk.Label(top, text=hint, font=(FONT, 8),
                     bg=C_CARD, fg=C_SUB).pack(side="right")
        color = C_GREEN if it["pct"] >= 50 else C_AMBER if it["pct"] >= 20 else C_RED
        mid = tk.Frame(card, bg=C_CARD)
        mid.pack(fill="x", pady=(6, 5))
        tk.Label(mid, text=f"{it['pct']}%", font=(FONT, 16, "bold"),
                 bg=C_CARD, fg=color).pack(side="left")
        tk.Label(mid, text=f"剩余 {it['remaining']:,} / {it['total']:,}",
                 font=(FONT, 9), bg=C_CARD, fg=C_SUB).pack(side="right", pady=(4, 0))
        track = tk.Frame(card, bg=C_CARD2, height=6)
        track.pack(fill="x")
        track.pack_propagate(False)
        tk.Frame(track, bg=color).place(
            x=0, y=0, relheight=1, relwidth=min(1.0, it["pct"] / 100))

    def _plan_card(self, parent, p):
        card = tk.Frame(parent, bg=C_CARD, padx=12, pady=9)
        card.pack(fill="x", pady=(0, 6))
        top = tk.Frame(card, bg=C_CARD)
        top.pack(fill="x")
        tk.Label(top, text=p["name"] or "活动", font=(FONT, 9, "bold"),
                 bg=C_CARD, fg=C_TEXT).pack(side="left")
        active = p["status"] == "active"
        tk.Label(top, text="进行中" if active else (p["status"] or "—"), font=(FONT, 8),
                 bg=C_CARD, fg=C_GREEN if active else C_SUB).pack(side="right")
        sub = p["desc"] or ""
        if p["ends_at"]:
            sub = (sub + "　" if sub else "") + "到期 " + fmt_expiry(p["ends_at"])
        if sub:
            tk.Label(card, text=sub, font=(FONT, 8),
                     bg=C_CARD, fg=C_SUB).pack(anchor="w", pady=(3, 0))

    def _trend(self, parent, daily):
        content = self.W - 28          # 外层 padx=14*2
        cv = tk.Canvas(parent, bg=C_CARD, height=92, highlightthickness=0)
        cv.pack(fill="x", pady=(0, 6))
        n = len(daily)
        mx = max((v for _, v in daily), default=0) or 1
        usable = content - 24
        bw = usable / n - 6
        for i, (d, v) in enumerate(daily):
            bh = max(2, round(v / mx * 54))
            x0 = 12 + i * usable / n
            cv.create_rectangle(x0, 72 - bh, x0 + bw, 72, fill="#3b6fd4", outline="")
            if v:
                cv.create_text(x0 + bw / 2, 72 - bh - 8, text=fmt_cn(v),
                               fill=C_SUB, font=(FONT, 7))
            dt = datetime.fromisoformat(d)
            cv.create_text(x0 + bw / 2, 82, text=f"{dt.month}/{dt.day}",
                           fill=C_SUB, font=(FONT, 7))

    def _model_row(self, parent, name, tokens, share):
        row = tk.Frame(parent, bg=C_BG)
        row.pack(fill="x", pady=2)
        tk.Label(row, text=name, font=(FONT, 9), bg=C_BG, fg=C_TEXT,
                 width=14, anchor="w").pack(side="left")
        tk.Label(row, text=f"已用 {fmt_cn(tokens)} · 占比 {share * 100:.0f}%", font=(FONT, 8),
                 bg=C_BG, fg=C_SUB, width=16, anchor="e").pack(side="right")
        track = tk.Frame(row, bg=C_CARD2, height=10)
        track.pack(side="left", fill="x", expand=True, padx=(4, 8))
        track.pack_propagate(False)
        tk.Frame(track, bg=C_ACCENT).place(
            x=0, y=0, relheight=1, relwidth=min(1.0, max(0.01, share)))


# ----------------------------------------------------------------------------
# 主入口
# ----------------------------------------------------------------------------
def main():
    try:
        ctypes.windll.shcore.SetProcessDpiAwareness(1)   # 高 DPI 更清晰
    except Exception:
        user32.SetProcessDPIAware()

    kernel32.CreateMutexW(None, False, "Global\\GLMTrayBadge_Mutex")
    if kernel32.GetLastError() == ERROR_ALREADY_EXISTS:
        user32.MessageBoxW(0, "GLM 配额助手已在运行（见右下角托盘）。", "GLM 配额助手", 0x40)
        return

    root = tk.Tk()
    root.withdraw()
    root.title("GLM 配额助手")

    tray = TrayIcon()
    tray.thread.start()
    tray.started.wait(5)
    if tray.hwnd is None:
        user32.MessageBoxW(0, "托盘初始化失败。", "GLM 配额助手", 0x10)
        return

    threading.Thread(target=refresh_loop, args=(tray,), daemon=True).start()
    popup = Popup(root)

    def poll_events():
        try:
            while True:
                ev = EVENTS.get_nowait()
                if ev[0] == "click":
                    popup.toggle(ev[1], ev[2])
                elif ev[0] == "pin":
                    if SETTINGS.pinned and popup.win is None and STATE.snapshot()[0] > 0:
                        popup.show()
                    else:
                        popup._rebuild()
                elif ev[0] == "quit":
                    tray.shutdown()
                    root.after(200, root.destroy)
                    return
        except queue.Empty:
            pass
        root.after(80, poll_events)

    root.after(80, poll_events)

    def auto_show_if_pinned():        # 上次启用了"固定显示"，启动后自动弹出
        if SETTINGS.pinned and popup.win is None:
            if STATE.snapshot()[0] > 0:
                popup.show()
            else:
                root.after(500, auto_show_if_pinned)

    root.after(500, auto_show_if_pinned)
    if "--selftest" in sys.argv:      # 自检：首次刷新完成（成功或失败）后自动弹出
        def wait_show():
            if STATE.snapshot()[0] > 0:
                popup.show()
            else:
                root.after(300, wait_show)
        root.after(300, wait_show)
    root.mainloop()
    tray.shutdown()


if __name__ == "__main__":
    main()
