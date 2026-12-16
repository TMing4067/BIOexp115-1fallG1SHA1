// 電腦對手 (Hard / Pro)：出手誤差 = 以瞄準點為中心、每軸標準差 sigma 的 2D 高斯分布 (靶面單位)。
// Novice 仍是 DartsGame.CpuAim() 原本的規則，不經過這裡。
//
// 瞄準策略：讓「打完這局的期望回合數」最少。
//   1. 蒙地卡羅估計瞄準每個候選點 (紅心，及每個數字的三倍、雙倍、外側與內側單倍區中心) 時各種
//      得分的機率——命中率由 sigma 決定，所以越弱的電腦越會選大目標、越早做收尾的準備。
//   2. 動態規劃：turns[T] = 回合開始時剩 T 分，之後平均還要幾回合打完。回合內每一鏢都選讓
//      「本回合結束後剩餘分數的 turns」期望值最小的瞄準點；結鏢 = 0，爆鏢 = 退回回合開始的 T
//      (規則與 DartsGame.Turn() 相同，任意出 / 雙倍出)。turns[T] 也出現在自己的式子裡
//      (爆鏢或三鏢都沒得分時又回到 T)，用策略疊代解這個不動點。
//   3. 回合開始分數高於 MaxPlan 時離結鏢還遠，直接瞄準期望分數最高的點 (實際上是 20 的三倍區)。
//
// sigma 的校正 (腳本在 BCI_Darts/Tools/bot_calibration/，結果見 README 第四節)：
//   Hard = 0.076：在本鏢靶上以 DARTSLIVE 計分 (整個紅心 50 分) 時，80% STATS 的 01 約 129、
//          Cricket 約 4.54 MPR，兩者換算的 RATING 平均約 17.5 (Rt17 的中間；腳本 rt17.py)。
//          (之前的版本：Rt15 = 0.087、Rt12 = 0.106。)
//          (原本的 Rt12 版本為 0.106。)
//   Pro  = 0.039：在標準鋼鏢靶 (雙倍區外緣半徑 170 mm) 上 501 雙倍出的三鏢平均約 93
//          (PDC 世界排名約第 50 名的水準，每軸約 7.4 mm)，再依電子鏢靶 15.5 吋靶面 (半徑 196.85 mm)
//          與投擲距離 (2.44 m / 2.37 m) 換算成靶面單位。
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace BciDarts
{
    public enum CpuLevel { Novice, Hard, Pro }

    public class CpuBot
    {
        public const float HardSigma = 0.076f;
        public const float ProSigma = 0.039f;

        const int Samples = 4000;      // 每個瞄準點的蒙地卡羅次數
        const int MaxPlan = 360;       // 回合開始分數高於此值時只管得分 (打 T20)

        public readonly float sigma;
        public readonly bool doubleOut;

        /// <summary>瞄準表已算好 (Get() 在背景執行緒計算，約 0.1~1 秒)。</summary>
        public bool Ready { get { return ready; } }
        volatile bool ready;

        readonly List<Vector2> aims = new List<Vector2>();
        readonly List<string> aimNames = new List<string>();
        int[][] outScore;       // [瞄準點][結果] 得分
        bool[][] outDouble;     // 是否為雙倍區或內紅心 (雙倍出可結鏢)
        float[][] outProb;
        float[] meanScore;
        int scoringAim;
        double[] turns;         // turns[T]：回合開始剩 T 分時，平均還要幾回合打完

        // 回合內的值，對「回合開始剩 T 分」：u[d][T - r] = a + b × turns[T] (剩 r 分、還有 d 鏢)
        // 寫成 a + b·e 的形式，才能在 turns[T] 還不知道時解不動點。
        readonly double[][] ua = { null, new double[121], new double[61] };
        readonly double[][] ub = { null, new double[121], new double[61] };
        readonly object planLock = new object();

        static readonly Dictionary<string, CpuBot> cache = new Dictionary<string, CpuBot>();

        /// <summary>相同 sigma 與結鏢規則的電腦只計算一次；計算在背景執行緒進行，用 Ready 確認完成。</summary>
        public static CpuBot Get(float sigma, bool doubleOut)
        {
            string key = sigma.ToString("R") + (doubleOut ? "/D" : "/S");
            CpuBot bot;
            if (!cache.TryGetValue(key, out bot))
            {
                bot = new CpuBot(sigma, doubleOut);
                cache[key] = bot;
                Thread t = new Thread(() => bot.Build(12345));
                t.IsBackground = true;
                t.Start();
            }
            return bot;
        }

        CpuBot(float sigma, bool doubleOut)
        {
            this.sigma = Mathf.Max(0.001f, sigma);
            this.doubleOut = doubleOut;
        }

        /// <summary>同步建立 (測試用)。</summary>
        public CpuBot(float sigma, bool doubleOut, int seed) : this(sigma, doubleOut)
        {
            Build(seed);
        }

        void Build(int seed)
        {
            BuildAims();
            BuildOutcomes(new System.Random(seed));
            BuildPlan();
            ready = true;
        }

        /// <summary>剩 remaining 分、本回合還有 dartsLeft (1~3) 鏢、本回合開始時剩 turnStart 分時的瞄準點 (不含誤差)。</summary>
        public Vector2 Aim(int remaining, int dartsLeft, int turnStart)
        {
            return aims[AimIndex(remaining, dartsLeft, turnStart)];
        }

        public string AimName(int remaining, int dartsLeft, int turnStart)
        {
            return aimNames[AimIndex(remaining, dartsLeft, turnStart)];
        }

        /// <summary>實際落點 = 瞄準點 + 高斯誤差。</summary>
        public Vector2 Throw(int remaining, int dartsLeft, int turnStart, System.Random rng)
        {
            return Aim(remaining, dartsLeft, turnStart) + new Vector2(Gauss(rng), Gauss(rng)) * sigma;
        }

        /// <summary>打完這局的期望回合數 (回合開始剩 remaining 分)；超出規劃範圍時為 -1。</summary>
        public double ExpectedTurns(int remaining)
        {
            return remaining >= 0 && remaining <= MaxPlan ? turns[remaining] : -1;
        }

        int AimIndex(int remaining, int dartsLeft, int turnStart)
        {
            int d = Mathf.Clamp(dartsLeft, 1, 3);
            if (!ready || turnStart > MaxPlan || remaining <= 0 || remaining > turnStart ||
                turnStart - remaining > 60 * (3 - d))
                return scoringAim;
            lock (planLock)
            {
                double e = turns[turnStart];
                TurnValues(turnStart, e, d - 1);
                double a, b;
                return Best(remaining, d, turnStart, e, out a, out b);
            }
        }

        // ------------------------------------------------------------ 建表

        void BuildAims()
        {
            aims.Add(Vector2.zero); aimNames.Add("Bull");
            Ring[] rings = { Ring.Triple, Ring.Double, Ring.OuterSingle, Ring.InnerSingle };
            string[] prefix = { "T", "D", "S", "s" };
            for (int k = 0; k < rings.Length; k++)
                for (int i = 0; i < Board.Numbers.Length; i++)
                {
                    aims.Add(Board.Center(rings[k], Board.Numbers[i]));
                    aimNames.Add(prefix[k] + Board.Numbers[i]);
                }
        }

        void BuildOutcomes(System.Random rng)
        {
            int n = aims.Count;
            outScore = new int[n][]; outDouble = new bool[n][]; outProb = new float[n][];
            meanScore = new float[n];
            int[] counts = new int[61 * 2];
            for (int a = 0; a < n; a++)
            {
                System.Array.Clear(counts, 0, counts.Length);
                long sum = 0;
                for (int s = 0; s < Samples; s++)
                {
                    DartHit h = Board.Evaluate(aims[a] + new Vector2(Gauss(rng), Gauss(rng)) * sigma);
                    counts[h.score * 2 + (h.IsDouble ? 1 : 0)]++;
                    sum += h.score;
                }
                meanScore[a] = (float)sum / Samples;
                List<int> sc = new List<int>(); List<bool> db = new List<bool>(); List<float> pr = new List<float>();
                for (int k = 0; k < counts.Length; k++)
                {
                    if (counts[k] == 0) continue;
                    sc.Add(k / 2); db.Add(k % 2 == 1); pr.Add((float)counts[k] / Samples);
                }
                outScore[a] = sc.ToArray(); outDouble[a] = db.ToArray(); outProb[a] = pr.ToArray();
            }
            scoringAim = 0;
            for (int a = 1; a < n; a++)
                if (meanScore[a] > meanScore[scoringAim]) scoringAim = a;
        }

        void BuildPlan()
        {
            turns = new double[MaxPlan + 1];
            for (int t = 1; t <= MaxPlan; t++)
            {
                if (doubleOut && t == 1) { turns[1] = 1e6; continue; }   // 雙倍出不可能剩 1 分
                // 策略疊代：用目前的猜測 e 選每鏢的瞄準點，回合值 = a + b·e，解 e = 1 + a + b·e
                double e = t > 2 ? turns[t - 1] : 1.0;
                for (int iter = 0; iter < 30; iter++)
                {
                    TurnValues(t, e, 2);
                    double a, b;
                    Best(t, 3, t, e, out a, out b);
                    double next = b < 1.0 - 1e-12 ? (1.0 + a) / (1.0 - b) : 1e6;
                    bool done = System.Math.Abs(next - e) < 1e-9;
                    e = next;
                    if (done) break;
                }
                turns[t] = e;
            }
        }

        /// <summary>回合開始剩 t 分時，填好剩 1..levels 鏢的回合內值 (以 e 當作 turns[t] 選瞄準點)。</summary>
        void TurnValues(int t, double e, int levels)
        {
            for (int d = 1; d <= levels; d++)
            {
                int span = 60 * (3 - d);          // 剩 d 鏢時，本回合已丟 3-d 鏢，最多已得 60 × (3-d) 分
                for (int k = 0; k <= span && k < t; k++)
                {
                    double a, b;
                    Best(t - k, d, t, e, out a, out b);
                    ua[d][k] = a; ub[d][k] = b;
                }
            }
        }

        /// <summary>剩 r 分、本回合還有 d 鏢 (回合開始剩 t 分) 時最好的瞄準點；值 = a + b·e (之後的期望回合數)。</summary>
        int Best(int r, int d, int t, double e, out double bestA, out double bestB)
        {
            int bestAim = scoringAim;
            bestA = 0; bestB = 0;
            double bestV = double.MaxValue;
            for (int aim = 0; aim < aims.Count; aim++)
            {
                double a = 0, b = 0;
                int[] sc = outScore[aim]; bool[] db = outDouble[aim]; float[] pr = outProb[aim];
                for (int k = 0; k < sc.Length; k++)
                {
                    int after = r - sc[k];
                    double p = pr[k];
                    if (after == 0 && (!doubleOut || db[k])) continue;                 // 結鏢：之後 0 回合
                    if (after < 0 || (doubleOut && after <= 1)) { b += p; continue; }  // 爆鏢：退回 t
                    if (d == 1)
                    {
                        if (after == t) b += p;                 // 三鏢都沒得分，又回到 t
                        else a += p * turns[after];
                    }
                    else
                    {
                        a += p * ua[d - 1][t - after];
                        b += p * ub[d - 1][t - after];
                    }
                }
                double v = a + b * e;
                if (v < bestV - 1e-12) { bestV = v; bestA = a; bestB = b; bestAim = aim; }
            }
            return bestAim;
        }

        static float Gauss(System.Random rng)
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            return (float)(System.Math.Sqrt(-2.0 * System.Math.Log(u1)) * System.Math.Cos(2.0 * System.Math.PI * u2));
        }
    }
}
