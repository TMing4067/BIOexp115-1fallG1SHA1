// 外部訊號來源：用 UDP 接收文字訊息（預設 127.0.0.1:5005）。
// 你們的 Python 分析程式 (ECG R 波偵測、EEG 分類器、Beam Eye Tracker) 只要送出下列文字即可：
//
//   gaze 0.52 0.31     視線位置，x y 皆為 0~1，原點在螢幕「左上角」(一般眼動儀慣例)
//   focus 0.8          專注度 0~1 (分類器只有兩類時送 0 或 1 即可，遊戲端會平滑)
//   beat               偵測到一次 R 波 (心跳)
//   bpm 72             目前心率 (可省略，遊戲會由 beat 間隔自行估算)
//   blink              偵測到一次刻意眨眼
//   eeg ok             EEG 狀態 (brainlink_focus/game_bridge.py 每 0.25 秒送一次)，例如
//                      eeg warming_up 0.4 / eeg calibrating Relax 0.35 ok / eeg poor_signal /
//                      eeg searching busy (尚未連上頭戴：scanning、not_found、busy = 被其他程式占用、lost)
//   eeg calibrated ok  EEG 個人校正結束 (ok = 良好，poor = 建議重新校正，failed = 未完成，
//                      cancelled = 玩家取消，沿用原本的校正)
//   hand tracking      手部追蹤狀態 (hand_unity_bridge/hand_bridge.py 每 0.25 秒送一次)：
//                      tracking、no_hand、no_camera、error、stopped；瞄準座標用 gaze 送
//   ecg tracking serial  ECG 狀態與訊號來源 (ecg_unity_bridge 每 0.5 秒送一次)：warmup、
//                      waiting_for_beat、tracking、no_recent_beat…、stopped；來源 serial / ad3 / simulate
//
// 一個封包可包含多行。數字請用小數點 (.)。
//
// 遊戲回傳給 EEG 程式 (送 eeg 訊息的那個位址與埠) 的指令，見 SendToEeg()：
//   calibrate          主選單按 E：請 game_bridge.py 立刻重新做個人校正
//   calibrate cancel   校正中按 Esc：取消校正
//   quit               遊戲結束：請 game_bridge.py 結束 (EegBridgeLauncher)
// 手部追蹤與 ECG 程式也一樣在遊戲結束時收到 quit (SendToHand / SendToEcg，HandBridgeLauncher / EcgBridgeLauncher)。
using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace BciDarts
{
    public class UdpSignalReceiver : MonoBehaviour
    {
        public BioSignalHub hub;
        public int port = 5005;

        /// <summary>最近一次收到封包的 Time.time。</summary>
        public float LastPacketTime { get; private set; } = -999f;
        public bool Listening { get; private set; }

        /// <summary>已收到 EEG 程式的訊息，可以用 SendToEeg() 回傳指令。</summary>
        public bool HasEegSender { get { return eegSender != null; } }
        /// <summary>已收到手部追蹤程式的訊息，可以用 SendToHand() 回傳指令。</summary>
        public bool HasHandSender { get { return handSender != null; } }
        /// <summary>已收到 ECG 程式的訊息，可以用 SendToEcg() 回傳指令。</summary>
        public bool HasEcgSender { get { return ecgSender != null; } }

        UdpClient client;
        Thread thread;
        volatile bool running;
        readonly ConcurrentQueue<Packet> queue = new ConcurrentQueue<Packet>();
        IPEndPoint packetSender;    // Update() 正在處理的封包的來源
        IPEndPoint eegSender;       // 最近一個送 eeg 訊息的程式 (game_bridge.py)
        IPEndPoint handSender;      // 最近一個送 hand 訊息的程式 (hand_bridge.py)
        IPEndPoint ecgSender;       // 最近一個送 ecg 訊息的程式 (ecg_unity_bridge/run.py)

        struct Packet { public string text; public IPEndPoint from; }
        static readonly char[] LineSep = { '\n', '\r', ';' };
        static readonly char[] TokenSep = { ' ', '\t', ',' };

        void OnEnable()
        {
            try
            {
                client = new UdpClient(port);
                running = true;
                thread = new Thread(ReceiveLoop);
                thread.IsBackground = true;
                thread.Start();
                Listening = true;
            }
            catch (Exception e)
            {
                Listening = false;
                Debug.LogWarning("[BciDarts] 無法開啟 UDP 埠 " + port + "：" + e.Message);
            }
        }

        void OnDisable()
        {
            running = false;
            Listening = false;
            try { if (client != null) client.Close(); } catch (Exception) { }
            client = null;
            try { if (thread != null) thread.Join(200); } catch (Exception) { }
            thread = null;
        }

        void ReceiveLoop()
        {
            IPEndPoint ep = new IPEndPoint(IPAddress.Any, 0);
            while (running)
            {
                try
                {
                    byte[] data = client.Receive(ref ep);
                    queue.Enqueue(new Packet { text = Encoding.UTF8.GetString(data), from = new IPEndPoint(ep.Address, ep.Port) });
                }
                catch (Exception)
                {
                    if (!running) break;
                    Thread.Sleep(5);
                }
            }
        }

        void Update()
        {
            Packet packet;
            while (queue.TryDequeue(out packet))
            {
                LastPacketTime = Time.time;
                packetSender = packet.from;
                string[] lines = packet.text.Split(LineSep, StringSplitOptions.RemoveEmptyEntries);
                for (int i = 0; i < lines.Length; i++) Handle(lines[i]);
            }
            packetSender = null;
        }

        /// <summary>回傳一行指令給 EEG 程式 (例如 "calibrate")。尚未收到 EEG 訊息或送出失敗時回傳 false。</summary>
        public bool SendToEeg(string line) { return SendTo(eegSender, line, "EEG 程式"); }

        /// <summary>回傳一行指令給手部追蹤程式 (例如 "quit")。尚未收到 hand 訊息或送出失敗時回傳 false。</summary>
        public bool SendToHand(string line) { return SendTo(handSender, line, "手部追蹤程式"); }

        /// <summary>回傳一行指令給 ECG 程式 (例如 "quit")。尚未收到 ecg 訊息或送出失敗時回傳 false。</summary>
        public bool SendToEcg(string line) { return SendTo(ecgSender, line, "ECG 程式"); }

        bool SendTo(IPEndPoint to, string line, string name)
        {
            if (client == null || to == null) return false;
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(line);
                client.Send(data, data.Length, to);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[BciDarts] 無法送出指令給" + name + "：" + e.Message);
                return false;
            }
        }

        /// <summary>處理一行文字訊息 (public：其他腳本或測試也可以直接送訊息進來)。</summary>
        public void Handle(string line)
        {
            if (hub == null) return;
            string[] t = line.Trim().Split(TokenSep, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length == 0) return;
            float a, b;
            switch (t[0].ToLowerInvariant())
            {
                case "gaze":
                    if (t.Length >= 3 && Num(t[1], out a) && Num(t[2], out b))
                        hub.PushGaze(SignalSource.External, new Vector2(a, 1f - b)); // 左上原點 → 左下原點
                    break;
                case "focus":
                    if (t.Length >= 2 && Num(t[1], out a))
                        hub.PushFocus(SignalSource.External, a);
                    break;
                case "bpm":
                    if (t.Length >= 2 && Num(t[1], out a))
                        hub.PushBpm(SignalSource.External, a);
                    break;
                case "beat":
                    if (t.Length >= 2 && Num(t[1], out a))
                        hub.PushBpm(SignalSource.External, a);
                    hub.PushBeat(SignalSource.External);
                    break;
                case "blink":
                    hub.PushBlink(SignalSource.External);
                    break;
                case "eeg":
                    if (t.Length < 2) break;
                    if (packetSender != null) eegSender = packetSender;
                    string status = t[1].ToLowerInvariant();
                    if (status == "calibrated")         // eeg calibrated ok|poor|failed
                        hub.PushEegCalibrated(t.Length >= 3 ? t[2].ToLowerInvariant() : "ok");
                    else if (status == "searching")     // eeg searching <scanning|not_found|busy|lost>
                        hub.PushEegStatus(status, 0f, "", t.Length >= 3 ? t[2].ToLowerInvariant() : "");
                    else if (status == "calibrating")   // eeg calibrating <Relax|Focus> <進度> <訊號狀態>
                        hub.PushEegStatus(status, t.Length >= 4 && Num(t[3], out a) ? a : 0f,
                            t.Length >= 3 ? t[2] : "", t.Length >= 5 ? t[4].ToLowerInvariant() : "");
                    else                                // eeg <狀態> [進度]
                        hub.PushEegStatus(status, t.Length >= 3 && Num(t[2], out a) ? a : 0f, "", "");
                    break;
                case "hand":
                    if (t.Length < 2) break;
                    if (packetSender != null) handSender = packetSender;
                    hub.PushHandStatus(t[1].ToLowerInvariant());
                    break;
                case "ecg":                             // ecg <狀態> [來源 serial|ad3|simulate]
                    if (t.Length < 2) break;
                    if (packetSender != null) ecgSender = packetSender;
                    hub.PushEcgStatus(t[1].ToLowerInvariant(), t.Length >= 3 ? t[2].ToLowerInvariant() : "");
                    break;
            }
        }

        static bool Num(string s, out float v)
        {
            return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }
    }
}
