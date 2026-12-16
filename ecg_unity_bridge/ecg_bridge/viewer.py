"""即時 ECG 波形視窗：確認真的收到心電訊號、R 波偵測是否抓對。

run.py 收到第一批樣本時自動開啟 (bridge_config.json 的 "viewer": false 或 --no-viewer 關閉)：
    python -m ecg_bridge.viewer --fs 1000 --source serial [--rail-min 0.01 --rail-max 4.99]

橋接程式 (ViewerLink) 從標準輸入一行一行送資料給這個視窗：
    S <起始樣本編號> <v1> <v2> ...     原始樣本 (伏特)
    B <R 波樣本編號> <bpm 或 0>         偵測到的一拍
    T <狀態> <valid 0/1> <bpm>          偵測器狀態 (每 0.5 秒)
橋接程式結束時標準輸入關閉，視窗顯示「已停止」後自動關閉。
關閉這個視窗不影響橋接程式與遊戲。

只用 Python 標準函式庫 (tkinter)。
"""
from __future__ import annotations

import argparse
from collections import deque
import math
import os
from pathlib import Path
import queue
import subprocess
import sys
import threading
import time

ROOT = Path(__file__).resolve().parent.parent

STATE_TEXT = {
    "tracking": ("追蹤中", "#70ff90"),
    "warmup": ("暖機中", "#9fb6c8"),
    "waiting_for_beat": ("等待心跳", "#ffb060"),
    "no_recent_beat": ("一段時間沒有偵測到心跳", "#ffb060"),
    "interference": ("干擾太大", "#ff7070"),
    "invalid_or_clipped": ("訊號截波或數值無效", "#ff7070"),
    "voltage_step": ("電壓突變（電極移動？）", "#ffb060"),
    "data_gap": ("資料中斷", "#ff7070"),
    "backlog_discarded": ("資料積壓，已丟棄", "#ff7070"),
    "read_stall": ("讀取停頓", "#ff7070"),
    "processing_stall": ("處理延遲", "#ff7070"),
    "no_data": ("沒有收到資料", "#ff7070"),
    "error": ("錯誤", "#ff7070"),
    "stopped": ("已停止", "#9fb6c8"),
}


# ------------------------------------------------------------------ 資料 (不含畫面，可單獨測試)

class ViewerState:
    """最近 `seconds` 秒的樣本、R 波與狀態。feed() 在讀取執行緒呼叫，其餘在畫面執行緒。"""

    def __init__(self, fs, seconds=5.0, rail=None):
        self.fs, self.seconds, self.rail = float(fs), float(seconds), rail
        self.lock = threading.Lock()
        self.values = deque(maxlen=max(16, int(self.fs * self.seconds)))
        self.last_index = None          # 最後一個樣本的編號
        self.beats = deque(maxlen=64)   # (R 波樣本編號, bpm)
        self.state, self.valid, self.bpm = "warmup", False, 0.0
        self.last_data = None           # time.monotonic() of the last S line
        self.last_beat = None           # time.monotonic() of the last B line
        self.ended = False
        self.arrivals = deque()         # (time, 樣本數)：計算實際收到的速率

    def feed(self, line, now=None):
        now = time.monotonic() if now is None else now
        parts = line.split()
        if not parts:
            return
        kind = parts[0]
        try:
            if kind == "S" and len(parts) >= 3:
                start = int(parts[1])
                values = [float(v) for v in parts[2:]]
                with self.lock:
                    if self.last_index is not None and start != self.last_index + 1:
                        self.values.append(math.nan)          # 中斷處斷開，不畫成直線
                    self.values.extend(values)
                    self.last_index = start + len(values) - 1
                    self.last_data = now
                    self.arrivals.append((now, len(values)))
                    while self.arrivals and now - self.arrivals[0][0] > 2.0:
                        self.arrivals.popleft()
            elif kind == "B" and len(parts) >= 3:
                with self.lock:
                    self.beats.append((int(parts[1]), float(parts[2])))
                    self.last_beat = now
            elif kind == "T" and len(parts) >= 4:
                with self.lock:
                    self.state, self.valid, self.bpm = parts[1], parts[2] == "1", float(parts[3])
        except ValueError:
            pass                                               # 壞掉的一行：略過

    def rate(self, now=None):
        """最近 2 秒實際收到的樣本速率 (Hz)；資料不夠時 None。"""
        now = time.monotonic() if now is None else now
        with self.lock:
            recent = [(t, n) for t, n in self.arrivals if now - t <= 2.0]
        if len(recent) < 2:
            return None
        span = max(now - recent[0][0], 1e-3)
        return sum(n for _, n in recent[1:]) / span

    def snapshot(self):
        with self.lock:
            return list(self.values), self.last_index, list(self.beats), (
                self.state, self.valid, self.bpm, self.last_data, self.last_beat, self.ended)

    def hints(self, values, now=None):
        """畫面上的檢查提示 (由重要到次要)。"""
        now = time.monotonic() if now is None else now
        out = []
        if self.last_data is None:
            return ["等待第一筆資料…"]
        if now - self.last_data > 1.0:
            out.append("超過 1 秒沒有收到資料：檢查 Arduino 是否還在送、USB 是否鬆脫")
        recent = [v for v in values[-int(self.fs * 2):] if not math.isnan(v)]
        if recent:
            span = max(recent) - min(recent)
            if span < 0.01:
                out.append(f"訊號幾乎是平的（2 秒內只變化 {span * 1000:.1f} mV）：檢查電極與 A0 接線")
            if self.rail and (min(recent) <= self.rail[0] or max(recent) >= self.rail[1]):
                out.append("訊號撞到 ADC 上 / 下限（截波）：降低放大倍率或調整基線")
        return out


