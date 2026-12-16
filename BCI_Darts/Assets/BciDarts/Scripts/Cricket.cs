// Standard Cricket 規則 (純邏輯，不碰場景物件，電腦對手與測試直接使用)。
//
//   目標：20、19、18、17、16、15 與紅心 (BULL)，各要打中 3 個標記 (mark) 才算「封閉」。
//   標記：單倍 1、雙倍 2、三倍 3；外紅心 1、內紅心 2。其他數字 (1～14) 與出界 0。
//   得分：自己已封閉、對手尚未封閉的目標，多出來的標記每個得該數字的分數 (紅心 25)。
//         雙方都封閉的目標 = 死區，再打中也沒有分數與標記。
//   勝利：七個目標全部封閉且分數 ≥ 對手 (分數相同時先封閉完的一方獲勝)，當下立即結束。
//   回合用完：分數高者獲勝；分數相同比封閉用的標記數；再相同為平手。
//   單人 (沒有電腦對手)：練習模式，沒有分數，目標是用最少的回合封閉全部七個目標。
//   不爆鏢、沒有雙倍出。
namespace BciDarts
{
    /// <summary>一鏢在 Cricket 的結果。</summary>
    public struct CricketThrow
    {
        /// <summary>目標索引 0～6 (20,19,18,17,16,15,BULL)；-1 = 不是 Cricket 目標 (1～14 或出界)。</summary>
        public int target;
        /// <summary>這鏢的標記數 (單 1、雙 2、三 3)，不論是否有效。</summary>
        public int rawMarks;
        /// <summary>有效標記 = 用於封閉的 + 用於得分的 (計入 MPR)。</summary>
        public int marks;
        /// <summary>用於封閉的標記數。</summary>
        public int closeMarks;
        public int points;
        /// <summary>這鏢讓自己封閉了這個目標。</summary>
        public bool closedNow;
        /// <summary>打中 Cricket 目標但完全沒有效果 (死區，或單人時已封閉的目標)。</summary>
        public bool wasted;
    }

    public class CricketState
    {
        /// <summary>計分板由上而下的目標，25 = 紅心。</summary>
        public static readonly int[] Targets = { 20, 19, 18, 17, 16, 15, 25 };
        public const int Count = 7;
        public const int Bull = 6;

        public readonly int players;
        readonly int[,] marks = new int[2, Count];     // 封閉用的標記 0～3
        public readonly int[] points = new int[2];
        /// <summary>有效標記總數 (封閉 + 得分)，MPR 用。</summary>
        public readonly int[] totalMarks = new int[2];
        public readonly int[] darts = new int[2];

        /// <summary>handicap：開局分數差 (讓分)。正 = 玩家 (0) 先得這麼多分；負 = 電腦 (1) 先得 |handicap| 分；單人時無效。</summary>
        public CricketState(int players, int handicap = 0)
        {
            this.players = players == 1 ? 1 : 2;
            if (this.players == 2)
            {
                if (handicap >= 0) points[0] = handicap;
                else points[1] = -handicap;
            }
        }

        public static int TargetIndex(int number)
        {
            for (int i = 0; i < Count; i++) if (Targets[i] == number) return i;
            return -1;
        }

        public static int Value(int target) { return Targets[target]; }

        public static string TargetName(int target) { return target == Bull ? "BULL" : Targets[target].ToString(); }

        /// <summary>命中區對應的目標與標記數；不是目標時 target = -1。</summary>
        public static int TargetOf(DartHit hit, out int markCount)
        {
            markCount = 0;
            if (hit.ring == Ring.Miss) return -1;
            int t = TargetIndex(hit.number);
            if (t < 0) return -1;
            markCount = hit.ring == Ring.InnerBull ? 2 : hit.ring == Ring.OuterBull ? 1 : hit.multiplier;
            return t;
        }

