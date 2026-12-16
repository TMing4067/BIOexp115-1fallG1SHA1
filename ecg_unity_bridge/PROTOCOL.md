# ECG Unity UDP Protocol v1

Transport: one UTF-8 JSON object per UDP datagram. Default destination is IPv4 loopback `127.0.0.1:5005`. No newline is required. The source UDP port is ephemeral. One receiver binds the destination; the sender does not require a receiver to be running.

## Common fields

| Field | Type | Meaning |
|---|---|---|
| `protocol` | string | Always `ecg-unity` |
| `version` | integer | Always `1` |
| `type` | string | `heartbeat` or `status` |
| `session_id` | string | Random UUID, changes each time the sender starts |
| `sequence` | integer | Increases across all datagrams in a session, including statuses |
| `sent_unix_ms` | integer | Host wall-clock send time in milliseconds; for local stale-message checks, not RR calculation |
| `source` | string | `simulate` or `ad3` |
| `sample_rate_hz` | number | Actual acquisition rate, read back from hardware in AD3 mode |
| `valid` | boolean | Whether this event/state is currently valid |

## Heartbeat

Example numbers are illustrative; delay fields vary.

```json
{
  "protocol": "ecg-unity",
  "version": 1,
  "type": "heartbeat",
  "session_id": "b8ce1242-ea5d-456f-9176-8983ac98915a",
  "sequence": 12,
  "sent_unix_ms": 1794614400000,
  "source": "ad3",
  "sample_rate_hz": 1000.0,
  "valid": true,
  "beat_id": 3,
  "r_sample_index": 3700,
  "r_time_s": 3.7,
  "detected_time_s": 3.778,
  "detector_delay_ms": 78.0,
  "dispatch_delay_ms": 79.2,
  "rr_valid": true,
  "rr_ms": 800.0,
  "bpm": 75.0,
  "amplitude_v": 0.58,
  "snr": 12.5
}
```

`beat_id` increases once per confirmed beat, even after a data gap. De-duplicate using `(session_id, beat_id)`. `sequence` additionally lets the receiver reject reordered messages. Neither field persists across application runs.

`r_sample_index` is a zero-based global acquisition sample index, not a per-chunk index. Lost samples advance this index; samples marked corrupt do not advance it twice. `r_time_s = r_sample_index / sample_rate_hz`.

`detected_time_s` refers to the sample at which the causal algorithm confirmed the beat. `detector_delay_ms = (detected_time_s - r_time_s) * 1000`. This does not include hardware/frontend group delay or USB/OS scheduling.

`dispatch_delay_ms` additionally estimates waiting for the end of the current batch and time spent processing this batch. It is **not a measured end-to-end latency**. The bridge discards stale batches and clears the detector after data gaps or stalls, instead of bursting old heartbeat events.

The first beat after startup, a data gap, clipping/reset, or a long period without a beat has `rr_valid=false`, `rr_ms=0`, and `bpm=0`. **This beat is still valid and can trigger one target impulse.** Zero BPM in this case means unknown, not an actual measured zero heart rate.

`amplitude_v` is the signed amplitude in the baseline-removed, amplified input waveform; it is not calibrated electrode voltage. `snr` is an internal envelope-to-noise estimate, not a standardized signal-quality score.

## Status

```json
{
  "protocol": "ecg-unity",
  "version": 1,
  "type": "status",
  "session_id": "b8ce1242-ea5d-456f-9176-8983ac98915a",
  "sequence": 13,
  "sent_unix_ms": 1794614400500,
  "source": "ad3",
  "sample_rate_hz": 1000.0,
  "state": "tracking",
  "valid": true,
  "beat_id": 3,
  "rr_valid": true,
  "rr_ms": 800.0,
  "bpm": 75.0,
  "send_errors": 0
}
```

Statuses are sent every 0.5 seconds by default, immediately after detected acquisition gaps/stalls, and at shutdown. Do not trigger a target from status messages. Additional diagnostic fields may appear; ignore unknown fields.

States include `warmup`, `waiting_for_beat`, `tracking`, `invalid_or_clipped`, `voltage_step`, `interference`, `no_recent_beat`, `data_gap`, `backlog_discarded`, `read_stall`, `processing_stall`, `no_data`, `error`, and `stopped`. Only `tracking` may have `valid=true`. Invalid states invalidate any previously displayed BPM/RR until updated. A generic invalid status may omit RR/BPM fields.

`valid` is software tracking state, not proof of electrode contact or medical signal validity. A flatline can remain in tracking state until `max_rr_s` expires. Applications should not interpret this as a medical alarm.

## Plain-text lines for BCI Darts

Unless `--no-game-text` is given, every JSON packet is followed by one plain-text line on the same socket,
for the BCI Darts game (`UdpSignalReceiver.cs`, which ignores JSON):

| JSON packet | Text line |
|---|---|
| heartbeat with valid RR | `beat <bpm>` (e.g. `beat 75.0`) |
| heartbeat without RR | `beat` |
| status | `ecg <state> <source>` (e.g. `ecg tracking serial`); display only, never a beat |

The game answers `quit` to the address the `ecg` lines come from when it closes; the bridge then stops
cleanly (sends a final `stopped` status). With `--parent-pid <pid>` it also stops when that process exits.

## Receiver behavior

The included Unity component uses background socket I/O and invokes events in `Update()`. It rejects duplicates, out-of-order messages, old sessions, unsupported versions, invalid beats, and packets older than 250 ms by default. It also bounds its incoming queue, so a stalled game does not replay an unbounded backlog. Sender and Unity must run on the same computer for the wall-clock freshness check.

UDP does not guarantee delivery. There are no acknowledgments or retries: a late target impulse is intentionally not replayed. `MissingMessages` / `MissingBeats` on the receiver help diagnose missing packets. The receiver can start after the sender and will accept the next fresh packet.

If no fresh messages arrive for 1.5 seconds, the receiver clears `Connected`, `SignalValid`, and `LastHeartbeat`. An invalid source status also clears the last valid beat. Normal Unity frame scheduling still adds display delay.

The bundled component binds **IPv4 `127.0.0.1`**. Keep that sender destination for this component. `r_time_s` and Unity's `Time.time` have different origins; do not subtract them without a separate synchronization/calibration scheme.
