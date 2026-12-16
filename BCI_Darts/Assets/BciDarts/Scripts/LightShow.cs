// 燈光秀：機台 LED 的待機流動，以及命中紅心 / 爆鏢時「由靶心向外刷光 → 燈環 → 側邊燈柱」的特效。
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace BciDarts
{
    public class LightShow : MonoBehaviour
    {
        SceneRefs scene;
        readonly List<SegmentView> all = new List<SegmentView>();
        Coroutine running;

        static readonly Color Gold = new Color(1f, 0.82f, 0.3f);
        static readonly Color White = new Color(1f, 1f, 0.95f);
        static readonly Color Red = new Color(1f, 0.16f, 0.13f);

        public void Init(SceneRefs s)
        {
            scene = s;
            foreach (KeyValuePair<int, SegmentView> kv in s.segments) all.Add(kv.Value);
        }

        // ------------------------------------------------------------ 對外介面

        /// <summary>命中紅心：金色刷光 (內紅心多一波並夾雜白光)。</summary>
        public void Bull(bool inner) { Run(BullShow(inner)); }

        /// <summary>爆鏢：紅色刷光後整台閃爍。</summary>
        public void Bust() { Run(BustShow()); }

        /// <summary>紅心 / 爆鏢燈光秀正在播放 (期間分區的材質由燈光秀控制)。</summary>
        public bool Busy { get { return running != null; } }

        /// <summary>中止特效並把所有燈恢復原狀。</summary>
        public void StopAndReset()
        {
            if (running != null) StopCoroutine(running);
            running = null;
            RestoreAll();
        }

        void Run(IEnumerator routine)
        {
            StopAndReset();
            running = StartCoroutine(Wrap(routine));
        }

        IEnumerator Wrap(IEnumerator routine)
        {
            yield return routine;
            RestoreAll();
            running = null;
        }

        // ------------------------------------------------------------ 待機

        void Update()
        {
            if (scene == null || running != null) return;
            float t = Time.time;
            for (int i = 0; i < scene.ringLeds.Count; i++)
            {
                Led l = scene.ringLeds[i];
                float b = 0.55f + 0.3f * Mathf.Sin(t * 1.5f - l.order * Mathf.PI * 4f);
                Mats.SetColor(l.mat, l.idle * b);
            }
            for (int i = 0; i < scene.sideLeds.Count; i++)
            {
                Led l = scene.sideLeds[i];
                float b = 0.55f + 0.3f * Mathf.Sin(t * 1.5f - l.order * Mathf.PI * 2f);
                Mats.SetColor(l.mat, l.idle * b);
            }
        }

        // ------------------------------------------------------------ 特效

        IEnumerator BullShow(bool inner)
        {
            int waves = inner ? 3 : 2;
            for (int w = 0; w < waves; w++)
            {
                Color c = inner && w % 2 == 1 ? White : Gold;
                SetLights(c, 1.8f);
                yield return Wave(null, c, 0.045f);
            }
        }

        IEnumerator BustShow()
        {
            SetLights(Red, 2.2f);
            for (int w = 0; w < 2; w++)
                yield return Wave(scene.alertMat, Red, 0.04f);
            // 整台紅光閃兩下
            for (int k = 0; k < 2; k++)
            {
                for (int g = 0; g <= 5; g++) SetGroup(g, scene.alertMat);
                SetLeds(scene.ringLeds, Red, 1f);
                SetLeds(scene.sideLeds, Red, 1f);
                yield return new WaitForSeconds(0.1f);
                for (int g = 0; g <= 5; g++) RestoreGroup(g);
                SetLeds(scene.ringLeds, Red, 0.15f);
                SetLeds(scene.sideLeds, Red, 0.15f);
                yield return new WaitForSeconds(0.08f);
            }
        }

        /// <summary>
        /// 一波刷光：靶面由內而外逐環亮起 (overrideMat 為 null 時使用各區自己的亮燈色)，
        /// 到達外緣時點亮燈環，接著側邊燈柱由下而上掃過。
        /// </summary>
        IEnumerator Wave(Material overrideMat, Color ledColor, float step)
        {
            SetLeds(scene.ringLeds, ledColor, 0.15f);
            SetLeds(scene.sideLeds, ledColor, 0.15f);
            for (int g = 0; g < 8; g++)
            {
                if (g <= 5) SetGroup(g, overrideMat);
                if (g - 2 >= 0 && g - 2 <= 5) RestoreGroup(g - 2);
                if (g == 5) SetLeds(scene.ringLeds, ledColor, 1f);
                yield return new WaitForSeconds(step);
            }
            float t = 0f;
            while (t < 1f)
            {
                t += Time.deltaTime / 0.26f;
                float head = t * 1.4f;
                for (int i = 0; i < scene.sideLeds.Count; i++)
                {
                    Led l = scene.sideLeds[i];
                    float d = head - l.order;
                    float b = d >= 0f && d < 0.4f ? 1f - d / 0.4f : 0f;
                    Mats.SetColor(l.mat, ledColor * (0.15f + 0.85f * b));
                }
                SetLeds(scene.ringLeds, ledColor, Mathf.Lerp(1f, 0.25f, Mathf.Clamp01(t)));
                yield return null;
            }
        }

        // ------------------------------------------------------------ 小工具

        void SetGroup(int group, Material overrideMat)
        {
            for (int i = 0; i < all.Count; i++)
                if (all[i].group == group)
                    all[i].renderer.sharedMaterial = overrideMat != null ? overrideMat : all[i].Lit;
        }

        void RestoreGroup(int group)
        {
            for (int i = 0; i < all.Count; i++)
                if (all[i].group == group)
                    all[i].renderer.sharedMaterial = all[i].Resting;
        }

        static void SetLeds(List<Led> leds, Color c, float brightness)
        {
            for (int i = 0; i < leds.Count; i++) Mats.SetColor(leds[i].mat, c * brightness);
        }

        void SetLights(Color c, float intensityScale)
        {
            for (int i = 0; i < scene.accentLights.Count; i++)
            {
                scene.accentLights[i].color = c;
                scene.accentLights[i].intensity = scene.accentIntensity[i] * intensityScale;
            }
        }

        void RestoreAll()
        {
            if (scene == null) return;
            for (int g = 0; g <= 5; g++) RestoreGroup(g);
            for (int i = 0; i < scene.accentLights.Count; i++)
            {
                scene.accentLights[i].color = scene.accentColor[i];
                scene.accentLights[i].intensity = scene.accentIntensity[i];
            }
            // LED 顏色由 Update 的待機動畫接手
        }
    }
}
