// 賽後生理數據報告的記錄：每場比賽 (所有模式) 從開始到結束。
//   每 0.1 秒 (unscaled 時間，不受慢動作影響) 一筆：時間、原始 / 遊戲使用的專注度、BPM、EEG / ECG 狀態、遊戲狀態、訊號來源。
//   每次心跳的時間；每一鏢的詳細資料 (射出瞬間的專注度與 BPM、目標區、瞄準點、落點、分區、得分、結果、結束區、慢動作)。
//   訊號來源是模擬 (鍵盤模擬，或 ECG 程式的模擬心電) 時明確標示，報告上顯示「模擬」。
//   存檔：<persistentDataPath>/reports/<日期時間>/ samples.csv、darts.csv、beats.csv、summary.json
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace BciDarts
{
    public class MatchSample
    {
        public float t, focusRaw, focusGame, bpm;
        public string eeg, ecg, state, focusSource, heartSource;
        public bool focusSim, heartSim;
    }

    public class DartRecord
    {
        public bool cpu;
        public string mode;
        public int round, index;          // index 1～3
        public float t, focusRaw, focusGame, bpm, zoneRadius;
        public Vector2 aim, landing;
        public string zone;
        public int score;                 // 01 = 這鏢的分數；Cricket = 有效標記
        public int points;                // Cricket 得分 (01 同 score)
        public string result;             // 爆鏢、封閉、出界…
        public bool checkout, slowMotion;
        public bool focusSim, heartSim;
    }

    [Serializable]
    public class MatchSummary
    {
        public string mode, settings, started, result, saveFolder;
        public float durationSeconds;
        public int rounds, playerDarts;
        public string mainResult;
        public float playerAvgFocus = -1f, playerAvgBpm = -1f, minBpm = -1f, maxBpm = -1f;
        public string focusSource, heartSource, aimSource, blinkSource;
        public bool focusSimulated, heartSimulated;
        public string sentence;
        public int beats, samples;
    }

    public class MatchRecorder
    {
        public const float SampleInterval = 0.1f;

        public readonly List<MatchSample> samples = new List<MatchSample>();
        public readonly List<float> beats = new List<float>();
        public readonly List<DartRecord> darts = new List<DartRecord>();
        public bool Recording { get; private set; }
        public string Mode { get; private set; }
        public string Settings { get; private set; }
        public DateTime Started { get; private set; }
        public float Duration { get { return Recording ? Time.unscaledTime - t0 : endT; } }
        float t0, nextSample, endT;

        public void Begin(string mode, string settings)
        {
            samples.Clear(); beats.Clear(); darts.Clear();
            Mode = mode;
            Settings = settings;
            Started = DateTime.Now;
            t0 = Time.unscaledTime;
            nextSample = 0f;
            Recording = true;
        }

        public void Stop()
        {
            if (!Recording) return;
            endT = Time.unscaledTime - t0;
            Recording = false;
        }

        /// <summary>比賽中途離開：丟棄這場的資料 (不存檔、不顯示報告)。</summary>
        public void Abort() { Recording = false; }

        public float Now { get { return Time.unscaledTime - t0; } }

        /// <summary>每幀呼叫：到了取樣時間就記一筆 (每 0.1 秒)。</summary>
        public void Tick(Func<MatchSample> snapshot)
        {
            if (!Recording) return;
            float now = Now;
            if (now < nextSample) return;
            MatchSample s = snapshot();
            s.t = now;
            samples.Add(s);
            nextSample = Mathf.Max(nextSample + SampleInterval, now - SampleInterval);
        }

        public void Beat() { if (Recording) beats.Add(Now); }

        public void AddDart(DartRecord d) { if (Recording) darts.Add(d); }

        // ------------------------------------------------------------ 統計

        public List<DartRecord> PlayerDarts
        {
            get { List<DartRecord> l = new List<DartRecord>(); foreach (DartRecord d in darts) if (!d.cpu) l.Add(d); return l; }
        }

        public bool AnyFocusSimulated { get { foreach (MatchSample s in samples) if (s.focusSim) return true; foreach (DartRecord d in darts) if (d.focusSim) return true; return false; } }
        public bool AnyHeartSimulated { get { foreach (MatchSample s in samples) if (s.heartSim) return true; foreach (DartRecord d in darts) if (d.heartSim) return true; return false; } }

        /// <summary>
        /// 一句話總結：比較高專注 (≥ 70%) 與低專注 (&lt; 40%) 的鏢的平均成績。兩組都至少 3 鏢才下結論，
        /// 否則改比較中位數上下兩半 (各至少 4 鏢)；再不夠就說資料不足，不硬下結論。
        /// </summary>
        public string Sentence(string unit)
        {
            List<DartRecord> p = PlayerDarts;
            if (p.Count < 6) return L.T("這場只有 " + p.Count + " 鏢，資料不足以比較專注度與" + unit + "。",
                                        "Only " + p.Count + " darts this match: not enough data to compare focus and " + unit + ".");
            List<int> hi = new List<int>(), lo = new List<int>();
            foreach (DartRecord d in p)
            {
                if (d.focusGame >= 0.7f) hi.Add(d.score);
                else if (d.focusGame < 0.4f) lo.Add(d.score);
            }
            if (hi.Count >= 3 && lo.Count >= 3)
            {
                float a = Avg(hi), b = Avg(lo);
                if (L.En)
                    return "With focus above 70% your average " + unit + " was " + a.ToString("0.#") + "; below 40% it was " +
                           (a >= b ? "only " : "") + b.ToString("0.#") + " (" + hi.Count + " / " + lo.Count + " darts).";
                return "專注度高於 70% 時，你的平均" + unit + "是 " + a.ToString("0.#") + "；低於 40% 時" +
                       (a >= b ? "只有 " : "是 ") + b.ToString("0.#") + "（各 " + hi.Count + " / " + lo.Count + " 鏢）。";
            }
            // 專注度沒有分得那麼開：用中位數分成兩半
            List<DartRecord> sorted = new List<DartRecord>(p);
            sorted.Sort((x, y) => x.focusGame.CompareTo(y.focusGame));
            int half = sorted.Count / 2;
            if (half >= 4 && sorted[sorted.Count - 1].focusGame - sorted[0].focusGame > 0.1f)
            {
                List<int> l = new List<int>(), h = new List<int>();
                for (int i = 0; i < half; i++) l.Add(sorted[i].score);
                for (int i = sorted.Count - half; i < sorted.Count; i++) h.Add(sorted[i].score);
                float mid = sorted[half].focusGame;
                float a = Avg(h), b = Avg(l);
                if (L.En)
                    return "Your higher-focus half of darts (about " + Mathf.RoundToInt(mid * 100f) + "% and up) averaged " + unit + " " + a.ToString("0.#") +
                           ", the lower half " + b.ToString("0.#") + (Mathf.Abs(a - b) < 0.5f ? ": about the same." : ".");
                return "專注度較高的一半鏢（約 " + Mathf.RoundToInt(mid * 100f) + "% 以上）平均" + unit + " " + a.ToString("0.#") +
                       "，較低的一半 " + b.ToString("0.#") + (Mathf.Abs(a - b) < 0.5f ? "，兩者差不多。" : "。");
            }
            return L.T("這場的專注度幾乎沒有變化，無法比較專注度與" + unit + "的關係。",
                       "Your focus barely changed this match, so focus and " + unit + " can't be compared.");
        }

        static float Avg(List<int> l) { float s = 0f; foreach (int v in l) s += v; return l.Count > 0 ? s / l.Count : 0f; }

        public void BpmRange(out float min, out float max)
        {
            min = float.MaxValue; max = float.MinValue;
            foreach (MatchSample s in samples) { if (s.bpm <= 0f) continue; min = Mathf.Min(min, s.bpm); max = Mathf.Max(max, s.bpm); }
            if (min > max) { min = -1f; max = -1f; }
        }

        // ------------------------------------------------------------ 存檔

        static string F(float v) { return v.ToString("0.###", CultureInfo.InvariantCulture); }
        static string Csv(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.IndexOfAny(new[] { ',', '"', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
        }

        /// <summary>存到 persistentDataPath/reports/日期時間/；回傳資料夾路徑，失敗時拋出例外由呼叫者處理。</summary>
        public string Save(MatchSummary summary)
        {
            string root = Path.Combine(Application.persistentDataPath, "reports");
            string folder = Path.Combine(root, Started.ToString("yyyy-MM-dd_HH-mm-ss"));
            int n = 2;
            while (Directory.Exists(folder)) folder = Path.Combine(root, Started.ToString("yyyy-MM-dd_HH-mm-ss") + "_" + n++);
            Directory.CreateDirectory(folder);
            summary.saveFolder = folder;

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("time_s,focus_raw,focus_game,bpm,eeg_status,ecg_status,game_state,focus_source,heart_source,focus_simulated,heart_simulated");
            foreach (MatchSample s in samples)
                sb.Append(F(s.t)).Append(',').Append(F(s.focusRaw)).Append(',').Append(F(s.focusGame)).Append(',').Append(F(s.bpm)).Append(',')
                  .Append(Csv(s.eeg)).Append(',').Append(Csv(s.ecg)).Append(',').Append(Csv(s.state)).Append(',')
                  .Append(Csv(s.focusSource)).Append(',').Append(Csv(s.heartSource)).Append(',')
                  .Append(s.focusSim ? 1 : 0).Append(',').Append(s.heartSim ? 1 : 0).AppendLine();
            File.WriteAllText(Path.Combine(folder, "samples.csv"), sb.ToString(), new UTF8Encoding(true));

            sb.Length = 0;
            sb.AppendLine("thrower,mode,round,dart,time_s,focus_raw,focus_game,bpm,zone_radius,aim_x,aim_y,land_x,land_y,zone,score,points,result,checkout_shown,slow_motion,focus_simulated,heart_simulated");
            foreach (DartRecord d in darts)
                sb.Append(d.cpu ? "cpu" : "player").Append(',').Append(Csv(d.mode)).Append(',').Append(d.round).Append(',').Append(d.index).Append(',')
                  .Append(F(d.t)).Append(',').Append(F(d.focusRaw)).Append(',').Append(F(d.focusGame)).Append(',').Append(F(d.bpm)).Append(',')
                  .Append(F(d.zoneRadius)).Append(',').Append(F(d.aim.x)).Append(',').Append(F(d.aim.y)).Append(',')
                  .Append(F(d.landing.x)).Append(',').Append(F(d.landing.y)).Append(',').Append(Csv(d.zone)).Append(',')
                  .Append(d.score).Append(',').Append(d.points).Append(',').Append(Csv(d.result)).Append(',')
                  .Append(d.checkout ? 1 : 0).Append(',').Append(d.slowMotion ? 1 : 0).Append(',')
                  .Append(d.focusSim ? 1 : 0).Append(',').Append(d.heartSim ? 1 : 0).AppendLine();
            File.WriteAllText(Path.Combine(folder, "darts.csv"), sb.ToString(), new UTF8Encoding(true));

            sb.Length = 0;
            sb.AppendLine("time_s");
            foreach (float b in beats) sb.AppendLine(F(b));
            File.WriteAllText(Path.Combine(folder, "beats.csv"), sb.ToString(), new UTF8Encoding(true));

            File.WriteAllText(Path.Combine(folder, "summary.json"), JsonUtility.ToJson(summary, true), new UTF8Encoding(false));
            return folder;
        }
    }
}
