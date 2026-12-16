import json
import contextlib
import io
import socket
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from ecg_bridge.bridge import BridgeEngine, SessionLog, UDPOutput
from ecg_bridge.cli import arguments, main
from ecg_bridge.detector import QRSDetector
from ecg_bridge.sources import Batch, synthetic_sample
from ecg_bridge.sources import DwfError


class CaptureOutput:
    send_errors = 0
    def __init__(self):
        self.packets = []
    def send(self, message):
        self.packets.append(message)
        return message


def feed(engine, start, end, chunk=10):
    for i in range(start, end, chunk):
        count = min(chunk, end - i)
        engine.process(Batch(i, [synthetic_sample(j / 1000) for j in range(i, i + count)]),
                       now=100 + (i + count) / 1000)


class BridgeTests(unittest.TestCase):
    def test_chunk_boundaries_do_not_change_timestamps(self):
        baseline = None
        for chunk in (1, 7, 10, 113):
            output = CaptureOutput()
            feed(BridgeEngine(QRSDetector(), output, "simulate"), 0, 12000, chunk)
            result = [(p["r_sample_index"], p["rr_ms"]) for p in output.packets]
            self.assertTrue(result)
            if baseline is None:
                baseline = result
            self.assertEqual(result, baseline)
            self.assertFalse(output.packets[0]["rr_valid"])

    def test_lost_and_corrupt_and_missing_indices_reset(self):
        for batch in (Batch(5100, [1.65] * 10, lost=100),
                      Batch(5000, [1.65] * 10, corrupt=10),
                      Batch(5100, [1.65] * 10)):
            with self.subTest(batch=batch):
                output = CaptureOutput()
                engine = BridgeEngine(QRSDetector(), output, "ad3")
                feed(engine, 0, 5000)
                engine.process(batch, now=105.11)
                self.assertEqual(output.packets[-1]["state"], "data_gap")
                self.assertIsNone(engine.detector.last_r)
                feed(engine, batch.start_index + 10, 10000)
                recovery = [p for p in output.packets if p["type"] == "heartbeat" and p["r_time_s"] > 7.1]
                self.assertTrue(recovery)
                self.assertFalse(recovery[0]["rr_valid"])

    def test_backlog_is_discarded(self):
        output = CaptureOutput()
        engine = BridgeEngine(QRSDetector(), output, "ad3")
        feed(engine, 0, 5000)
        count = len([p for p in output.packets if p["type"] == "heartbeat"])
        engine.process(Batch(5000, [synthetic_sample(i / 1000) for i in range(5000, 6000)]), now=106)
        self.assertEqual(output.packets[-1]["state"], "backlog_discarded")
        self.assertEqual(len([p for p in output.packets if p["type"] == "heartbeat"]), count)

    def test_stall_is_not_replayed(self):
        output = CaptureOutput()
        engine = BridgeEngine(QRSDetector(), output, "ad3")
        feed(engine, 0, 5000)
        engine.process(Batch(5000, [1.65] * 10), now=108)
        self.assertEqual(output.packets[-1]["state"], "read_stall")
        self.assertIsNone(engine.detector.last_r)
        self.assertFalse(engine.status(now=108.01)["valid"])

    def test_no_data_stops_valid_status(self):
        engine = BridgeEngine(QRSDetector(), CaptureOutput(), "ad3")
        feed(engine, 0, 5000)
        self.assertTrue(engine.status(now=105)["valid"])
        packet = engine.status(now=106)
        self.assertFalse(packet["valid"])
        self.assertEqual(packet["state"], "no_data")
        self.assertEqual(packet["bpm"], 0)

    def test_udp_serialization_actual_loopback(self):
        with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as receiver:
            receiver.bind(("127.0.0.1", 0))
            receiver.settimeout(1)
            output = UDPOutput(port=receiver.getsockname()[1])
            try:
                engine = BridgeEngine(QRSDetector(), output, "simulate")
                feed(engine, 0, 2300)
                packet = json.loads(receiver.recv(8192))
                self.assertEqual(packet["type"], "heartbeat")
                self.assertEqual(packet["version"], 1)
                self.assertEqual(packet["protocol"], "ecg-unity")
                self.assertTrue(packet["valid"])
                self.assertGreater(packet["sequence"], 0)
                self.assertGreater(packet["sent_unix_ms"], 0)
                self.assertIn("dispatch_delay_ms", packet)
            finally:
                output.close()

    def test_sender_works_without_receiver(self):
        output = UDPOutput(port=65534)
        try:
            for _ in range(3):
                output.send(dict(type="status", valid=False))
        finally:
            output.close()

    def test_only_loopback_allowed(self):
        with self.assertRaises(ValueError):
            UDPOutput("192.168.1.2")

    def test_recording_creates_unique_sessions(self):
        with tempfile.TemporaryDirectory() as tmp:
            paths = []
            for _ in range(2):
                log = SessionLog(tmp, {"sample_rate_hz": 1000})
                paths.append(log.path)
                log.batch(Batch(100, [1.1, 1.2]))
                log.batch(Batch(102, [99.0], corrupt=1))
                log.event(dict(type="status", state="data_gap"))
                log.close()
                self.assertEqual((log.path / "samples.csv").read_text().splitlines(),
                                 ["sample_index,ecg_v", "100,1.1", "101,1.2"])
            self.assertNotEqual(paths[0], paths[1])

    def test_default_config_and_override(self):
        a = arguments(["--source", "ad3", "--port", "6000", "--record"])
        self.assertEqual(a.source, "ad3")
        self.assertEqual(a.port, 6000)
        self.assertTrue(a.record)

    def test_bad_config_types_are_rejected(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "config.json"
            path.write_text('{"port":"5005"}')
            with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(SystemExit):
                arguments(["--config", str(path)])

    def test_ad3_failure_does_not_switch_to_simulation(self):
        stdout, stderr = io.StringIO(), io.StringIO()
        with patch("ecg_bridge.sources.DwfLibrary", side_effect=DwfError("SDK unavailable")), \
                contextlib.redirect_stdout(stdout), contextlib.redirect_stderr(stderr):
            result = main(["--source", "ad3", "--duration", "0.1"])
        self.assertEqual(result, 1)
        self.assertIn("SDK unavailable", stderr.getvalue())
        self.assertNotIn("SIMULATED", stdout.getvalue())

    def test_nonfinite_detector_options_rejected(self):
        for kw in ({"fs": float("nan")}, {"min_peak_v": float("inf")},
                   {"rail_min_v": float("nan")}):
            with self.subTest(kw=kw), self.assertRaises(ValueError):
                QRSDetector(**kw)


if __name__ == "__main__":
    unittest.main()
