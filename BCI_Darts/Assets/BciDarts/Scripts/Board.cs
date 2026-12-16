// 鏢靶幾何與計分。座標以「靶面單位」表示：靶心為原點、x 向右、y 向上、
// 雙倍區外緣半徑 = 1。場景中的鏢靶就放在世界座標原點，所以靶面單位 = 世界單位。
using UnityEngine;

namespace BciDarts
{
    public enum Ring { Miss, InnerSingle, Triple, OuterSingle, Double, OuterBull, InnerBull }

    public struct DartHit
    {
        public Ring ring;
        public int sector;      // 0~19，自正上方 (20 分區) 起順時針
        public int number;      // 該區的數字 (紅心為 25)
        public int multiplier;  // 0, 1, 2, 3
        public int score;       // 實得分數
        public int segmentId;   // 對應場景中的區塊，-1 = 出界

        /// <summary>是否可用於「雙倍出」結鏢 (雙倍區或內紅心)。</summary>
        public bool IsDouble { get { return ring == Ring.Double || ring == Ring.InnerBull; } }

        public string ZoneName
        {
            get
            {
                switch (ring)
                {
                    case Ring.InnerBull: return L.T("內紅心", "Inner bull");
                    case Ring.OuterBull: return L.T("紅心區", "Outer bull");
                    case Ring.Triple: return L.T("三倍區 ", "Triple ") + number;
                    case Ring.Double: return L.T("雙倍區 ", "Double ") + number;
                    case Ring.InnerSingle:
                    case Ring.OuterSingle: return L.T("單倍區 ", "Single ") + number;
                    default: return L.T("出界", "Miss");
                }
            }
        }

        public string PopupText
        {
            get
            {
                switch (ring)
                {
                    case Ring.InnerBull: return L.T("內紅心 50", "BULL 50");
                    case Ring.OuterBull: return L.T("紅心區", "BULL 25");
                    case Ring.Triple: return number + "×3";
                    case Ring.Double: return number + "×2";
                    case Ring.InnerSingle:
                    case Ring.OuterSingle: return number.ToString();
                    default: return L.T("出界", "MISS");
                }
            }
        }
    }

    public static class Board
    {
        /// <summary>自正上方起順時針的數字排列 (標準鏢靶)。</summary>
        public static readonly int[] Numbers =
            { 20, 1, 18, 4, 13, 6, 10, 15, 2, 17, 3, 19, 7, 16, 8, 11, 14, 9, 12, 5 };

        // 各圈半徑 (雙倍區外緣 = 1)。比照電子鏢靶，紅心與倍數區比鋼鏢靶略大。
        public const float RInnerBull = 0.065f;
        public const float ROuterBull = 0.14f;
        public const float RTripleIn = 0.52f;
        public const float RTripleOut = 0.62f;
        public const float RDoubleIn = 0.90f;
        public const float RDouble = 1.00f;
        /// <summary>數字圈外緣 (靶面黑底的半徑)。</summary>
        public const float RNumberRing = 1.36f;

        public const int OuterBullId = 80;
        public const int InnerBullId = 81;

        public static int SegmentId(int sector, Ring ring)
        {
            switch (ring)
            {
                case Ring.InnerSingle: return sector * 4;
                case Ring.Triple: return sector * 4 + 1;
                case Ring.OuterSingle: return sector * 4 + 2;
                case Ring.Double: return sector * 4 + 3;
                case Ring.OuterBull: return OuterBullId;
                case Ring.InnerBull: return InnerBullId;
                default: return -1;
            }
        }

        /// <summary>靶面上一點落在哪一區、得幾分。</summary>
        public static DartHit Evaluate(Vector2 p)
        {
            DartHit h = new DartHit();
            float r = p.magnitude;

            if (r <= RInnerBull)
            {
                h.ring = Ring.InnerBull; h.number = 25; h.multiplier = 2; h.score = 50;
                h.segmentId = InnerBullId;
                return h;
            }
            if (r <= ROuterBull)
            {
                h.ring = Ring.OuterBull; h.number = 25; h.multiplier = 1; h.score = 25;
                h.segmentId = OuterBullId;
                return h;
            }
            if (r > RDouble)
            {
                h.ring = Ring.Miss; h.segmentId = -1;
                return h;
            }

            float ang = Mathf.Atan2(p.x, p.y) * Mathf.Rad2Deg; // 0 = 正上方，順時針為正
            if (ang < 0f) ang += 360f;
            int sector = (int)((ang + 9f) / 18f) % 20;
            h.sector = sector;
            h.number = Numbers[sector];

            if (r < RTripleIn) { h.ring = Ring.InnerSingle; h.multiplier = 1; }
            else if (r <= RTripleOut) { h.ring = Ring.Triple; h.multiplier = 3; }
            else if (r < RDoubleIn) { h.ring = Ring.OuterSingle; h.multiplier = 1; }
            else { h.ring = Ring.Double; h.multiplier = 2; }

            h.score = h.number * h.multiplier;
            h.segmentId = SegmentId(sector, h.ring);
            return h;
        }

        public static int SectorOf(int number)
        {
            for (int i = 0; i < Numbers.Length; i++)
                if (Numbers[i] == number) return i;
            return 0;
        }

        /// <summary>指定區塊的中心點 (電腦瞄準用)。</summary>
        public static Vector2 Center(Ring ring, int number)
        {
            if (ring == Ring.InnerBull || ring == Ring.OuterBull) return Vector2.zero;
            float r;
            switch (ring)
            {
                case Ring.Triple: r = (RTripleIn + RTripleOut) * 0.5f; break;
                case Ring.Double: r = (RDoubleIn + RDouble) * 0.5f; break;
                case Ring.InnerSingle: r = (ROuterBull + RTripleIn) * 0.5f; break;
                default: r = (RTripleOut + RDoubleIn) * 0.5f; break;
            }
            float a = SectorOf(number) * 18f * Mathf.Deg2Rad;
            return new Vector2(Mathf.Sin(a) * r, Mathf.Cos(a) * r);
        }
    }
}
