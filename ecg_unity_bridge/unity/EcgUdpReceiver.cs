using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.Events;
using Debug = UnityEngine.Debug;

namespace EcgUnityBridge
{
    [Serializable]
    public sealed class EcgPacket
    {
        public string protocol;
        public int version;
        public string type;
        public string session_id;
        public long sequence;
        public long sent_unix_ms;
        public string source;
        public bool valid;
        public string state;
        public long beat_id;
        public long r_sample_index;
        public double sample_rate_hz;
        public double r_time_s;
        public double detected_time_s;
        public double detector_delay_ms;
        public double dispatch_delay_ms;
        public bool rr_valid;
        public double rr_ms;
        public double bpm;
        public double amplitude_v;
        public double snr;
    }

    // Attach this component to one GameObject. It does not move or modify the target.
    // Socket I/O runs on a worker; all Unity events run on the main thread in Update.
    public sealed class EcgUdpReceiver : MonoBehaviour
    {
        [SerializeField] private int port = 5005;
        [SerializeField, Min(0.05f)] private float maxEventAgeSeconds = 0.25f;
        [SerializeField, Min(0.5f)] private float connectionTimeoutSeconds = 1.5f;
        [SerializeField] private UnityEvent onHeartbeat = new UnityEvent();

        public event Action<EcgPacket> Heartbeat;
        public event Action<EcgPacket> StatusChanged;
        public bool Connected { get; private set; }
        public bool SignalValid { get; private set; }
        public string State { get; private set; } = "disconnected";
        public string Source { get; private set; }
        public EcgPacket LastHeartbeat { get; private set; }
        public long MissingMessages { get; private set; }
        public long MissingBeats { get; private set; }

        private struct Received
        {
            public string Json;
            public long Tick;
        }

        private readonly ConcurrentQueue<Received> incoming = new ConcurrentQueue<Received>();
        private readonly HashSet<string> retiredSessions = new HashSet<string>();
        private readonly Queue<string> retiredOrder = new Queue<string>();
        private UdpClient client;
        private Thread worker;
        private volatile bool running;
        private volatile string receiveError;
        private string session;
        private long lastSequence;
        private long lastBeatId;
        private long lastReceivedTick;
        private int queued;
        private const int QueueLimit = 128;

        private static double Age(long tick)
        {
            return (Stopwatch.GetTimestamp() - tick) / (double)Stopwatch.Frequency;
        }

        private void OnEnable()
        {
            receiveError = null;
            session = null;
            lastSequence = lastBeatId = lastReceivedTick = 0;
            MissingMessages = MissingBeats = 0;
            retiredSessions.Clear();
            retiredOrder.Clear();
            try
            {
                if (port < 1 || port > 65535)
                    throw new ArgumentOutOfRangeException(nameof(port));
                client = new UdpClient(AddressFamily.InterNetwork);
                client.Client.ReceiveTimeout = 250;
                client.Client.Bind(new IPEndPoint(IPAddress.Loopback, port));
                running = true;
                // Pass the socket reference so a later re-enable cannot redirect an old worker.
                UdpClient activeClient = client;
                worker = new Thread(() => ReceiveLoop(activeClient)) { IsBackground = true, Name = "ECG UDP" };
                worker.Start();
                State = "waiting_for_sender";
            }
            catch (Exception ex)
            {
                client?.Close();
                client = null;
                running = false;
                State = "socket_error";
                Debug.LogError("ECG UDP 無法啟動：" + ex.Message + "。請先關閉測試接收工具或其他接收元件。", this);
            }
        }

        private void ReceiveLoop(UdpClient activeClient)
        {
            var endpoint = new IPEndPoint(IPAddress.Loopback, 0);
            while (running)
            {
                try
                {
                    byte[] bytes = activeClient.Receive(ref endpoint);
                    if (!IPAddress.IsLoopback(endpoint.Address) || bytes.Length > 4096)
                        continue;
                    if (Interlocked.Increment(ref queued) > QueueLimit)
                    {
                        Interlocked.Decrement(ref queued);
                        continue;
                    }
                    incoming.Enqueue(new Received { Json = Encoding.UTF8.GetString(bytes), Tick = Stopwatch.GetTimestamp() });
                }
                catch (SocketException ex)
                {
                    if (ex.SocketErrorCode == SocketError.TimedOut) continue;
                    if (running) receiveError = ex.Message;
                    break;
                }
                catch (ObjectDisposedException) { break; }
            }
        }

