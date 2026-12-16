// 改版：玩家獲勝的慶祝 (全部程序生成)。
//   1. 刷光：金色光束繞鏢靶轉兩圈 (分區、LED 燈環、側邊燈柱一起)，紅心持續金光。
//   2. 閃爍：整個鏢靶金 / 白交替閃幾下，全螢幕閃金光。
//   3. 大字「YOU WIN!」彈出 (背景變暗、字放大後回彈、輕微脈動)，停一下後進入賽後報告。
// 由 DartsGame 在致勝的那一鏢命中時呼叫 Play；回合用完才判定獲勝時由 GameLoop 呼叫。
// 全部使用 unscaled time (慢動作恢復期間也正常播放)；每幀重新套用材質，蓋過其他燈光效果。
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BciDarts
{
    public class WinCelebration : MonoBehaviour
    {
        [Tooltip("玩家獲勝時播放慶祝 (刷光、閃爍、YOU WIN)")]
        public bool enableCelebration = true;
        [Tooltip("刷光：光束繞鏢靶的時間 (秒)")]
        public float sweepTime = 1.4f;
        [Tooltip("刷光：光束繞幾圈")]
        public int sweepTurns = 2;
        [Tooltip("閃爍次數 (金 / 白交替)")]
        public int flashCount = 5;
        [Tooltip("每次閃爍 (亮 + 暗) 的時間 (秒)")]
        public float flashPeriod = 0.2f;
        [Tooltip("「YOU WIN!」停留時間 (秒)，之後進入賽後報告")]
        public float bannerTime = 2.4f;
        [Tooltip("「YOU WIN!」出現時背景變暗的程度 (0～1)")]
        [Range(0f, 1f)] public float bannerDim = 0.55f;

        static readonly Color Gold = new Color(1f, 0.82f, 0.22f);
        static readonly Color White = new Color(1f, 1f, 0.94f);

        SceneRefs scene;
        Hud hud;
        Sfx sfx;
        LightShow lightShow;
        readonly List<SegmentView> segs = new List<SegmentView>();
        readonly List<float> segAngle = new List<float>();   // 0～1 (逆時針，由 +x 起算)
        Material goldMat, whiteMat;
        GameObject banner;
        Image dim;
        RectTransform titleRect;
        Text title, subtitle;
        Coroutine running;

        /// <summary>慶祝正在播放 (GameLoop 等它結束再顯示報告)。</summary>
        public bool Busy { get { return running != null; } }
        /// <summary>從命中到「YOU WIN!」出現的時間 (秒)：鏢靶刷光 + 閃爍。</summary>
        public float BoardTime { get { return sweepTime + flashCount * flashPeriod + 0.15f; } }

        public void Init(SceneRefs s, Hud h, Sfx fx, LightShow ls, Font font)
        {
            scene = s; hud = h; sfx = fx; lightShow = ls;
            foreach (KeyValuePair<int, SegmentView> kv in s.segments)
            {
                segs.Add(kv.Value);
                Vector3 c = kv.Value.renderer.bounds.center - s.board.position;
                segAngle.Add(Mathf.Repeat(Mathf.Atan2(c.y, c.x) / (2f * Mathf.PI), 1f));
            }
            goldMat = Mats.Unlit(Gold * 1.6f);
            whiteMat = Mats.Unlit(White * 1.5f);
            BuildBanner(font);
        }

        void BuildBanner(Font font)
        {
            banner = new GameObject("WinBanner", typeof(RectTransform));
            RectTransform br = (RectTransform)banner.transform;
            br.SetParent(hud.Canvas.transform, false);
            br.anchorMin = Vector2.zero; br.anchorMax = Vector2.one; br.offsetMin = br.offsetMax = Vector2.zero;

            dim = new GameObject("Dim", typeof(RectTransform), typeof(Image)).GetComponent<Image>();
            RectTransform dr = dim.rectTransform;
            dr.SetParent(br, false);
            dr.anchorMin = Vector2.zero; dr.anchorMax = Vector2.one; dr.offsetMin = dr.offsetMax = Vector2.zero;
            dim.color = new Color(0f, 0f, 0f, 0f);
            dim.raycastTarget = false;

            title = MakeText("Title", br, font, 230, Gold, new Vector2(0f, 60f), new Vector2(1800f, 300f));
            title.fontStyle = FontStyle.Bold;
            Outline o = title.gameObject.AddComponent<Outline>();
            o.effectColor = new Color(0.35f, 0.16f, 0f, 1f); o.effectDistance = new Vector2(5f, -5f);
            Shadow sh = title.gameObject.AddComponent<Shadow>();
            sh.effectColor = new Color(0f, 0f, 0f, 0.7f); sh.effectDistance = new Vector2(10f, -12f);
            titleRect = title.rectTransform;
            subtitle = MakeText("Sub", br, font, 64, Color.white, new Vector2(0f, -130f), new Vector2(1600f, 100f));
            subtitle.gameObject.AddComponent<Shadow>().effectColor = new Color(0f, 0f, 0f, 0.8f);
            banner.SetActive(false);
        }

        static Text MakeText(string name, Transform parent, Font font, int size, Color c, Vector2 pos, Vector2 box)
        {
            Text t = new GameObject(name, typeof(RectTransform), typeof(Text)).GetComponent<Text>();
            t.rectTransform.SetParent(parent, false);
            t.rectTransform.anchoredPosition = pos; t.rectTransform.sizeDelta = box;
            t.font = font; t.fontSize = size; t.color = c;
            t.alignment = TextAnchor.MiddleCenter;
            t.horizontalOverflow = HorizontalWrapMode.Overflow; t.verticalOverflow = VerticalWrapMode.Overflow;
            t.raycastTarget = false;
            return t;
        }

        /// <summary>開始慶祝 (已在播放就不重來)。vsCpu = 對電腦獲勝 (YOU WIN)；false = 單人練習完成。</summary>
        public void Play(bool vsCpu)
        {
            if (!enableCelebration || scene == null || running != null) return;
            if (lightShow != null) lightShow.StopAndReset();
            running = StartCoroutine(Run(vsCpu));
        }

        /// <summary>立即停止並還原 (回選單時)。</summary>
        public void Stop()
        {
            if (running != null) StopCoroutine(running);
            running = null;
            Restore();
            if (banner != null) banner.SetActive(false);
        }

        IEnumerator Run(bool vsCpu)
        {
            float start = Time.unscaledTime;
            float flashEnd = sweepTime + flashCount * flashPeriod;
            bool bannerShown = false, flashed = false;
            float end = BoardTime + bannerTime;
            while (true)
            {
                float t = Time.unscaledTime - start;
                if (t >= end) break;
                if (t < sweepTime) Sweep(t / sweepTime);
                else if (t < flashEnd)
                {
                    if (!flashed) { flashed = true; hud.Flash(new Color(1f, 0.85f, 0.35f, 0.5f), 0.5f); }
                    int k = Mathf.FloorToInt((t - sweepTime) / flashPeriod);
                    bool on = Mathf.Repeat(t - sweepTime, flashPeriod) < flashPeriod * 0.55f;
                    FlashBoard(on, k % 2 == 0 ? goldMat : whiteMat, k % 2 == 0 ? Gold : White);
                }
                else
                {
                    // 「YOU WIN!」期間：鏢靶保持亮燈，LED 金色呼吸
                    float b = 0.6f + 0.4f * Mathf.Sin(t * 6f);
                    for (int i = 0; i < segs.Count; i++) Set(segs[i], segs[i].Lit);
                    Leds(Gold, b);
                    Accent(Gold, 1.6f);
                }
                if (!bannerShown && t >= BoardTime)
                {
                    bannerShown = true;
                    ShowBanner(vsCpu);
                    if (sfx != null) sfx.Win();
                }
                if (bannerShown) AnimateBanner(t - BoardTime);
                yield return null;
            }
            banner.SetActive(false);
            Restore();
            running = null;
        }

        /// <summary>u = 0～1：光束繞 sweepTurns 圈，光束後面拖一段漸暗的尾巴。</summary>
        void Sweep(float u)
        {
            float head = Mathf.Repeat(u * Mathf.Max(1, sweepTurns), 1f);
            for (int i = 0; i < segs.Count; i++)
            {
                SegmentView v = segs[i];
                if (v.group <= 1) { Set(v, Mathf.Repeat(u * 8f, 1f) < 0.5f ? goldMat : whiteMat); continue; }   // 紅心
                float behind = Mathf.Repeat(head - segAngle[i], 1f);   // 光束經過後多久 (圈)
                Set(v, behind < 0.11f ? goldMat : behind < 0.32f ? v.Lit : v.Rest);
            }
            for (int i = 0; i < scene.ringLeds.Count; i++)
            {
                Led l = scene.ringLeds[i];
                float behind = Mathf.Repeat(head - l.order, 1f);
                Mats.SetColor(l.mat, Gold * (behind < 0.25f ? 1.3f * (1f - behind / 0.25f) + 0.15f : 0.15f));
            }
            float side = Mathf.Repeat(u * Mathf.Max(1, sweepTurns) * 1.5f, 1f) * 1.4f;
            for (int i = 0; i < scene.sideLeds.Count; i++)
            {
                Led l = scene.sideLeds[i];
                float d = side - l.order;
                Mats.SetColor(l.mat, Gold * (d >= 0f && d < 0.4f ? 1.2f * (1f - d / 0.4f) + 0.15f : 0.15f));
            }
            Accent(Gold, 1.4f);
        }

        void FlashBoard(bool on, Material m, Color c)
        {
            for (int i = 0; i < segs.Count; i++) Set(segs[i], on ? m : segs[i].Rest);
            Leds(c, on ? 1.4f : 0.1f);
            Accent(c, on ? 2.4f : 0.6f);
        }

        void ShowBanner(bool vsCpu)
        {
            banner.SetActive(true);
            banner.transform.SetAsLastSibling();
            title.text = vsCpu ? "YOU WIN!" : L.T("完成！", "COMPLETE!");
            subtitle.text = vsCpu ? L.T("玩家獲勝！", "You beat the CPU!") : L.T("比賽完成", "Game finished");
            hud.Flash(new Color(1f, 0.9f, 0.5f, 0.55f), 0.6f);
        }

        void AnimateBanner(float t)
        {
            dim.color = new Color(0f, 0f, 0f, bannerDim * Mathf.Clamp01(t / 0.25f));
            // 彈出：0 → 1.3 (0.18 秒) → 1 (0.15 秒)，之後輕微脈動
            float s = t < 0.18f ? Mathf.Lerp(0.2f, 1.3f, t / 0.18f)
                    : t < 0.33f ? Mathf.Lerp(1.3f, 1f, (t - 0.18f) / 0.15f)
                    : 1f + 0.04f * Mathf.Sin((t - 0.33f) * 7f);
            titleRect.localScale = new Vector3(s, s, 1f);
            float a = Mathf.Clamp01((t - 0.15f) / 0.2f);
            subtitle.color = new Color(1f, 1f, 1f, a);
            title.color = Color.Lerp(Gold, White, 0.25f + 0.25f * Mathf.Sin(t * 7f));
        }

        static void Set(SegmentView v, Material m) { if (v.renderer.sharedMaterial != m) v.renderer.sharedMaterial = m; }

        void Leds(Color c, float b)
        {
            for (int i = 0; i < scene.ringLeds.Count; i++) Mats.SetColor(scene.ringLeds[i].mat, c * b);
            for (int i = 0; i < scene.sideLeds.Count; i++) Mats.SetColor(scene.sideLeds[i].mat, c * b);
        }

        void Accent(Color c, float scale)
        {
            for (int i = 0; i < scene.accentLights.Count; i++)
            {
                scene.accentLights[i].color = c;
                scene.accentLights[i].intensity = scene.accentIntensity[i] * scale;
            }
        }

        void Restore()
        {
            if (scene == null) return;
            for (int i = 0; i < segs.Count; i++) segs[i].renderer.sharedMaterial = segs[i].Resting;
            for (int i = 0; i < scene.accentLights.Count; i++)
            {
                scene.accentLights[i].color = scene.accentColor[i];
                scene.accentLights[i].intensity = scene.accentIntensity[i];
            }
            // LED 由 LightShow 的待機動畫接手
        }
    }
}