        /// <summary>計分板上的短名稱：T20、D19、18、BULL、D-BULL；非目標也照樣標示，出界 = 出界。</summary>
        public static string ShortName(DartHit hit)
        {
            switch (hit.ring)
            {
                case Ring.InnerBull: return "D-BULL";
                case Ring.OuterBull: return "BULL";
                case Ring.Triple: return "T" + hit.number;
                case Ring.Double: return "D" + hit.number;
                case Ring.InnerSingle:
                case Ring.OuterSingle: return hit.number.ToString();
                default: return L.T("出界", "Miss");
            }
        }

        public int Marks(int player, int target) { return marks[player, target]; }
        public bool Closed(int player, int target) { return marks[player, target] >= 3; }

        /// <summary>對手已封閉 (單人時視為封閉：已封閉的目標不再有作用)。</summary>
        bool OpponentClosed(int player, int target) { return players == 1 || Closed(1 - player, target); }

        /// <summary>這個目標對任何人都沒有作用了 (雙方都封閉；單人時自己封閉)。</summary>
        public bool Dead(int target)
        {
            return players == 1 ? Closed(0, target) : Closed(0, target) && Closed(1, target);
        }

        public bool AllClosed(int player)
        {
            for (int t = 0; t < Count; t++) if (!Closed(player, t)) return false;
            return true;
        }

        public int ClosedCount(int player)
        {
            int n = 0;
            for (int t = 0; t < Count; t++) if (Closed(player, t)) n++;
            return n;
        }

        /// <summary>封閉用的標記總數 (每個目標最多 3)，回合用完時分數相同的比較依據。</summary>
        public int CloseMarkTotal(int player)
        {
            int n = 0;
            for (int t = 0; t < Count; t++) n += marks[player, t];
            return n;
        }

        /// <summary>每回合 (3 鏢) 平均有效標記數。</summary>
        public float Mpr(int player)
        {
            return darts[player] == 0 ? 0f : 3f * totalMarks[player] / darts[player];
        }

        /// <summary>這鏢的結果 (不改變狀態)。</summary>
        public CricketThrow Preview(int player, DartHit hit)
        {
            int m;
            return Preview(player, TargetOf(hit, out m), m);
        }

        public CricketThrow Preview(int player, int target, int markCount)
        {
            CricketThrow r = new CricketThrow();
            r.target = target;
            if (target < 0 || markCount <= 0) return r;
            r.rawMarks = markCount;
            int need = 3 - marks[player, target];
            r.closeMarks = markCount < need ? markCount : need;
            int extra = markCount - r.closeMarks;
            int scoring = OpponentClosed(player, target) ? 0 : extra;
            r.points = scoring * Value(target);
            r.marks = r.closeMarks + scoring;
            r.closedNow = r.closeMarks > 0 && marks[player, target] + r.closeMarks >= 3;
            r.wasted = r.marks == 0;
            return r;
        }

        /// <summary>記錄一鏢 (出界、非目標也要呼叫，MPR 以鏢數計算)。</summary>
        public CricketThrow Apply(int player, DartHit hit)
        {
            int m;
            return Apply(player, TargetOf(hit, out m), m);
        }

        public CricketThrow Apply(int player, int target, int markCount)
        {
            CricketThrow r = Preview(player, target, markCount);
            darts[player]++;
            if (target < 0) return r;
            marks[player, target] += r.closeMarks;
            points[player] += r.points;
            totalMarks[player] += r.marks;
            return r;
        }

        /// <summary>全部封閉，且分數不低於對手 (單人只要全部封閉)。</summary>
        public bool HasWon(int player)
        {
            if (!AllClosed(player)) return false;
            return players == 1 || points[player] >= points[1 - player];
        }

        /// <summary>回合用完時的勝者：分數 → 封閉標記數；-2 = 平手 (單人 = 未完成)。</summary>
        public int LimitWinner()
        {
            if (players == 1) return HasWon(0) ? 0 : -2;
            if (points[0] != points[1]) return points[0] > points[1] ? 0 : 1;
            int a = CloseMarkTotal(0), b = CloseMarkTotal(1);
            if (a != b) return a > b ? 0 : 1;
            return -2;
        }
    }
}
