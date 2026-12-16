// 材質工廠：自動偵測專案使用的渲染管線 (URP / 內建 / HDRP) 並挑選對應的 Shader。
using UnityEngine;
using UnityEngine.Rendering;

namespace BciDarts
{
    public static class Mats
    {
        static Shader litShader, unlitShader, overlayShader;

        static Shader Find(params string[] names)
        {
            for (int i = 0; i < names.Length; i++)
            {
                Shader s = Shader.Find(names[i]);
                if (s != null) return s;
            }
            return null;
        }

        static bool IsHdrp()
        {
            RenderPipelineAsset rp = GraphicsSettings.currentRenderPipeline;
            return rp != null && rp.GetType().Name.Contains("HD");
        }

        /// <summary>設定材質主色 (同時支援 URP 的 _BaseColor 與內建管線的 _Color)。</summary>
        public static void SetColor(Material m, Color c)
        {
            if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
            if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        }

        /// <summary>受光照影響的不透明材質。</summary>
        public static Material Lit(Color c, float smoothness = 0.3f, float metallic = 0f)
        {
            if (litShader == null)
            {
                litShader = IsHdrp()
                    ? Find("HDRP/Lit", "Universal Render Pipeline/Lit", "Standard")
                    : Find("Universal Render Pipeline/Lit", "Standard", "HDRP/Lit");
                if (litShader == null) litShader = Find("Sprites/Default");
            }
            Material m = new Material(litShader);
            SetColor(m, c);
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
            return m;
        }

        /// <summary>Lit 材質的光澤 (smoothness) 與金屬感；不是 Lit 材質時沒有作用。</summary>
        public static void SetGloss(Material m, float smoothness, float metallic)
        {
            if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
            if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
            if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        }

        public static float GetGloss(Material m)
        {
            return m.HasProperty("_Smoothness") ? m.GetFloat("_Smoothness") : m.HasProperty("_Glossiness") ? m.GetFloat("_Glossiness") : 0f;
        }

        public static float GetMetallic(Material m) { return m.HasProperty("_Metallic") ? m.GetFloat("_Metallic") : 0f; }

        /// <summary>不受光照影響、自發光感的不透明材質 (燈條、亮起的分區)。</summary>
        public static Material Unlit(Color c)
        {
            if (unlitShader == null)
            {
                unlitShader = IsHdrp()
                    ? Find("HDRP/Unlit", "Universal Render Pipeline/Unlit", "Unlit/Color")
                    : Find("Universal Render Pipeline/Unlit", "Unlit/Color", "HDRP/Unlit");
                if (unlitShader == null) unlitShader = Find("Sprites/Default");
            }
            Material m = new Material(unlitShader);
            SetColor(m, c);
            return m;
        }

        /// <summary>半透明疊加材質 (準心等)。</summary>
        public static Material Overlay(Color c)
        {
            if (overlayShader == null) overlayShader = Find("Sprites/Default", "UI/Default");
            Material m = new Material(overlayShader);
            SetColor(m, c);
            return m;
        }
    }
}
