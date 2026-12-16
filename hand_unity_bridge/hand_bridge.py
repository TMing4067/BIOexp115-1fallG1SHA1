"""Webcam Hand Tracking (MediaPipe) -> Unity BCI Darts (UDP 127.0.0.1:5005).

參考 Hand_Tracking/hand_tracking_test.py 的邏輯：
  - 使用 MediaPipe HandLandmarker (RunningMode.VIDEO, num_hands=1)
  - 鏡頭畫面水平鏡像 (cv2.flip(frame, 1))
  - 追蹤食指指尖 Landmark 8 的正規化座標 (0..1，左上原點)
  - 指數移動平均平滑 (EMA, alpha=0.35，按 s 切換開關)
  - 即時透過 UDP 送出:
      gaze <x> <y>     食指瞄準座標 (0..1，左上原點，直接對應 Unity 準心)
      hand <status>    每 0.25s 回報狀態 (tracking / no_hand / searching / stopped)
                       Unity 收到後會自動將 [7] 瞄準來源切換為外部 UDP

使用方式：
    python hand_bridge.py                    # 預設開 0 號攝影機 + 預覽視窗 + 送 UDP 5005
    python hand_bridge.py --camera 1         # 指定其他攝影機編號
    python hand_bridge.py --margin 0.12      # 縮小有效移動範圍 (邊緣留白 12%，手不用伸太遠)
    python hand_bridge.py --no-preview       # 不開預覽視窗 (純背景執行)
    python hand_bridge.py --preview-width 0  # 預覽視窗用攝影機原尺寸 (預設縮成 560 寬)
    python hand_bridge.py --camera-view      # 另開「鏡頭畫面」視窗：只有拍到的畫面，沒有字與手部骨架

預覽視窗放在螢幕左下角 (ECG 波形視窗在右下)。由遊戲啟動時 (--parent-pid)：
  - 視窗出現後把鍵盤焦點還給遊戲；
  - 在預覽視窗按 q / Esc 不會結束程式 (由遊戲關閉)；按右上角 X 只關掉預覽，追蹤繼續。
    python hand_bridge.py --simulate         # 無攝影機測試模式 (送出模擬軌跡到 Unity)
"""
from __future__ import annotations

import argparse
import math
import os
from pathlib import Path
import select
import socket
import sys
import time
import urllib.request

import numpy as np


MODEL_NAME = "hand_landmarker.task"
MODEL_URL = (
    "https://storage.googleapis.com/mediapipe-models/"
    "hand_landmarker/hand_landmarker/float16/1/"
    "hand_landmarker.task"
)

HAND_CONNECTIONS = [
    (0, 1), (1, 2), (2, 3), (3, 4),
    (0, 5), (5, 6), (6, 7), (7, 8),
    (5, 9), (9, 10), (10, 11), (11, 12),
    (9, 13), (13, 14), (14, 15), (15, 16),
    (13, 17), (17, 18), (18, 19), (19, 20),
    (0, 17),
]

STATUS_INTERVAL = 0.25
PARENT_CHECK_INTERVAL = 1.0
PREVIEW_TITLE = "BCI Darts - Hand Tracking"
CAMERA_TITLE = "BCI Darts - Camera"


def screen_size():
    """主螢幕大小 (只在 Windows 取得；其他系統回傳 None，預覽視窗位置交給系統)。"""
    if os.name == "nt":
        try:
            import ctypes
            user32 = ctypes.windll.user32
            return user32.GetSystemMetrics(0), user32.GetSystemMetrics(1)
        except Exception:
            pass
    return None


def focus_process_window(pid) -> None:
    """把前景還給遊戲視窗：預覽視窗第一次出現時會搶走鍵盤焦點 (只在 Windows)。"""
    if os.name != "nt" or not pid:
        return
    try:
        import ctypes
        from ctypes import wintypes
        user32 = ctypes.windll.user32
        found = []

        @ctypes.WINFUNCTYPE(wintypes.BOOL, wintypes.HWND, wintypes.LPARAM)
        def visit(hwnd, _):
            owner = wintypes.DWORD()
            user32.GetWindowThreadProcessId(hwnd, ctypes.byref(owner))
            # 遊戲行程的可見主視窗 (沒有擁有者，GW_OWNER = 4)
            if owner.value == int(pid) and user32.IsWindowVisible(hwnd) and not user32.GetWindow(hwnd, 4):
                found.append(hwnd)
                return False
            return True

        user32.EnumWindows(visit, 0)
        if found:
            user32.SetForegroundWindow(found[0])
    except Exception:
        pass