def waveform_points(values, last_index, width, height, lo, hi, fs, seconds):
    """畫面上的折線：每個像素欄取該欄樣本的最小與最大值，避免縮小時漏掉 R 波尖峰。
    回傳多段 [(x, y), ...] (遇到 NaN 斷開)。最新的樣本在最右邊。"""
    if not values or last_index is None or width < 2 or hi <= lo:
        return []
    per_col = fs * seconds / width            # 每個像素欄有幾個樣本
    n = len(values)
    segments, current = [], []

    def y_of(v):
        return height - (v - lo) / (hi - lo) * height

    for col in range(width):
        # 第 col 欄涵蓋的樣本範圍 (以 values 的索引計)
        a = n - int(round((width - col) * per_col))
        b = n - int(round((width - col - 1) * per_col))
        a, b = max(a, 0), min(b, n)
        if b <= a:
            continue
        chunk = values[a:b]
        if any(math.isnan(v) for v in chunk):
            if current:
                segments.append(current)
            current = []
            continue
        current.append((col, y_of(max(chunk))))
        if len(chunk) > 1:
            current.append((col, y_of(min(chunk))))
    if current:
        segments.append(current)
    return segments


# ------------------------------------------------------------------ 畫面

def run_window(state: ViewerState, source: str, seconds: float, root):
    import tkinter as tk

    root.title("ECG 即時波形")
    root.configure(bg="#101418")
    W, H = 780, 260
    try:
        sw, sh = root.winfo_screenwidth(), root.winfo_screenheight()
        # 只指定位置 (螢幕右下)，大小依內容 (模擬訊號時多一行警示)
        root.geometry(f"+{max(0, sw - W - 60)}+{max(0, sh - H - 260)}")
    except tk.TclError:
        pass
    font = "Microsoft JhengHei" if os.name == "nt" else "TkDefaultFont"

    top = tk.Frame(root, bg="#101418")
    top.pack(fill="x", padx=10, pady=(8, 0))
    heart = tk.Label(top, text="♥", fg="#ff4050", bg="#101418", font=(font, 30))
    heart.pack(side="left")
    bpm_label = tk.Label(top, text="--", fg="white", bg="#101418", font=(font, 34, "bold"), width=3,
                         anchor="e")
    bpm_label.pack(side="left")
    tk.Label(top, text="BPM", fg="#9fb6c8", bg="#101418", font=(font, 13)).pack(side="left", padx=(4, 16))
    state_label = tk.Label(top, text="", fg="white", bg="#101418", font=(font, 15, "bold"))
    state_label.pack(side="left")
    topmost = tk.BooleanVar(value=False)
    tk.Checkbutton(top, text="視窗置頂", variable=topmost, fg="#9fb6c8", bg="#101418",
                   selectcolor="#101418", activebackground="#101418",
                   command=lambda: root.attributes("-topmost", topmost.get())).pack(side="right")
    info_label = tk.Label(root, text="", fg="#9fb6c8", bg="#101418", font=(font, 11), anchor="w")
    info_label.pack(fill="x", padx=12)
    if source == "simulate":
        tk.Label(root, text="⚠ 模擬訊號：程式產生的假心電，不是電極量到的。"
                            "要用 Arduino，把 bridge_config.json 的 \"source\" 改成 \"serial\"",
                 fg="#101418", bg="#ffb060", font=(font, 11, "bold"), anchor="w", justify="left",
                 wraplength=W).pack(fill="x", padx=10, pady=(2, 0))

    canvas = tk.Canvas(root, width=W, height=H, bg="#05080a", highlightthickness=0)
    canvas.pack(padx=10, pady=4)
    hint_label = tk.Label(root, text="", fg="#ffb060", bg="#101418", font=(font, 12), anchor="w",
                          justify="left")
    hint_label.pack(fill="x", padx=12, pady=(0, 8))

    for s in range(1, int(seconds)):                 # 每秒一條格線
        x = W - s * W / seconds
        canvas.create_line(x, 0, x, H, fill="#18242c")
    canvas.create_text(W - 4, H - 4, text="0 s", fill="#4a5a66", anchor="se")
    canvas.create_text(4, H - 4, text=f"-{seconds:g} s", fill="#4a5a66", anchor="sw")
    scale = {"lo": None, "hi": None}

    def frame():
        now = time.monotonic()
        values, last_index, beats, (st, valid, bpm, last_data, last_beat, ended) = state.snapshot()

        canvas.delete("dyn")
        finite = [v for v in values if not math.isnan(v)]
        if finite:
            lo, hi = min(finite), max(finite)
            pad = max((hi - lo) * 0.12, 0.02)
            lo, hi = lo - pad, hi + pad
            # 縱軸平滑縮放，避免每一幀跳動
            if scale["lo"] is None:
                scale["lo"], scale["hi"] = lo, hi
            else:
                k = 0.15
                scale["lo"] += (lo - scale["lo"]) * (k if lo > scale["lo"] else 1.0)
                scale["hi"] += (hi - scale["hi"]) * (k if hi < scale["hi"] else 1.0)
            lo, hi = scale["lo"], scale["hi"]
            for seg in waveform_points(values, last_index, W, H, lo, hi, state.fs, seconds):
                if len(seg) >= 2:
                    canvas.create_line(*[c for p in seg for c in p], fill="#5cff8a", width=1.5, tags="dyn")
            if state.rail:
                for r in state.rail:
                    if lo < r < hi:
                        y = H - (r - lo) / (hi - lo) * H
                        canvas.create_line(0, y, W, y, fill="#7a2a2a", dash=(4, 4), tags="dyn")
            canvas.create_text(6, 6, text=f"{hi:.2f} V", fill="#4a5a66", anchor="nw", tags="dyn")
            canvas.create_text(6, H - 20, text=f"{lo:.2f} V", fill="#4a5a66", anchor="sw", tags="dyn")
            # R 波位置
            for r_index, _ in beats:
                age = (last_index - r_index) / state.fs
                if 0 <= age <= seconds:
                    x = W - age / seconds * W
                    canvas.create_line(x, 14, x, H, fill="#5a2028", tags="dyn")
                    canvas.create_polygon(x - 6, 2, x + 6, 2, x, 13, fill="#ff4050", tags="dyn")

        shown = bpm if valid and bpm > 0 else (beats[-1][1] if beats and beats[-1][1] > 0 and st == "tracking" else 0)
        bpm_label.config(text=f"{shown:.0f}" if shown > 0 else "--")
        pulse = last_beat is not None and now - last_beat < 0.15
        heart.config(fg="#ff6070" if pulse else "#7a2830", font=(font, 34 if pulse else 30))
        text, color = STATE_TEXT.get(st, (st, "white"))
        if ended:
            text, color = "橋接程式已結束", "#9fb6c8"
        state_label.config(text=text, fg=color)
        rate = state.rate(now)
        info_label.config(text=(f"來源 {source}　設定取樣率 {state.fs:g} Hz　實際收到 "
                                + (f"{rate:.0f} Hz" if rate else "--")
                                + "　紅色標記 = 偵測到的 R 波"))
        hint_label.config(text="\n".join(state.hints(values, now)))
        if ended:
            root.after(2500, root.destroy)
            return
        root.after(40, frame)

    root.after(40, frame)
    root.mainloop()


