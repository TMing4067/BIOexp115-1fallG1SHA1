"""ECG 波形視窗：資料解析、提示、折線，以及橋接端 ViewerLink 不會拖慢或中斷橋接程式。
(畫面本身需要螢幕，這裡不開 tkinter 視窗。)"""
import math
import os
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import threading
import time
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))

from ecg_bridge.sources import Batch  # noqa: E402
from ecg_bridge.viewer import ViewerLink, ViewerState, waveform_points  # noqa: E402


class StateTests(unittest.TestCase):
    def test_samples_beats_and_status(self):
        s = ViewerState(1000, seconds=1.0)
        s.feed("S 0 1.0 1.1 1.2\n", now=10.0)
        s.feed("S 3 1.3 1.4\n", now=10.01)
        s.feed("B 4 72.5\n", now=10.02)
        s.feed("T tracking 1 72.5\n")
        values, last, beats, (state, valid, bpm, *_rest) = s.snapshot()
        self.assertEqual(values, [1.0, 1.1, 1.2, 1.3, 1.4])
        self.assertEqual(last, 4)
        self.assertEqual(beats, [(4, 72.5)])
        self.assertEqual((state, valid, bpm), ("tracking", True, 72.5))

    def test_gap_breaks_the_line(self):
        s = ViewerState(1000)
        s.feed("S 0 " + " ".join(["1.0"] * 100))
        s.feed("S 150 " + " ".join(["2.0"] * 100))   # 100..149 lost
        values, last = s.snapshot()[:2]
        self.assertTrue(math.isnan(values[100]))
        segs = waveform_points(values, last, 40, 100, 0.0, 3.0, 1000, len(values) / 1000)
        self.assertEqual(len(segs), 2)

    def test_bad_lines_are_ignored(self):
        s = ViewerState(1000)
        for line in ("", "S x 1", "B 1", "T", "S 0 1.0 abc", "?? 1 2"):
            s.feed(line)
        self.assertEqual(s.snapshot()[0], [])

    def test_keeps_only_the_last_seconds(self):
        s = ViewerState(100, seconds=2.0)
        s.feed("S 0 " + " ".join(["0.5"] * 500))
        self.assertEqual(len(s.snapshot()[0]), 200)

    def test_rate(self):
        s = ViewerState(1000)
        for i in range(21):
            s.feed("S %d %s" % (i * 100, " ".join(["1.0"] * 100)), now=100.0 + i * 0.1)
        self.assertAlmostEqual(s.rate(now=102.0), 1000, delta=60)


class HintTests(unittest.TestCase):
    def test_waiting_flat_clipped_and_no_data(self):
        s = ViewerState(100, rail=(0.01, 4.99))
        self.assertIn("等待第一筆資料", s.hints([], now=0)[0])
        s.feed("S 0 " + " ".join(["2.500"] * 200), now=0.0)
        values = s.snapshot()[0]
        self.assertTrue(any("平的" in h for h in s.hints(values, now=0.1)))
        self.assertTrue(any("沒有收到資料" in h for h in s.hints(values, now=2.0)))
        s.feed("S 200 " + " ".join(["1.0", "4.995"] * 100), now=2.1)
        values = s.snapshot()[0]
        self.assertTrue(any("截波" in h for h in s.hints(values, now=2.2)))

    def test_good_signal_has_no_hints(self):
        s = ViewerState(100, rail=(0.01, 4.99))
        s.feed("S 0 " + " ".join("%.3f" % (1.8 + 0.5 * math.sin(i / 5)) for i in range(200)), now=0.0)
        self.assertEqual(s.hints(s.snapshot()[0], now=0.1), [])


class WaveformTests(unittest.TestCase):
    def test_a_one_sample_r_peak_survives_downsampling(self):
        values = [1.0] * 5000
        values[4321] = 3.0                         # 1 個樣本的尖峰，5000 樣本畫在 100 像素
        segs = waveform_points(values, 4999, 100, 100, 0.0, 4.0, 1000, 5.0)
        ys = [y for seg in segs for _, y in seg]
        self.assertAlmostEqual(min(ys), 100 - 3.0 / 4.0 * 100)

    def test_newest_sample_is_at_the_right_edge(self):
        segs = waveform_points([1.0] * 1000, 999, 50, 100, 0.0, 2.0, 1000, 1.0)
        self.assertEqual(segs[-1][-1][0], 49)