def process_alive(pid: int) -> bool:
    if os.name == "nt":
        import ctypes
        kernel32 = ctypes.windll.kernel32
        handle = kernel32.OpenProcess(0x00100000, False, int(pid))
        if not handle:
            return ctypes.GetLastError() == 5
        try:
            return kernel32.WaitForSingleObject(handle, 0) == 0x102
        finally:
            kernel32.CloseHandle(handle)
    try:
        os.kill(int(pid), 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    return True


class HandAimSmoother:
    """食指指尖座標映射 + EMA 平滑（與 hand_tracking_test.py 相同邏輯，外加可選邊界縮放）。"""

    def __init__(self, alpha: float = 0.35, margin: float = 0.0, enabled: bool = True):
        if not (0.0 < alpha <= 1.0):
            raise ValueError("alpha must be in (0, 1]")
        if not (0.0 <= margin < 0.45):
            raise ValueError("margin must be in [0, 0.45)")
        self.alpha = float(alpha)
        self.margin = float(margin)
        self.enabled = bool(enabled)
        self.smooth: np.ndarray | None = None

    def reset(self):
        self.smooth = None

    def update(self, x: float, y: float) -> tuple[float, float]:
        # 可選邊界留白：把 [margin, 1-margin] 線性映射到 [0, 1]，手不用伸到鏡頭最角落就能瞄全靶
        if self.margin > 0.0:
            span = 1.0 - 2.0 * self.margin
            x = (x - self.margin) / span
            y = (y - self.margin) / span
        raw = np.clip(np.array([x, y], dtype=np.float64), 0.0, 1.0)
        if self.smooth is None or not self.enabled:
            self.smooth = raw.copy()
        else:
            self.smooth = self.alpha * raw + (1.0 - self.alpha) * self.smooth
        return float(self.smooth[0]), float(self.smooth[1])


class HandUdpLink:
    """傳送 gaze x y 與 hand <status> 到 Unity UdpSignalReceiver (預設 127.0.0.1:5005)。"""

    def __init__(self, host: str = "127.0.0.1", port: int = 5005):
        self.addr = (socket.gethostbyname(host), int(port))
        self.sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        self.send_error: OSError | None = None

    def _send(self, text: str):
        try:
            self.sock.sendto(text.encode("utf-8"), self.addr)
            self.send_error = None
        except OSError as exc:
            if self.send_error is None:
                print(f"[HandLink] 無法送到 {self.addr[0]}:{self.addr[1]}：{exc}", flush=True)
            self.send_error = exc

    def gaze(self, x: float, y: float):
        self._send(f"gaze {x:.4f} {y:.4f}")

    def status(self, state: str):
        self._send(f"hand {state}")

    def receive(self) -> list[str]:
        lines: list[str] = []
        while True:
            try:
                if not select.select([self.sock], [], [], 0)[0]:
                    break
                data, sender = self.sock.recvfrom(4096)
            except OSError:
                break
            if sender[:2] == self.addr:
                lines += [l.strip() for l in data.decode("utf-8", "replace").splitlines() if l.strip()]
        return lines

    def close(self):
        try:
            self.sock.close()
        except OSError:
            pass


def ensure_model(model_path: Path) -> Path:
    if not model_path.exists():
        print(f"Downloading {MODEL_NAME} to {model_path} ...", flush=True)
        model_path.parent.mkdir(parents=True, exist_ok=True)
        urllib.request.urlretrieve(MODEL_URL, model_path)
    return model_path


def run_simulate(args, link: HandUdpLink):
    """無攝影機時的模擬測試模式：送出平順 8 字形軌跡與 hand tracking 狀態到 Unity。"""
    print(
        f"[SIMULATE] Sending virtual hand aim to {args.udp_host}:{args.udp_port} (Ctrl+C to stop).",
        flush=True,
    )
    smoother = HandAimSmoother(alpha=args.alpha, margin=args.margin)
    t0 = time.perf_counter()
    last_status = 0.0
    last_parent = 0.0
    try:
        while True:
            now = time.perf_counter()
            t = now - t0
            if args.duration and t >= args.duration:
                break
            if args.parent_pid and (now - last_parent) >= PARENT_CHECK_INTERVAL:
                last_parent = now
                if not process_alive(args.parent_pid):
                    break
            if any(l.lower() == "quit" for l in link.receive()):
                break

            raw_x = 0.5 + 0.22 * math.sin(t * 0.9)
            raw_y = 0.5 + 0.18 * math.sin(t * 1.8)
            sx, sy = smoother.update(raw_x, raw_y)
            link.gaze(sx, sy)

            if (now - last_status) >= STATUS_INTERVAL:
                last_status = now
                link.status("tracking")
            time.sleep(1.0 / 60.0)
    except KeyboardInterrupt:
        pass
    finally:
        link.status("stopped")
    return 0


def run_camera(args, link: HandUdpLink):
    try:
        import cv2
        import mediapipe as mp
    except ImportError as exc:
        print(
            f"ERROR: 缺少必要套件 ({exc})。\n"
            "請先執行 setup_windows.cmd 或安裝：pip install -r requirements.txt",
            file=sys.stderr,
            flush=True,
        )
        link.status("error")
        return 1

    model_path = ensure_model(Path(args.model) if args.model else Path(__file__).with_name(MODEL_NAME))
    options = mp.tasks.vision.HandLandmarkerOptions(
        base_options=mp.tasks.BaseOptions(model_asset_path=str(model_path)),
        running_mode=mp.tasks.vision.RunningMode.VIDEO,
        num_hands=1,
        min_hand_detection_confidence=args.min_confidence,
        min_hand_presence_confidence=args.min_confidence,
        min_tracking_confidence=args.min_confidence,
    )

    cap = cv2.VideoCapture(args.camera)
    cap.set(cv2.CAP_PROP_FRAME_WIDTH, args.width)
    cap.set(cv2.CAP_PROP_FRAME_HEIGHT, args.height)

    if not cap.isOpened():
        cap.release()
        link.status("no_camera")
        print(
            f"ERROR: 無法開啟攝影機 (camera={args.camera})。請確認攝影機已連接且未被其他程式占用。",
            file=sys.stderr,
            flush=True,
        )
        return 1

    smoother = HandAimSmoother(alpha=args.alpha, margin=args.margin, enabled=True)
    mirror = not args.no_mirror
    show_preview = not args.no_preview
    preview_placed = False
    show_camera = args.camera_view   # 鏡頭畫面視窗 (同一支攝影機，不必另外開)
    camera_placed = False
    from_game = bool(args.parent_pid)

    prev_time = time.perf_counter()
    start_time = prev_time
    last_timestamp = -1
    last_status = 0.0
    last_parent = 0.0

    print(
        f"Hand tracking started (camera={args.camera}, alpha={args.alpha}, margin={args.margin}) "
        f"-> UDP {args.udp_host}:{args.udp_port}. "
        + (("Close the preview with its X button (tracking continues); s toggles smoothing." if from_game
            else "Press q/Esc in preview to quit, s to toggle smoothing.") if show_preview else "Ctrl+C to stop."),
        flush=True,
    )

    try:
        with mp.tasks.vision.HandLandmarker.create_from_options(options) as detector:
            while True:
                now = time.perf_counter()
                if args.duration and (now - start_time) >= args.duration:
                    break
                if args.parent_pid and (now - last_parent) >= PARENT_CHECK_INTERVAL:
                    last_parent = now
                    if not process_alive(args.parent_pid):
                        break
                if any(l.lower() == "quit" for l in link.receive()):
                    break

                ret, frame = cap.read()
                if not ret:
                    if (now - last_status) >= STATUS_INTERVAL:
                        last_status = now
                        link.status("no_camera")
                    time.sleep(0.02)
                    continue

                if mirror:
                    frame = cv2.flip(frame, 1)
                h, w = frame.shape[:2]

                rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)
                image = mp.Image(image_format=mp.ImageFormat.SRGB, data=rgb)

                timestamp = max(last_timestamp + 1, int((time.perf_counter() - start_time) * 1000))
                last_timestamp = timestamp
                result = detector.detect_for_video(image, timestamp)

                # 鏡頭畫面：在畫骨架與文字之前複製一份 (大小與預覽相同)
                cam_img = None
                if show_camera:
                    cam_img = (cv2.resize(frame, (args.preview_width, round(h * args.preview_width / w)))
                               if 0 < args.preview_width < w else frame.copy())

                # 預覽縮小後再畫骨架與文字 (偵測用的是上面的原尺寸畫面)
                if show_preview and 0 < args.preview_width < w:
                    frame = cv2.resize(frame, (args.preview_width, round(h * args.preview_width / w)))
                    h, w = frame.shape[:2]

                if result.hand_landmarks:
                    landmarks = result.hand_landmarks[0]
                    # Index fingertip: Landmark 8 (與 hand_tracking_test.py 一致)
                    tip = landmarks[8]
                    sx, sy = smoother.update(tip.x, tip.y)
                    link.gaze(sx, sy)
                    hand_state = "tracking"

                    if show_preview:
                        points = [(int(lm.x * w), int(lm.y * h)) for lm in landmarks]
                        for a, b in HAND_CONNECTIONS:
                            cv2.line(frame, points[a], points[b], (0, 255, 0), 2)
                        for pt in points:
                            cv2.circle(frame, pt, 4, (0, 255, 0), -1)
                        # Red circle: raw fingertip; Yellow circle: smoothed mapped aim
                        cv2.circle(frame, points[8], 12, (0, 0, 255), 3)
                        px = int(sx * (w - 1))
                        py = int(sy * (h - 1))
                        cv2.circle(frame, (px, py), 8, (0, 255, 255), 2)
                        cv2.putText(
                            frame, f"AIM X: {sx:.3f}  Y: {sy:.3f}", (20, 100),
                            cv2.FONT_HERSHEY_SIMPLEX, 0.8, (0, 255, 0), 2,
                        )
                else:
                    smoother.reset()
                    hand_state = "no_hand"

                if (now - last_status) >= STATUS_INTERVAL:
                    last_status = now
                    link.status(hand_state)

                if show_camera and cam_img is not None:
                    cv2.imshow(CAMERA_TITLE, cam_img)
                    if not camera_placed:
                        camera_placed = True
                        screen = screen_size()
                        if screen:
                            # 預覽視窗右邊 (沒有預覽時在左下角)
                            x = 40 + (cam_img.shape[1] + 20 if show_preview else 0)
                            cv2.moveWindow(CAMERA_TITLE, x, max(0, screen[1] - cam_img.shape[0] - 120))
                        if from_game:
                            focus_process_window(args.parent_pid)
                    if not show_preview:
                        cv2.waitKey(1)
                    try:
                        cam_closed = cv2.getWindowProperty(CAMERA_TITLE, cv2.WND_PROP_VISIBLE) < 1
                    except cv2.error:
                        cam_closed = True
                    if cam_closed:
                        # 按了 X：只關鏡頭畫面
                        show_camera = False
                        try:
                            cv2.destroyWindow(CAMERA_TITLE)
                        except cv2.error:
                            pass
                        print("Camera view closed; hand tracking continues.", flush=True)

                if show_preview:
                    fps = 1.0 / max(now - prev_time, 1e-6)
                    prev_time = now
                    if args.margin > 0.0:
                        x0, y0 = int(args.margin * w), int(args.margin * h)
                        x1, y1 = int((1.0 - args.margin) * w), int((1.0 - args.margin) * h)
                        cv2.rectangle(frame, (x0, y0), (x1, y1), (100, 180, 255), 1)
                    color = (0, 255, 0) if hand_state == "tracking" else (0, 0, 255)
                    cv2.putText(frame, f"FPS: {fps:.1f}", (20, 35),
                                cv2.FONT_HERSHEY_SIMPLEX, 0.8, (0, 255, 255), 2)
                    cv2.putText(frame, hand_state.upper(), (20, 65),
                                cv2.FONT_HERSHEY_SIMPLEX, 0.8, color, 2)
                    cv2.putText(frame, f"Smoothing [s]: {'ON' if smoother.enabled else 'OFF'} (alpha={smoother.alpha:.2f})",
                                (20, 135), cv2.FONT_HERSHEY_SIMPLEX, 0.7, (0, 255, 255), 2)
                    cv2.putText(frame, f"UDP -> {args.udp_host}:{args.udp_port}",
                                (20, 168), cv2.FONT_HERSHEY_SIMPLEX, 0.65, (200, 200, 200), 2)
                    cv2.imshow(PREVIEW_TITLE, frame)
                    if not preview_placed:
                        preview_placed = True
                        screen = screen_size()
                        if screen:
                            # 螢幕左下角 (ECG 波形視窗在右下)，避開工作列
                            cv2.moveWindow(PREVIEW_TITLE, 40, max(0, screen[1] - h - 120))
                        if from_game:
                            focus_process_window(args.parent_pid)
                    key = cv2.waitKey(1) & 0xFF
                    try:
                        closed = cv2.getWindowProperty(PREVIEW_TITLE, cv2.WND_PROP_VISIBLE) < 1
                    except cv2.error:
                        closed = True
                    if closed:
                        # 按了 X：只關預覽，追蹤繼續
                        show_preview = False
                        try:
                            cv2.destroyWindow(PREVIEW_TITLE)   # 只關預覽 (鏡頭畫面視窗保留)
                        except cv2.error:
                            pass
                        print("Preview closed; hand tracking continues.", flush=True)
                        continue
                    if key in (ord("q"), 27) and not from_game:
                        break
                    if key == ord("s"):
                        smoother.enabled = not smoother.enabled
                        smoother.reset()
    except KeyboardInterrupt:
        pass
    finally:
        cap.release()
        if not args.no_preview or args.camera_view:
            cv2.destroyAllWindows()
        link.status("stopped")
    return 0


