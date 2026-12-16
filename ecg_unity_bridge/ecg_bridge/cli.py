import argparse
import json
import math
import os
from pathlib import Path
import sys
import time

from .bridge import BridgeEngine, SessionLog, UDPOutput
from .detector import QRSDetector
from .viewer import ViewerLink
from .sources import (AD3Source, DwfError, DwfLibrary, SerialSource,
                      SimulatedSource, find_arduino_port, list_serial_ports)


PARENT_CHECK_INTERVAL_S = 1.0


def process_alive(pid):
    """--parent-pid：遊戲行程是否還在 (遊戲當掉或被強制關閉時，本程式也要結束)。"""
    if os.name == "nt":
        import ctypes
        kernel32 = ctypes.windll.kernel32
        handle = kernel32.OpenProcess(0x00100000, False, int(pid))   # SYNCHRONIZE
        if not handle:
            return ctypes.GetLastError() == 5                         # 存取被拒 = 行程存在
        try:
            return kernel32.WaitForSingleObject(handle, 0) == 0x102   # WAIT_TIMEOUT = 仍在執行
        finally:
            kernel32.CloseHandle(handle)
    try:
        os.kill(int(pid), 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    return True


DEFAULTS = dict(source="simulate", host="127.0.0.1", port=5005, sample_rate_hz=1000.0,
                channel=1, range_v=5.0, offset_v=0.0, poll_ms=5.0,
                warmup_s=2.0, min_peak_v=0.03, refractory_s=0.28, confirmation_s=0.08,
                max_rr_s=2.5, max_step_v=0.8, rail_min_v=None, rail_max_v=None,
                max_backlog_s=0.25, status_interval_s=0.5,
                serial_port="", serial_baud=115200, serial_format="ascii",
                vref_v=5.0, adc_max=1023, serial_reset_wait_s=2.0, game_text=True,
                simulate_bpm=75.0, simulate_amplitude_v=0.6, simulate_polarity=1,
                device_index=None, library_path=None, duration=0.0, record=False,
                log_dir="recordings", viewer=True, viewer_seconds=5.0)


def arguments(argv=None):
    first = argparse.ArgumentParser(add_help=False)
    first.add_argument("--config", type=Path, default=Path(__file__).resolve().parent.parent / "bridge_config.json")
    known, _ = first.parse_known_args(argv)
    settings = DEFAULTS.copy()
    try:
        if known.config.exists():
            supplied = json.loads(known.config.read_text(encoding="utf-8"))
            if not isinstance(supplied, dict):
                raise ValueError("設定檔必須是 JSON 物件")
            unknown = set(supplied) - set(DEFAULTS)
            if unknown:
                raise ValueError(f"設定檔有未知欄位：{sorted(unknown)}")
            settings.update(supplied)
        elif "--config" in (argv if argv is not None else sys.argv[1:]):
            raise ValueError(f"找不到設定檔：{known.config}")
        for key, default in DEFAULTS.items():
            value = settings[key]
            if default is None:
                if key == "device_index" and value is not None and (type(value) is not int or value < 0):
                    raise ValueError("device_index 必須為非負整數或 null")
                if key == "library_path" and value is not None and not isinstance(value, str):
                    raise ValueError("library_path 必須為字串或 null")
                if key.startswith("rail_") and value is not None and (type(value) not in (int, float) or not math.isfinite(value)):
                    raise ValueError(f"{key} 必須為有限數值或 null")
            elif isinstance(default, bool):
                if type(value) is not bool:
                    raise ValueError(f"{key} 必須為 true 或 false")
            elif isinstance(default, (int, float)):
                if type(value) not in (int, float) or not math.isfinite(value):
                    raise ValueError(f"{key} 必須為有限數值")
                if type(default) is int and type(value) is not int:
                    raise ValueError(f"{key} 必須為整數")
            elif not isinstance(value, str):
                raise ValueError(f"{key} 必須為字串")
    except (OSError, ValueError) as exc:
        first.error(str(exc))
    p = argparse.ArgumentParser(parents=[first],
                                description="ECG（Arduino 序列埠 / AD3）→ 即時 R 波事件 → Unity（本機 UDP）")
    p.add_argument("--source", choices=["simulate", "ad3", "serial"])
    p.add_argument("--list-devices", action="store_true", help="列出 SDK 裝置，不啟動擷取")
    p.add_argument("--list-ports", action="store_true", help="列出序列埠，不啟動擷取")
    p.add_argument("--no-game-text", dest="game_text", action="store_false",
                   default=argparse.SUPPRESS,
                   help="只送 JSON，不送 BCI Darts 遊戲用的純文字 beat 訊息")
    p.add_argument("--record", action="store_true", default=argparse.SUPPRESS,
                   help="建立新的記錄資料夾，保存 ECG 和事件")
    p.add_argument("--no-viewer", dest="viewer", action="store_false", default=argparse.SUPPRESS,
                   help="不要自動開啟即時波形視窗")
    p.add_argument("--parent-pid", type=int, default=None,
                   help="這個行程 (遊戲) 結束時一起結束；由 BCI Darts 自動啟動時使用")
    for key, default in DEFAULTS.items():
        if key in ("source", "record", "game_text", "viewer"):
            continue
        kind = int if key in ("port", "channel", "device_index", "simulate_polarity",
                              "serial_baud", "adc_max") else float
        if key in ("host", "library_path", "log_dir", "serial_port", "serial_format"):
            kind = str
        p.add_argument("--" + key.replace("_", "-"), type=kind, default=argparse.SUPPRESS)
    p.set_defaults(**settings)
    args = p.parse_args(argv)
    if args.source not in ("simulate", "ad3", "serial"):
        p.error("source 必須為 simulate、ad3 或 serial")
    if args.serial_format not in ("ascii", "packet"):
        p.error("serial_format 必須為 ascii 或 packet")
    if args.source == "serial" and not args.serial_port:
        p.error("serial 模式必須指定 --serial-port，例如 --serial-port COM5（可用 --list-ports 查看）")
    if not 300 <= args.serial_baud <= 2_000_000 or not 1 <= args.adc_max <= 2 ** 24:
        p.error("serial_baud 必須在 300～2000000；adc_max 必須在 1～16777216")
    if args.vref_v <= 0 or not 0 <= args.serial_reset_wait_s <= 30:
        p.error("vref_v 必須 > 0；serial_reset_wait_s 必須在 0～30 秒")
    if not 1 <= args.port <= 65535 or args.channel not in (1, 2):
        p.error("port 必須在 1～65535；channel 為 1 或 2")
    for key in ("sample_rate_hz", "range_v", "offset_v", "poll_ms", "warmup_s", "min_peak_v",
                "refractory_s", "confirmation_s", "max_rr_s", "max_step_v", "max_backlog_s",
                "status_interval_s", "simulate_bpm", "simulate_amplitude_v", "duration",
                "vref_v", "serial_reset_wait_s"):
        if not math.isfinite(getattr(args, key)):
            p.error(f"{key} 必須為有限數值")
    if not 0.15 <= args.max_backlog_s <= 1 or not 0.01 <= args.poll_ms <= 50:
        p.error("max_backlog_s 必須在 0.15～1；poll_ms 必須在 0.01～50")
    if not 0.1 <= args.status_interval_s <= 1 or args.range_v <= 0 or args.duration < 0:
        p.error("status_interval_s 必須在 0.1～1；range_v > 0；duration >= 0")
    if not 30 <= args.simulate_bpm <= 200 or args.simulate_amplitude_v <= 0 or args.simulate_polarity not in (-1, 1):
        p.error("模擬 BPM 為 30～200，振幅 > 0，polarity 為 -1 或 1")
    if args.device_index is not None and args.device_index < 0:
        p.error("device_index 必須為非負整數")
    return args


def detector_from_args(args, fs):
    return QRSDetector(fs=fs, **{key: getattr(args, key) for key in (
        "warmup_s", "min_peak_v", "refractory_s", "confirmation_s", "max_rr_s",
        "max_step_v", "rail_min_v", "rail_max_v")})


def main(argv=None):
    # 主控台或管線編碼不支援某些字 (例如 cp950 沒有 ♥) 時用 ? 代替，不能讓顯示讓擷取中斷
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(errors="replace")
        except (AttributeError, ValueError):
            pass
    args = arguments(argv)
    output = log = engine = viewer = None
    try:
        if args.list_ports:
            print(json.dumps(list_serial_ports(), ensure_ascii=False, indent=2))
            return 0
        if args.list_devices:
            devices = DwfLibrary(args.library_path).devices()
            print(json.dumps(devices, ensure_ascii=False, indent=2))
            return 0
        # Validate detector before opening or changing device settings.
        detector_from_args(args, args.sample_rate_hz)
        output = UDPOutput(args.host, args.port, args.game_text)
        if args.source == "simulate":
            source = SimulatedSource(args.sample_rate_hz, args.simulate_bpm,
                                     amplitude=args.simulate_amplitude_v, polarity=args.simulate_polarity)
        elif args.source == "serial":
            if args.serial_port.lower() == "auto":
                args.serial_port = find_arduino_port(list_serial_ports())
                print(f"自動選擇 Arduino 序列埠：{args.serial_port}", flush=True)
            source = SerialSource(args.sample_rate_hz, args.serial_port, args.serial_baud,
                                  args.vref_v, args.adc_max, args.serial_format,
                                  args.serial_reset_wait_s, args.poll_ms)
        else:
            source = AD3Source(args.sample_rate_hz, args.channel - 1, args.range_v,
                               args.offset_v, args.device_index, args.library_path, args.poll_ms)
        print(f"ECG → Unity | source={args.source} | UDP {args.host}:{args.port}", flush=True)
        print("Ctrl+C 停止。Unity 尚未接收也可以先執行。"
          + ("" if args.game_text else " （已關閉遊戲用純文字訊息）"), flush=True)
        if args.source == "serial":
            print(f"等待 Arduino 重新啟動 {args.serial_reset_wait_s:g} 秒；"
                  "序列監控視窗 / 序列繪圖家必須先關閉。人體連接前須確認電氣隔離。", flush=True)
        if args.source == "ad3":
            print("請先以 ECG 模擬訊號測試；人體連接前須確認電氣隔離。正在連接 AD3…", flush=True)
        with source:
            detector = detector_from_args(args, source.fs)
            if args.source == "ad3":
                # Respect actual ADC range even if physiological frontend rail settings are omitted.
                low, high = source.offset_v - source.range_v / 2, source.offset_v + source.range_v / 2
                margin = source.range_v * 0.002
                detector.rail_min_v = max(low + margin, args.rail_min_v) if args.rail_min_v is not None else low + margin
                detector.rail_max_v = min(high - margin, args.rail_max_v) if args.rail_max_v is not None else high - margin
                if detector.rail_min_v >= detector.rail_max_v:
                    raise ValueError("指定的 rail 電壓範圍與 AD3 實際輸入範圍沒有交集")
                print(f"AD3 實際範圍：{low:g}～{high:g} V；輸入若被截波，請調整 range_v / offset_v", flush=True)
            if args.source == "serial":
                # ADC 的 0 與滿刻度就是前端飽和邊界，貼在邊界的資料視為截波。
                margin = args.vref_v * 0.002
                detector.rail_min_v = max(margin, args.rail_min_v) if args.rail_min_v is not None else margin
                detector.rail_max_v = (min(args.vref_v - margin, args.rail_max_v)
                                       if args.rail_max_v is not None else args.vref_v - margin)
                if detector.rail_min_v >= detector.rail_max_v:
                    raise ValueError("指定的 rail 電壓範圍與 ADC 輸入範圍沒有交集")
                print(f"ADC 0～{args.adc_max} 對應 0～{args.vref_v:g} V，每階 "
                      f"{args.vref_v / args.adc_max * 1000:.2f} mV；"
                      f"R 峰門檻 {args.min_peak_v:g} V（約 {args.min_peak_v / (args.vref_v / args.adc_max):.0f} 階）",
                      flush=True)
            if args.record:
                root = Path(args.log_dir)
                if not root.is_absolute():
                    root = args.config.resolve().parent / root
                metadata = {k: str(v) if isinstance(v, Path) else v for k, v in vars(args).items()}
                metadata.update(actual_sample_rate_hz=source.fs, source_name=source.name,
                                session_id=output.session_id)
                log = SessionLog(root, metadata)
                print(f"記錄位置：{log.path}", flush=True)
            if args.viewer:
                rail = ((detector.rail_min_v, detector.rail_max_v)
                        if detector.rail_min_v is not None and detector.rail_max_v is not None else None)
                viewer = ViewerLink(source.fs, args.source, rail, args.viewer_seconds,
                                    report=lambda text: print(text, flush=True))

            def display(packet):
                if viewer:
                    viewer.packet(packet)
                if packet["type"] == "heartbeat":
                    rate = f'{packet["bpm"]:.1f}' if packet["rr_valid"] else "等待下一拍"
                    print(f'♥ #{packet["beat_id"]}  R={packet["r_time_s"]:.3f}s  '
                          f'BPM={rate}  偵測延遲={packet["detector_delay_ms"]:.1f}ms', flush=True)
                elif packet["state"] in ("data_gap", "backlog_discarded", "read_stall", "processing_stall", "no_data", "error", "stopped"):
                    print(f'[狀態] {packet["state"]}', flush=True)
            engine = BridgeEngine(detector, output, args.source, args.max_backlog_s, log, display)
            print(f"已啟動：{source.name}；實際取樣率 {source.fs:g} Hz；暖機 {args.warmup_s:g} 秒", flush=True)
            engine.status()
            begin, next_status = time.monotonic(), time.monotonic()
            next_parent_check = begin
            rate_checked = False
            while args.duration == 0 or time.monotonic() - begin < args.duration:
                if "quit" in output.commands():
                    print("遊戲要求結束 (quit)。", flush=True)
                    break
                if args.parent_pid and time.monotonic() >= next_parent_check:
                    next_parent_check = time.monotonic() + PARENT_CHECK_INTERVAL_S
                    if not process_alive(args.parent_pid):
                        print("遊戲已結束，停止。", flush=True)
                        break
                batch = source.read()
                engine.process(batch)
                if viewer:
                    viewer.batch(batch)
                now = time.monotonic()
                if now >= next_status:
                    engine.status(now)
                    if log:
                        log.flush()
                    next_status = now + args.status_interval_s
                if not rate_checked and args.source == "serial" and now - begin >= 10:
                    rate_checked = True
                    actual = source.measured_fs()
                    if actual is None:
                        print("[速率] 10 秒內沒有收到足夠樣本，請檢查 Arduino 是否在送資料。", flush=True)
                    else:
                        drift = abs(actual - source.fs) / source.fs
                        note = "" if drift <= 0.05 else (
                            f"  ← 偏離設定值 {drift * 100:.0f}%，BPM 會同比例失準；"
                            f"請改用 --sample-rate-hz {actual:.0f}，或檢查是否掉資料")
                        print(f"[速率] 實際約 {actual:.1f} Hz，設定 {source.fs:g} Hz{note}", flush=True)
        return 0
    except KeyboardInterrupt:
        return 0
    except (DwfError, ValueError, OSError, ImportError) as exc:
        if engine:
            # Bypass a potentially failed recorder so the game still receives invalidity.
            output.send(dict(type="status", valid=False, state="error", message=str(exc),
                             source=args.source, sample_rate_hz=engine.detector.fs))
        print(f"錯誤：{exc}", file=sys.stderr, flush=True)
        return 1
    finally:
        try:
            if engine:
                engine.stopped = True
                try:
                    engine.status()
                except OSError:
                    # Logging or redirected console may be unavailable at shutdown.
                    pass
        finally:
            if viewer:
                viewer.close()
            try:
                if log:
                    log.close()
            finally:
                if output:
                    output.close()
