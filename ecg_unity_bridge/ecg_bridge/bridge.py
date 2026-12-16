"""Wire protocol, bounded-latency batch processing, and optional session logs."""
from datetime import datetime
import csv
import ipaddress
import json
from pathlib import Path
import socket
import time
import uuid

from .detector import QRSDetector


class UDPOutput:
    """送出 JSON 事件；game_text=True 時，另外送一行 BCI Darts 遊戲看得懂的純文字。

    遊戲端 (Assets/BciDarts/Scripts/UdpSignalReceiver.cs) 解析的是純文字行，
    例如 `beat`、`beat 75.0`，JSON 會被它忽略。兩種格式送到同一個埠互不衝突：
    遊戲只認純文字，tools/udp_monitor.py 和 unity/EcgUdpReceiver.cs 只認 JSON。
    """

    def __init__(self, host="127.0.0.1", port=5005, game_text=True):
        self.game_text = game_text
        address = "127.0.0.1" if host == "localhost" else host
        if not ipaddress.ip_address(address).is_loopback:
            raise ValueError("本專案只允許本機 UDP（127.0.0.1 或 ::1）")
        family = socket.AF_INET6 if ":" in address else socket.AF_INET
        self.sock = socket.socket(family, socket.SOCK_DGRAM)
        self.sock.setblocking(False)
        self.destination = (address, port)
        self.session_id = str(uuid.uuid4())
        self.sequence = 0
        self.send_errors = 0

    def send(self, message):
        self.sequence += 1
        packet = dict(message, protocol="ecg-unity", version=1,
                      session_id=self.session_id, sequence=self.sequence,
                      sent_unix_ms=time.time_ns() // 1_000_000)
        payload = json.dumps(packet, separators=(",", ":"), allow_nan=False).encode("utf-8")
        try:
            self.sock.sendto(payload, self.destination)
        except (BlockingIOError, OSError):
            # A receiver need not exist yet; never block acquisition or retry an old beat.
            self.send_errors += 1
        if self.game_text:
            line = self.game_line(packet)
            if line:
                try:
                    self.sock.sendto(line.encode("ascii"), self.destination)
                except (BlockingIOError, OSError):
                    self.send_errors += 1
        return packet

    @staticmethod
    def game_line(packet):
        """BCI Darts 的純文字訊息；沒有對應訊息時回傳 None。

        `beat <bpm>` 會同時觸發心跳並更新 BPM。RR 尚未成立時 (開始的第一拍、
        資料中斷後的第一拍) bpm 為 0，代表「未知」而不是真的 0，所以只送 `beat`，
        讓遊戲沿用上一個 BPM 或自行由間隔估算。
        狀態封包送 `ecg <state> <source>` (例如 `ecg tracking serial`)：只用來顯示連線狀態，
        遊戲也靠它知道要把 quit 回傳給誰；它不是心跳，不會觸發抖動。
        """
        if packet.get("type") == "status":
            state = str(packet.get("state") or "unknown")
            source = str(packet.get("source") or "")
            return f"ecg {state} {source}".rstrip()
        if packet.get("type") != "heartbeat":
            return None
        bpm = packet.get("bpm")
        if packet.get("rr_valid") and isinstance(bpm, (int, float)) and bpm > 0:
            return f"beat {bpm:.1f}"
        return "beat"

    def commands(self):
        """遊戲回傳的指令 (例如 quit)；只收送往的那個位址 (遊戲) 回來的封包，不會等待。"""
        lines = []
        while True:
            try:
                data, sender = self.sock.recvfrom(4096)
            except (BlockingIOError, OSError):
                # 沒有資料、尚未送過任何封包 (socket 未綁定)，或 Windows 回報對方埠未開啟
                break
            if sender[:2] == self.destination:
                lines += [l.strip().lower() for l in data.decode("utf-8", "replace").splitlines() if l.strip()]
        return lines

    def close(self):
        self.sock.close()


class SessionLog:
    def __init__(self, root, metadata):
        self.path = Path(root) / (datetime.now().strftime("%Y%m%d_%H%M%S") + "_" + uuid.uuid4().hex[:8])
        self.path.mkdir(parents=True, exist_ok=False)
        self.raw = self.events = None
        try:
            with (self.path / "metadata.json").open("x", encoding="utf-8") as f:
                json.dump(metadata, f, ensure_ascii=False, indent=2, allow_nan=False)
            self.raw = (self.path / "samples.csv").open("x", newline="", encoding="utf-8")
            self.writer = csv.writer(self.raw)
            self.writer.writerow(["sample_index", "ecg_v"])
            self.events = (self.path / "events.jsonl").open("x", encoding="utf-8")
        except BaseException:
            self.close()
            raise

    def batch(self, batch):
        # Corrupt data remains documented as a gap event, not replayable valid ECG.
        if not batch.corrupt:
            self.writer.writerows((batch.start_index + i, v) for i, v in enumerate(batch.samples))

    def event(self, message):
        self.events.write(json.dumps(message, ensure_ascii=False, allow_nan=False) + "\n")

    def flush(self):
        self.raw.flush()
        self.events.flush()

    def close(self):
        for stream in (self.raw, self.events):
            if stream:
                stream.close()


class BridgeEngine:
    def __init__(self, detector: QRSDetector, output, source_name,
                 max_backlog_s=0.25, log=None, on_packet=None):
        self.detector, self.output, self.source_name = detector, output, source_name
        self.max_backlog_s, self.log, self.on_packet = max_backlog_s, log, on_packet
        self.beat_id, self.last_end = 0, None
        self.last_arrival = None
        self.last_beat = None
        self.stopped = False

    def emit(self, message):
        packet = self.output.send(dict(message, source=self.source_name,
                                       sample_rate_hz=self.detector.fs))
        if self.log:
            self.log.event(packet)
        if self.on_packet:
            self.on_packet(packet)
        return packet

    def process(self, batch, now=None):
        processing_start = time.monotonic()
        now = time.monotonic() if now is None else now
        packets = []
        if self.log:
            self.log.batch(batch)
        discontinuous = self.last_end is not None and batch.start_index != self.last_end
        reason = None
        if batch.lost or batch.corrupt or discontinuous:
            reason = "data_gap"
        elif len(batch.samples) / self.detector.fs > self.max_backlog_s:
            reason = "backlog_discarded"
        elif (batch.samples and self.last_arrival is not None
              and now - self.last_arrival > self.max_backlog_s):
            reason = "read_stall"
        self.last_end = batch.start_index + len(batch.samples)
        if batch.samples:
            self.last_arrival = now
        if reason:
            self.detector.reset(reason)
            self.last_beat = None
            packets.append(self.emit(dict(type="status", state=reason, valid=False,
                                          lost_samples=batch.lost, corrupt_samples=batch.corrupt,
                                          discarded_samples=len(batch.samples))))
            return packets
        for offset, value in enumerate(batch.samples):
            beat = self.detector.step(batch.start_index + offset, value)
            if self.detector.last_r is None:
                self.last_beat = None
            if beat is None:
                continue
            dispatch_delay_s = ((batch.start_index + len(batch.samples) - 1 - beat.sample_index)
                                / self.detector.fs + time.monotonic() - processing_start)
            if dispatch_delay_s > self.max_backlog_s:
                self.detector.reset("processing_stall")
                self.last_beat = None
                packets.append(self.emit(dict(type="status", state="processing_stall", valid=False)))
                return packets
            self.beat_id += 1
            self.last_beat = beat
            packets.append(self.emit(dict(
                type="heartbeat", valid=True, beat_id=self.beat_id,
                r_sample_index=beat.sample_index,
                r_time_s=beat.sample_index / self.detector.fs,
                detected_time_s=beat.detected_index / self.detector.fs,
                detector_delay_ms=1000 * (beat.detected_index - beat.sample_index) / self.detector.fs,
                dispatch_delay_ms=1000 * dispatch_delay_s,
                rr_valid=beat.rr_ms is not None,
                rr_ms=beat.rr_ms or 0.0, bpm=beat.bpm or 0.0,
                amplitude_v=beat.amplitude_v, snr=beat.snr,
            )))
        return packets

    def status(self, now=None):
        now = time.monotonic() if now is None else now
        state = self.detector.status
        if self.stopped:
            state = "stopped"
        elif self.last_arrival is not None and now - self.last_arrival > self.max_backlog_s:
            self.detector.reset("no_data")
            self.last_beat = None
            state = "no_data"
        valid = state == "tracking" and self.last_beat is not None
        return self.emit(dict(type="status", state=state, valid=valid,
                              beat_id=self.beat_id,
                              rr_valid=valid and self.last_beat.rr_ms is not None,
                              rr_ms=(self.last_beat.rr_ms or 0.0) if valid else 0.0,
                              bpm=(self.last_beat.bpm or 0.0) if valid else 0.0,
                              send_errors=self.output.send_errors))
