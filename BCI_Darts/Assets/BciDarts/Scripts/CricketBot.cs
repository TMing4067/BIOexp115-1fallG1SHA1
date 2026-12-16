// Cricket 的電腦對手。出手誤差和 01 相同：以瞄準點為中心、每軸標準差 sigma 的 2D 高斯分布 (靶面單位)，
// 難度只差在 sigma (Novice = cpuSpread、Hard = CpuBot.HardSigma ≈ Rt17、Pro = CpuBot.ProSigma)。
//
// 瞄準策略：每一鏢在「15～20 的三倍區中心、紅心」這 7 個點中，選期望價值最高的。
//   1. 蒙地卡羅估計瞄準每個點時打中各目標 (單 / 雙 / 三倍、內外紅心) 的機率——越不準的電腦，
//      紅心這種小目標的期望標記越低，自然會留到最後。
//   2. 一鏢的價值 = 封閉用的標記 × 封閉價值 + 得分 × 得分權重，再加上「這鏢直接獲勝」的大獎勵：
//      · 封閉價值 = 基本值 + (對手已封閉、正在這個數字得分 ? 防守加成 : 之後能得分的潛力) × 數字分數
//      · 落後時分數權重 1 (先拿分追上，玩家開局的讓分要靠這個追)；領先時權重低，改以封閉為主。
//   這是常見的 Cricket 打法：落後就在自己封閉的數字上得分，領先就去封閉對手還能得分的數字。
using System.Collections.Generic;
using UnityEngine;

namespace BciDarts
{
    public class CricketBot
    {
        const int Samples = 4000;
        const float CloseBase = 10f;        // 每個封閉用標記的基本價值
        const float PotentialWeight = 0.3f; // 對手未封閉：封閉後可以在這裡得分
        const float DefenseWeight = 0.6f;   // 對手已封閉：封閉後對手就不能在這裡得分
        const float AheadPointWeight = 0.35f;
        const float WinBonus = 1000f;

        public readonly float sigma;
        readonly Vector2[] aims = new Vector2[CricketState.Count];
        // prob[瞄準點][目標 × 4 + 標記數]：打中 Cricket 目標的機率 (其他結果價值為 0，不記錄)
        readonly float[][] prob = new float[CricketState.Count][];

        static readonly Dictionary<string, CricketBot> cache = new Dictionary<string, CricketBot>();

        /// <summary>相同 sigma 只計算一次 (7 × 4000 次取樣，數毫秒)。</summary>
        public static CricketBot Get(float sigma)
        {
            string key = sigma.ToString("R");
            CricketBot bot;
            if (!cache.TryGetValue(key, out bot)) cache[key] = bot = new CricketBot(sigma, 24680);
            return bot;
        }

        public CricketBot(float sigma, int seed)
        {
            this.sigma = Mathf.Max(0.001f, sigma);
            System.Random rng = new System.Random(seed);
            for (int a = 0; a < CricketState.Count; a++)
            {
                aims[a] = a == CricketState.Bull ? Vector2.zero : Board.Center(Ring.Triple, CricketState.Targets[a]);
                prob[a] = new float[CricketState.Count * 4];
                for (int i = 0; i < Samples; i++)
                {
                    DartHit h = Board.Evaluate(aims[a] + new Vector2(Gauss(rng), Gauss(rng)) * this.sigma);
                    int m;
                    int t = CricketState.TargetOf(h, out m);
                    if (t >= 0) prob[a][t * 4 + m] += 1f / Samples;
                }
            }
        }

        /// <summary>瞄準點的索引 (0～5 = 20～15 的三倍區，6 = 紅心)。</summary>
        public int ChooseAim(CricketState s, int me)
        {
            int best = 0;
            float bestValue = float.NegativeInfinity;
            for (int a = 0; a < CricketState.Count; a++)
            {
                float ev = 0f;
                float[] p = prob[a];
                for (int k = 0; k < p.Length; k++)
                    if (p[k] > 0f) ev += p[k] * Value(s, me, k / 4, k % 4);
                if (ev > bestValue) { bestValue = ev; best = a; }
            }
            return best;
        }

        public string AimName(CricketState s, int me)
        {
            int a = ChooseAim(s, me);
            return a == CricketState.Bull ? "BULL" : "T" + CricketState.Targets[a];
        }

        public Vector2 Aim(CricketState s, int me) { return aims[ChooseAim(s, me)]; }

        public Vector2 Throw(CricketState s, int me, System.Random rng)
        {
            return Aim(s, me) + new Vector2(Gauss(rng), Gauss(rng)) * sigma;
        }

        /// <summary>打中目標 t、markCount 個標記對 me 的價值。</summary>
        public static float Value(CricketState s, int me, int t, int markCount)
        {
            CricketThrow r = s.Preview(me, t, markCount);
            if (r.target < 0 || r.wasted) return 0f;
            int opp = 1 - me;
            float num = CricketState.Value(t);
            bool oppClosed = s.players == 2 && s.Closed(opp, t);
            float v = r.closeMarks * (CloseBase + (oppClosed ? DefenseWeight : PotentialWeight) * num);
            int myPoints = s.points[me] + r.points;
            int oppPoints = s.players == 2 ? s.points[opp] : 0;
            bool behind = s.points[me] < oppPoints;
            v += r.points * (behind ? 1f : AheadPointWeight);
            // 這鏢之後全部封閉且分數不低於對手 = 直接獲勝
            if (s.ClosedCount(me) + (r.closedNow ? 1 : 0) == CricketState.Count && myPoints >= oppPoints) v += WinBonus;
            return v;
        }

        static float Gauss(System.Random rng)
        {
            double u1 = 1.0 - rng.NextDouble(), u2 = rng.NextDouble();
            return (float)(System.Math.Sqrt(-2.0 * System.Math.Log(u1)) * System.Math.Cos(2.0 * System.Math.PI * u2));
        }
    }
}