class FakeProc:
    def __init__(self, block=False):
        self.lines, self.code, self.block = [], None, block
        self.gate = threading.Event()
        outer = self

        class Stdin:
            def write(self, data):
                if outer.block:
                    outer.gate.wait(5)
                if outer.code is not None:
                    raise BrokenPipeError
                outer.lines += data.decode().splitlines()

            def flush(self):
                pass

            def close(self):
                pass
        self.stdin = Stdin()

    def poll(self):
        return self.code


class LinkTests(unittest.TestCase):
    def make(self, proc):
        self.reports = []
        self.calls = []

        def popen(cmd, **kw):
            self.calls.append(cmd)
            return proc
        tmp = tempfile.mkdtemp()
        return ViewerLink(1000, "serial", (0.01, 4.99), log_path=Path(tmp) / "v.log", popen=popen,
                          report=self.reports.append)

    def test_opens_on_first_samples_and_forwards(self):
        proc = FakeProc()
        link = self.make(proc)
        link.packet(dict(type="status", state="warmup", valid=False, bpm=0.0))
        self.assertEqual(self.calls, [], "no window before any sample arrives")
        link.batch(Batch(0, []))
        self.assertEqual(self.calls, [])
        link.batch(Batch(0, [1.0, 1.5]))
        link.packet(dict(type="heartbeat", r_sample_index=1, rr_valid=True, bpm=70.0))
        link.packet(dict(type="status", state="tracking", valid=True, bpm=70.0))
        link.close()
        self.assertEqual(len(self.calls), 1)
        self.assertIn("--rail-min", self.calls[0])
        self.assertEqual(proc.lines, ["S 0 1.0000 1.5000", "B 1 70.0", "T tracking 1 70.0"])

    def test_closed_window_stops_sending_without_errors(self):
        proc = FakeProc()
        link = self.make(proc)
        link.batch(Batch(0, [1.0]))
        proc.code = 0                              # 使用者關掉視窗
        link.next_check = 0
        link.batch(Batch(1, [1.0]))
        self.assertTrue(link.failed)
        self.assertTrue(any("已關閉" in r for r in self.reports))
        link.batch(Batch(2, [1.0]))                # 之後安靜地不送
        link.close()

    def test_window_that_cannot_start_is_reported_once(self):
        proc = FakeProc()
        link = self.make(proc)
        link.batch(Batch(0, [1.0]))
        proc.code = 1                              # 例如沒有 tkinter
        link.next_check = 0
        link.batch(Batch(1, [1.0]))
        link.batch(Batch(2, [1.0]))
        self.assertEqual(sum("無法顯示" in r for r in self.reports), 1)

    def test_stuck_window_never_blocks_the_bridge(self):
        proc = FakeProc(block=True)                # 視窗卡住：寫入一直不返回
        link = self.make(proc)
        start = time.monotonic()
        for i in range(5000):
            link.batch(Batch(i, [1.0]))
        self.assertLess(time.monotonic() - start, 2.0)
        self.assertGreater(link.dropped, 0)
        proc.gate.set()
        link.close(wait=0.5)


class BridgeWithoutDisplayTests(unittest.TestCase):
    """視窗開不起來 (沒有螢幕) 時，橋接程式仍正常送心跳並以 0 結束。"""

    def test_bridge_keeps_running(self):
        receiver = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        receiver.bind(("127.0.0.1", 0))
        receiver.settimeout(0.2)
        env = dict(os.environ)
        env.pop("DISPLAY", None)
        env.pop("WAYLAND_DISPLAY", None)
        proc = subprocess.run(
            [sys.executable, str(ROOT / "run.py"), "--source", "simulate", "--duration", "4",
             "--port", str(receiver.getsockname()[1])],
            cwd=ROOT, capture_output=True, text=True, encoding="utf-8", errors="replace",
            env=env, timeout=60)
        beats = 0
        while True:
            try:
                data, _ = receiver.recvfrom(65536)
            except socket.timeout:
                break
            beats += data.decode().startswith("beat")
        receiver.close()
        self.assertEqual(proc.returncode, 0, proc.stderr)
        self.assertIn("[波形視窗]", proc.stdout)
        if os.name != "nt" and sys.platform != "darwin":
            self.assertIn("無法顯示", proc.stdout)
        self.assertGreaterEqual(beats, 2)


if __name__ == "__main__":
    unittest.main()