def read_stdin(state: ViewerState, stream):
    for raw in stream:
        state.feed(raw.decode("utf-8", "replace"))
    with state.lock:
        state.ended = True


def main(argv=None):
    p = argparse.ArgumentParser(description="ECG 即時波形視窗 (由 run.py 自動開啟)")
    p.add_argument("--fs", type=float, required=True)
    p.add_argument("--source", default="")
    p.add_argument("--seconds", type=float, default=5.0)
    p.add_argument("--rail-min", type=float)
    p.add_argument("--rail-max", type=float)
    args = p.parse_args(argv)
    rail = (args.rail_min, args.rail_max) if args.rail_min is not None and args.rail_max is not None else None
    state = ViewerState(args.fs, args.seconds, rail)
    try:
        import tkinter as tk
        root = tk.Tk()
    except Exception as exc:                       # 沒有 tkinter、沒有螢幕
        print(f"無法開啟波形視窗：{exc}（Python 需要安裝 tcl/tk，Windows 官方安裝程式預設會裝）",
              file=sys.stderr, flush=True)
        return 2
    threading.Thread(target=read_stdin, args=(state, sys.stdin.buffer), daemon=True).start()
    run_window(state, args.source, args.seconds, root)
    # 讀取標準輸入的執行緒可能還卡在讀取；直接結束，避免直譯器收尾時等它
    sys.stdout.flush()
    sys.stderr.flush()
    os._exit(0)