def build_parser() -> argparse.ArgumentParser:
    ap = argparse.ArgumentParser(description="MediaPipe Hand Tracking -> Unity BCI Darts UDP Bridge")
    ap.add_argument("--camera", type=int, default=0, help="Webcam index (default 0)")
    ap.add_argument("--width", type=int, default=1280, help="Capture width (default 1280)")
    ap.add_argument("--height", type=int, default=720, help="Capture height (default 720)")
    ap.add_argument("--alpha", type=float, default=0.35, help="EMA smoothing alpha (0..1, default 0.35)")
    ap.add_argument("--margin", type=float, default=0.0,
                    help="Active box border margin (0..0.44, e.g. 0.12 so hand moves less to cover full screen)")
    ap.add_argument("--min-confidence", type=float, default=0.5, help="MediaPipe detection/tracking confidence")
    ap.add_argument("--model", default=None, help="Path to hand_landmarker.task")
    ap.add_argument("--no-mirror", action="store_true", help="Disable horizontal camera flip")
    ap.add_argument("--no-preview", action="store_true", help="Run without OpenCV preview window")
    ap.add_argument("--camera-view", action="store_true",
                    help="Also open a plain camera window (no text, no hand skeleton)")
    ap.add_argument("--preview-width", type=int, default=560,
                    help="Preview window width in pixels (default 560; 0 = camera size)")
    ap.add_argument("--simulate", action="store_true", help="Send simulated hand trajectory without a camera")
    ap.add_argument("--duration", type=float, default=None, help="Auto-stop after N seconds (optional)")
    ap.add_argument("--udp-host", default="127.0.0.1", help="Unity UDP host (default 127.0.0.1)")
    ap.add_argument("--udp-port", type=int, default=5005, help="Unity UDP port (default 5005)")
    ap.add_argument("--parent-pid", type=int, default=None, help="Stop when this parent process exits")
    return ap


def main() -> int:
    args = build_parser().parse_args()
    try:
        link = HandUdpLink(args.udp_host, args.udp_port)
    except OSError as exc:
        print(f"ERROR: cannot resolve --udp-host {args.udp_host}: {exc}", file=sys.stderr)
        return 2
    try:
        if args.simulate:
            return run_simulate(args, link)
        return run_camera(args, link)
    finally:
        link.close()


if __name__ == "__main__":
    sys.exit(main())
