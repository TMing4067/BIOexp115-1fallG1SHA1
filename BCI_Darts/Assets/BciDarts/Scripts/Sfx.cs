// 程序化音效：用數學式合成，不需要任何音檔。
// 之後若想換成真實錄音，把對應的 AudioClip 換掉即可 (見 README)。
using UnityEngine;

namespace BciDarts
{
    public class Sfx : MonoBehaviour
    {
        const int Rate = 44100;
        [Range(0f, 1f)] public float volume = 1f;

        AudioSource src;
        AudioClip hit, heart, bust, win, whoosh, bullOuter, bullInner, chalk, click;

        void Awake()
        {
            src = gameObject.AddComponent<AudioSource>();
            src.playOnAwake = false;
            src.spatialBlend = 0f;

            System.Random rng = new System.Random(7);

            hit = MakeThud(rng);
            heart = Make("heart", 0.16f, t =>
                Mathf.Sin(2f * Mathf.PI * 58f * t) * Mathf.Exp(-t * 26f) * 0.9f);
            whoosh = Make("whoosh", 0.22f, t =>
                ((float)rng.NextDouble() * 2f - 1f) * Mathf.Sin(Mathf.PI * t / 0.22f) * 0.10f);

            // 紅心：中低音的兩 / 三音提示
            bullOuter = Make("bullOuter", 0.7f, t => Notes(t, 0.16f, 196f, 294f));
            bullInner = Make("bullInner", 0.95f, t => Notes(t, 0.15f, 196f, 262f, 392f));

            // 爆鏢：低沉下滑的蜂鳴 + 一記悶響
            bust = Make("bust", 0.7f, t =>
            {
                float f = 120f - 60f * Mathf.Clamp01(t / 0.6f);
                float ph = (t * f) % 1f;
                float saw = (ph * 2f - 1f) * 0.32f * Mathf.Clamp01((0.7f - t) * 6f);
                float thump = Mathf.Sin(2f * Mathf.PI * 62f * t) * Mathf.Exp(-t * 12f) * 0.8f;
                return saw + thump;
            });

            // 粉筆在黑板上畫一下：帶通的沙沙雜訊，兩段筆劃
            float bp1 = 0f, bp2 = 0f;
            chalk = Make("chalk", 0.24f, t =>
            {
                float n = (float)rng.NextDouble() * 2f - 1f;
                bp1 += (n - bp1) * 0.35f;              // 低通
                float hp = bp1 - bp2; bp2 += (bp1 - bp2) * 0.08f;   // 再去掉低頻
                float env = Mathf.Sin(Mathf.PI * Mathf.Clamp01(t / 0.11f)) + 0.7f * Mathf.Sin(Mathf.PI * Mathf.Clamp01((t - 0.12f) / 0.1f));
                float scratch = 0.6f + 0.4f * Mathf.Sin(2f * Mathf.PI * 70f * t);
                return hp * env * scratch * 0.55f;
            });
            // 按鈕選取：短促的兩聲
            click = Make("click", 0.12f, t =>
                Mathf.Sin(2f * Mathf.PI * (t < 0.05f ? 880f : 1320f) * t) * Mathf.Exp(-(t % 0.05f) * 60f) * 0.35f);

            win = Make("win", 1.1f, t =>
            {
                float f = t < 0.16f ? 262f : t < 0.32f ? 330f : t < 0.48f ? 392f : 523f;
                float local = t < 0.48f ? t % 0.16f : t - 0.48f;
                return (Mathf.Sin(2f * Mathf.PI * f * t) + 0.3f * Mathf.Sin(4f * Mathf.PI * f * t))
                       * Mathf.Exp(-local * 3.5f) * Mathf.Clamp01((1.1f - t) * 5f) * 0.35f;
            });
        }

        /// <summary>飛鏢扎進靶面的悶實撞擊聲：低頻下滑的主體 + 極短的低通雜訊 (接觸聲)。</summary>
        static AudioClip MakeThud(System.Random rng)
        {
            int n = (int)(0.34f * Rate);
            float[] d = new float[n];
            float lp = 0f;
            for (int i = 0; i < n; i++)
            {
                float t = (float)i / Rate;
                // 主體：頻率由約 190Hz 快速落到 80Hz (相位為頻率的積分)
                float phase = 2f * Mathf.PI * (80f * t + 110f / 38f * (1f - Mathf.Exp(-38f * t)));
                float body = (Mathf.Sin(phase) + 0.28f * Mathf.Sin(2f * phase)) * Mathf.Exp(-t * 15f);
                // 接觸聲：低通後的雜訊，只持續約 15 毫秒
                float noise = (float)rng.NextDouble() * 2f - 1f;
                lp += (noise - lp) * 0.13f;
                float click = lp * Mathf.Exp(-t * 95f) * 1.6f;
                // 靶面的短促共鳴
                float board = Mathf.Sin(2f * Mathf.PI * 235f * t) * Mathf.Exp(-t * 42f) * 0.22f;
                d[i] = Mathf.Clamp((body * 0.85f + click + board) * 0.9f, -1f, 1f);
            }
            AudioClip c = AudioClip.Create("hit", n, 1, Rate, false);
            c.SetData(d, 0);
            return c;
        }

        static float Notes(float t, float step, params float[] freqs)
        {
            int idx = Mathf.Min(freqs.Length - 1, (int)(t / step));
            float local = t - idx * step;
            float f = freqs[idx];
            float tone = Mathf.Sin(2f * Mathf.PI * f * t) + 0.35f * Mathf.Sin(4f * Mathf.PI * f * t);
            return tone * Mathf.Exp(-local * 4.5f) * 0.38f;
        }

        static AudioClip Make(string name, float duration, System.Func<float, float> f)
        {
            int n = Mathf.Max(1, (int)(duration * Rate));
            float[] data = new float[n];
            for (int i = 0; i < n; i++) data[i] = Mathf.Clamp(f((float)i / Rate), -1f, 1f);
            AudioClip c = AudioClip.Create(name, n, 1, Rate, false);
            c.SetData(data, 0);
            return c;
        }

        public void Hit() { src.PlayOneShot(hit, volume); }
        public void Miss() { src.PlayOneShot(hit, 0.45f * volume); }
        public void Bull(bool inner) { src.PlayOneShot(inner ? bullInner : bullOuter, 0.9f * volume); }
        public void Heart() { src.PlayOneShot(heart, 0.5f * volume); }
        /// <summary>心跳聲；scale = BPM 倍率 (60 BPM = 1、120 BPM = 2)。</summary>
        public void Heart(float scale) { src.PlayOneShot(heart, Mathf.Clamp(0.8f * scale, 0f, 1.8f) * volume); }   // 試玩後加大 (原本 0.5)
        public void Chalk() { src.PlayOneShot(chalk, 0.8f * volume); }
        public void Click() { src.PlayOneShot(click, 0.7f * volume); }
        public void Bust() { src.PlayOneShot(bust, volume); }
        public void Win() { src.PlayOneShot(win, 0.9f * volume); }
        public void Throw() { src.PlayOneShot(whoosh, 0.9f * volume); }
    }
}
