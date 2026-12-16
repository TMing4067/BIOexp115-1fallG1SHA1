"""Real subprocess + loopback socket + recording: no AD3/Unity required."""
import json
from pathlib import Path
import socket
import subprocess
import sys
import tempfile
import time
import unittest


class IntegrationTests(unittest.TestCase):
    def test_realtime_cli_emits_beats_and_stops_cleanly(self):
        root = Path(__file__).resolve().parent.parent
        with tempfile.TemporaryDirectory() as tmp, socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as receiver:
            receiver.bind(("127.0.0.1", 0))
            receiver.settimeout(0.2)
            command = [sys.executable, str(root / "run.py"), "--source", "simulate",
                       "--port", str(receiver.getsockname()[1]), "--duration", "4.2",
                       "--record", "--log-dir", tmp, "--no-viewer"]
            process = subprocess.Popen(command, cwd=root, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
            packets, text_lines = [], []
            deadline = time.monotonic() + 12
            try:
                while time.monotonic() < deadline:
                    try:
                        datagram = receiver.recv(8192)
                        # 預設會同時送 JSON 與遊戲用的純文字；這裡分開收集。
                        if not datagram.startswith(b"{"):
                            text_lines.append(datagram.decode("ascii"))
                            continue
                        packet = json.loads(datagram)
                        packets.append(packet)
                        if packet.get("state") == "stopped":
                            break
                    except socket.timeout:
                        if process.poll() is not None:
                            break
                stdout, stderr = process.communicate(timeout=3)
                self.assertEqual(process.returncode, 0, stdout + stderr)
                # 純文字 ecg stopped 緊接在 JSON stopped 之後送出：把剩下的讀完
                while True:
                    try:
                        datagram = receiver.recv(8192)
                    except socket.timeout:
                        break
                    if not datagram.startswith(b"{"):
                        text_lines.append(datagram.decode("ascii"))
                beats = [p for p in packets if p["type"] == "heartbeat"]
                self.assertGreaterEqual(len(beats), 3, stdout + stderr)
                # 每一拍都要有一行遊戲用的 beat；其餘純文字只能是狀態 (ecg <state> simulate)。
                beat_lines = [l for l in text_lines if l == "beat" or l.startswith("beat ")]
                ecg_lines = [l for l in text_lines if l.startswith("ecg ")]
                self.assertEqual(len(beat_lines), len(beats), text_lines)
                self.assertEqual(len(beat_lines) + len(ecg_lines), len(text_lines), text_lines)
                self.assertEqual(ecg_lines[-1], "ecg stopped simulate")
                self.assertEqual(packets[-1]["state"], "stopped")
                self.assertFalse(packets[-1]["valid"])
                self.assertEqual(len({p["session_id"] for p in packets}), 1)
                self.assertEqual([p["sequence"] for p in packets], sorted({p["sequence"] for p in packets}))
                for packet in beats:
                    self.assertLess(packet["dispatch_delay_ms"], 250)
                    self.assertEqual(packet["source"], "simulate")
                    if packet["rr_valid"]:
                        self.assertAlmostEqual(packet["bpm"], 75, delta=1)
                sessions = list(Path(tmp).iterdir())
                self.assertEqual(len(sessions), 1)
                metadata = json.loads((sessions[0] / "metadata.json").read_text(encoding="utf-8"))
                self.assertEqual(metadata["actual_sample_rate_hz"], 1000)
                events = [json.loads(s) for s in (sessions[0] / "events.jsonl").read_text(encoding="utf-8").splitlines()]
                self.assertEqual(events, packets)
                self.assertGreater(len((sessions[0] / "samples.csv").read_text(encoding="utf-8").splitlines()), 4000)
            finally:
                if process.poll() is None:
                    process.kill()
                    process.communicate()


class GameControlTests(unittest.TestCase):
    """BCI Darts 自動啟動時的結束方式：遊戲回傳 quit，或遊戲行程消失 (--parent-pid)。"""

    root = Path(__file__).resolve().parent.parent

    def start(self, receiver, *extra):
        command = [sys.executable, str(self.root / "run.py"), "--source", "simulate",
                   "--port", str(receiver.getsockname()[1]), "--duration", "30", "--no-viewer", *extra]
        return subprocess.Popen(command, cwd=self.root, stdout=subprocess.PIPE,
                                stderr=subprocess.PIPE, text=True, encoding="utf-8", errors="replace")

    def wait_for(self, receiver, process, predicate, seconds):
        """Read datagrams until predicate(text line, sender) is true; return its sender."""
        deadline = time.monotonic() + seconds
        while time.monotonic() < deadline and process.poll() is None:
            try:
                data, sender = receiver.recvfrom(8192)
            except socket.timeout:
                continue
            if not data.startswith(b"{") and predicate(data.decode("ascii"), sender):
                return sender
        return None

    def test_quit_from_the_game_stops_cleanly(self):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as receiver:
            receiver.bind(("127.0.0.1", 0))
            receiver.settimeout(0.2)
            process = self.start(receiver)
            try:
                sender = self.wait_for(receiver, process, lambda line, _: line.startswith("ecg "), 10)
                self.assertIsNotNone(sender, "no ecg status line")
                asked = time.monotonic()
                receiver.sendto(b"quit", sender)       # what the game's SendToEcg("quit") does
                stopped = self.wait_for(receiver, process, lambda line, _: line == "ecg stopped simulate", 5)
                self.assertIsNotNone(stopped, "no 'ecg stopped' after quit")
                self.assertEqual(process.wait(timeout=5), 0)
                self.assertLess(time.monotonic() - asked, 3)
            finally:
                if process.poll() is None:
                    process.kill()
                process.communicate()

    def test_stops_when_the_parent_process_exits(self):
        parent = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(30)"])
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as receiver:
            receiver.bind(("127.0.0.1", 0))
            receiver.settimeout(0.2)
            process = self.start(receiver, "--parent-pid", str(parent.pid))
            try:
                self.assertIsNotNone(self.wait_for(receiver, process, lambda l, _: l.startswith("ecg "), 10))
                time.sleep(1.5)
                self.assertIsNone(process.poll(), "must keep running while the parent is alive")
                parent.kill()
                parent.wait()
                self.assertEqual(process.wait(timeout=5), 0)
            finally:
                for p in (process, parent):
                    if p.poll() is None:
                        p.kill()
                process.communicate()


if __name__ == "__main__":
    unittest.main()