        private static bool Finite(double x) { return !double.IsNaN(x) && !double.IsInfinity(x); }

        private void Update()
        {
            if (receiveError != null)
            {
                State = "socket_error";
                Connected = SignalValid = false;
                Debug.LogError("ECG UDP 接收停止：" + receiveError, this);
                receiveError = null;
                running = false;
            }
            for (int i = 0; i < QueueLimit && incoming.TryDequeue(out Received item); i++)
            {
                Interlocked.Decrement(ref queued);
                if (Age(item.Tick) > maxEventAgeSeconds) continue;
                EcgPacket packet;
                try { packet = JsonUtility.FromJson<EcgPacket>(item.Json); }
                catch (ArgumentException) { continue; }
                if (packet == null || packet.protocol != "ecg-unity" || packet.version != 1
                    || string.IsNullOrEmpty(packet.session_id) || packet.sequence <= 0
                    || (packet.type != "heartbeat" && packet.type != "status")) continue;
                // Both programs run on the same computer. This discards datagrams
                // that waited in the OS socket buffer before the receiving thread ran.
                long ageMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - packet.sent_unix_ms;
                if (ageMs > maxEventAgeSeconds * 1000 || ageMs < -1000) continue;
                if (retiredSessions.Contains(packet.session_id)) continue;
                if (packet.session_id != session)
                {
                    // Bounded history, while allowing arbitrarily many sender restarts.
                    // Packets older than this short history are also rejected by age.
                    if (session != null)
                    {
                        retiredSessions.Add(session);
                        retiredOrder.Enqueue(session);
                        if (retiredOrder.Count > 64) retiredSessions.Remove(retiredOrder.Dequeue());
                    }
                    session = packet.session_id;
                    lastSequence = lastBeatId = 0;
                    LastHeartbeat = null;
                    SignalValid = false;
                }
                if (packet.sequence <= lastSequence) continue;
                if (lastSequence > 0) MissingMessages += packet.sequence - lastSequence - 1;
                lastSequence = packet.sequence;
                lastReceivedTick = item.Tick;
                Connected = true;
                Source = packet.source;
                if (packet.type == "status")
                {
                    State = packet.state;
                    SignalValid = packet.valid;
                    if (!packet.valid) LastHeartbeat = null;
                    StatusChanged?.Invoke(packet);
                    continue;
                }
                if (!packet.valid || packet.beat_id <= lastBeatId
                    || !Finite(packet.r_time_s) || !Finite(packet.detector_delay_ms)
                    || !Finite(packet.dispatch_delay_ms) || packet.r_time_s < 0
                    || packet.detector_delay_ms < 0 || packet.dispatch_delay_ms < 0
                    || packet.dispatch_delay_ms > maxEventAgeSeconds * 1000
                    || (packet.rr_valid && (!Finite(packet.rr_ms) || !Finite(packet.bpm)
                                          || packet.rr_ms <= 0 || packet.bpm <= 0))) continue;
                if (lastBeatId > 0) MissingBeats += packet.beat_id - lastBeatId - 1;
                lastBeatId = packet.beat_id;
                LastHeartbeat = packet;
                SignalValid = true;
                State = "tracking";
                Heartbeat?.Invoke(packet);
                onHeartbeat.Invoke();
            }
            if (lastReceivedTick != 0 && Age(lastReceivedTick) > connectionTimeoutSeconds)
            {
                Connected = SignalValid = false;
                LastHeartbeat = null;
                State = "disconnected";
            }
        }

        private void OnDisable()
        {
            running = false;
            client?.Close();
            worker?.Join(500);
            worker = null;
            client = null;
            while (incoming.TryDequeue(out _)) { }
            queued = 0;
            Connected = SignalValid = false;
            LastHeartbeat = null;
            State = "disconnected";
        }
    }
}