# ------------------------------------------------------------------ 橋接程式端

class ViewerLink:
    """在 run.py 裡：收到第一批樣本時開啟波形視窗，並把樣本、R 波與狀態送過去。

    送資料用背景執行緒與有上限的佇列：視窗卡住或被關掉時只丟掉要畫的資料，
    不會拖慢送給遊戲的心跳。"""

    def __init__(self, fs, source_name, rail=None, seconds=5.0, log_path=None, popen=None,
                 report=print):
        self.fs, self.source_name, self.rail, self.seconds = fs, source_name, rail, seconds
        self.log_path = Path(log_path) if log_path else ROOT / "outputs" / "ecg_viewer.log"
        self.popen = popen or subprocess.Popen
        self.report = report
        self.proc = None
        self.queue = queue.Queue(maxsize=600)
        self.thread = None
        self.failed = False             # 開不起來或被關掉：之後不再送
        self.reported = False           # 視窗結束的原因已印出
        self.dropped = 0
        self.next_check = 0.0

    def command(self):
        cmd = [sys.executable, "-m", "ecg_bridge.viewer", "--fs", f"{self.fs:g}",
               "--source", self.source_name, "--seconds", f"{self.seconds:g}"]
        if self.rail:
            cmd += ["--rail-min", f"{self.rail[0]:g}", "--rail-max", f"{self.rail[1]:g}"]
        return cmd

    def start(self):
        try:
            self.log_path.parent.mkdir(parents=True, exist_ok=True)
            log = open(self.log_path, "wb")
            flags = getattr(subprocess, "CREATE_NO_WINDOW", 0) if os.name == "nt" else 0
            self.proc = self.popen(self.command(), stdin=subprocess.PIPE, stdout=log, stderr=log,
                                   cwd=str(ROOT), creationflags=flags)
            log.close()
        except OSError as exc:
            self.failed = True
            self.report(f"[波形視窗] 無法開啟：{exc}")
            return
        self.thread = threading.Thread(target=self._writer, daemon=True)
        self.thread.start()
        self.report("[波形視窗] 已開啟 (關閉它不影響遊戲；bridge_config.json 設 \"viewer\": false 可停用)")

    def _writer(self):
        stdin = self.proc.stdin
        while True:
            item = self.queue.get()
            if item is None:
                break
            chunks = [item]
            while True:                                   # 一次寫完佇列裡現有的
                try:
                    more = self.queue.get_nowait()
                except queue.Empty:
                    break
                if more is None:
                    self.queue.put(None)
                    break
                chunks.append(more)
            try:
                stdin.write("".join(chunks).encode("utf-8"))
                stdin.flush()
            except (OSError, ValueError):
                self.failed = True                        # 視窗被關掉
                break
        try:
            stdin.close()
        except (OSError, ValueError):
            pass

    def _send(self, line):
        if self.failed:
            return
        if self.proc is None:
            self.start()
            if self.failed:
                return
        try:
            self.queue.put_nowait(line)
        except queue.Full:
            self.dropped += 1

    def _check(self, force=False):
        """視窗程式結束了就說明原因 (只說一次)。送資料的執行緒可能先遇到管線斷掉，
        所以不看 self.failed，只看是否已經說明過。"""
        now = time.monotonic()
        if self.proc is None or self.reported or (now < self.next_check and not force):
            return
        self.next_check = now + 1.0
        code = self.proc.poll()
        if code is not None:
            self.failed = self.reported = True
            if code == 0:
                self.report("[波形視窗] 已關閉 (遊戲與心跳不受影響)")
            else:
                self.report(f"[波形視窗] 無法顯示 (結束代碼 {code})，原因見 {self.log_path}")

    # ---- 由 BridgeEngine 呼叫 ----
    def batch(self, batch):
        if not batch.samples:
            return
        if self.proc is not None:
            self._check()
        self._send("S %d %s\n" % (batch.start_index, " ".join("%.4f" % v for v in batch.samples)))

    def packet(self, packet):
        if self.proc is None:
            return                                        # 還沒有樣本就不開視窗
        if packet.get("type") == "heartbeat":
            self._send("B %d %.1f\n" % (packet["r_sample_index"],
                                        packet["bpm"] if packet.get("rr_valid") else 0.0))
        elif packet.get("type") == "status":
            self._send("T %s %d %.1f\n" % (packet.get("state", "?"), 1 if packet.get("valid") else 0,
                                           packet.get("bpm", 0.0) or 0.0))

    def close(self, wait=2.0):
        if self.proc is None:
            return
        try:
            self.queue.put_nowait(None)
        except queue.Full:
            pass
        if self.thread:
            self.thread.join(wait)
        self._check(force=True)


if __name__ == "__main__":
    sys.exit(main())
