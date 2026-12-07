using System.Collections.Generic;
using UnityEngine;

namespace LetsPiu.UI.ScoreCardCommon
{
    // 运行时动态挂到队长死亡特效根物体上，不修改特效预制体：
    // 给渲染器实例化材质，把特效里假的彩色卡片、碎片、灰色卡片贴图替换成真实队长卡片截图。
    // 识别方式：网格粒子里材质 _MT 贴图名为 BG02（彩色卡片，含碎片）的换存活截图；
    // 另一个 shader 的网格粒子里 _MainTex 贴图名为 BG01（最终停留的灰色底板）的换死亡截图。
    // 特效根节点被镜像（lossyScale.x 小于 0，红队用法）时，截图先水平翻转再赋给特效，
    // 与几何镜像抵消后，画面上的文字保持正向。
    public class CaptainDeadEffectTextureSwapper : MonoBehaviour
    {
        const string AliveSourceTextureName = "BG02";
        const string DeadSourceTextureName = "BG01";
        // 死亡特效 card 节点（碎片网格缩放 815）制作时对应的卡片宽度。
        const float AuthoredCardWidth = 815f;

        static readonly int MtId = Shader.PropertyToID("_MT");
        static readonly int MainTexId = Shader.PropertyToID("_MainTex");

        readonly List<ParticleSystemRenderer> aliveRenderers = new List<ParticleSystemRenderer>();
        readonly List<ParticleSystemRenderer> deadRenderers = new List<ParticleSystemRenderer>();
        readonly List<Material> instancedMaterials = new List<Material>();
        Texture2D flippedAlive;
        Texture2D flippedDead;
        bool collected;
        bool cardScaleRecorded;
        Vector3 authoredCardScale;

        public static CaptainDeadEffectTextureSwapper Attach(GameObject effect)
        {
            var swapper = effect.GetComponent<CaptainDeadEffectTextureSwapper>();
            return swapper != null ? swapper : effect.AddComponent<CaptainDeadEffectTextureSwapper>();
        }

        void OnDestroy()
        {
            if (flippedAlive != null) Destroy(flippedAlive);
            if (flippedDead != null) Destroy(flippedDead);
            for (int i = 0; i < instancedMaterials.Count; i++)
                if (instancedMaterials[i] != null) Destroy(instancedMaterials[i]);
        }

        public void Apply(Texture2D alive, Texture2D dead, RectTransform cardRect)
        {
            if (alive == null || dead == null) return;
            Collect();

            // 顶栏预制体把特效里的 card 节点（卡片、灰色底板、碎片都在里面）默认关闭了，这里在运行时打开。
            Transform card = transform.Find("VFX/card");
            if (card != null)
            {
                card.gameObject.SetActive(true);
                FitToCard(card, cardRect);
            }

            // 碎片和刀影（名字以 cha 开头）粒子在预制体里是循环播放的，只需播放一次。
            Transform shards = transform.Find("VFX/card/suipian");
            var allSystems = GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < allSystems.Length; i++)
            {
                var ps = allSystems[i];
                bool isShard = shards != null && ps.transform.IsChildOf(shards);
                if (!isShard && !ps.name.StartsWith("cha")) continue;
                var main = ps.main;
                main.loop = false;
            }

            bool mirrored = transform.lossyScale.x < 0f;
            Texture2D aliveTex = alive;
            Texture2D deadTex = dead;
            if (mirrored)
            {
                aliveTex = FlipHorizontally(ref flippedAlive, alive);
                deadTex = FlipHorizontally(ref flippedDead, dead);
            }

            SetTexture(aliveRenderers, aliveTex);
            SetTexture(deadRenderers, deadTex);
        }

        // 特效是按 815 宽的卡片制作的：特效中心对齐到卡片中心，card 节点按"卡片宽度 / 815"横向拉伸，
        // 卡片宽度再变时不需要改特效。只用宽度比例，不换算世界缩放（特效内部有 0.035 的缩放，与卡片并非 1:1）。
        // 基准缩放只记录一次，重复播放不会累积。
        void FitToCard(Transform card, RectTransform cardRect)
        {
            if (cardRect == null) return;
            if (!cardScaleRecorded)
            {
                cardScaleRecorded = true;
                authoredCardScale = card.localScale;
            }

            Vector3 center = cardRect.TransformPoint(cardRect.rect.center);
            Vector3 pos = transform.position;
            transform.position = new Vector3(center.x, center.y, pos.z);

            Vector3 scale = authoredCardScale;
            scale.x *= cardRect.rect.width / AuthoredCardWidth;
            card.localScale = scale;

            Debug.Log($"[CaptainDeadEffectTextureSwapper][位置] {name} frame={Time.frameCount} 卡片世界中心=({center.x:F1},{center.y:F1}) 卡片rect宽={cardRect.rect.width} 特效原位置=({pos.x:F1},{pos.y:F1}) 特效新位置=({transform.position.x:F1},{transform.position.y:F1}) 卡片缩放={authoredCardScale}→{scale}");
        }

        void Collect()
        {
            if (collected) return;
            collected = true;

            var renderers = GetComponentsInChildren<ParticleSystemRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                Material mat = renderers[i].sharedMaterial;
                if (mat == null) continue;
                // 最终灰色底板 BG (2) 用另一个 shader，只有 _MainTex，贴图是 BG01。
                if (!mat.HasProperty(MtId))
                {
                    Texture main = mat.HasProperty(MainTexId) ? mat.GetTexture(MainTexId) : null;
                    if (main != null && main.name == DeadSourceTextureName && renderers[i].renderMode == ParticleSystemRenderMode.Mesh)
                        deadRenderers.Add(renderers[i]);
                    continue;
                }
                Texture tex = mat.GetTexture(MtId);
                if (tex == null) continue;
                // BurstSparks03 这类火花粒子也引用了 BG02，只替换网格模式的卡片碎片。
                if (tex.name == AliveSourceTextureName)
                {
                    if (renderers[i].renderMode == ParticleSystemRenderMode.Mesh) aliveRenderers.Add(renderers[i]);
                }
            }
        }

        // 每个渲染器实例化一份自己的材质再换贴图（不改共享材质和预制体）。
        void SetTexture(List<ParticleSystemRenderer> renderers, Texture2D tex)
        {
            for (int i = 0; i < renderers.Count; i++)
            {
                Material mat = renderers[i].material;
                if (!instancedMaterials.Contains(mat)) instancedMaterials.Add(mat);
                mat.SetTexture(MtId, tex);
                if (mat.HasProperty(MainTexId)) mat.SetTexture(MainTexId, tex);
            }
        }

        // 用 Blit 的缩放和偏移做水平翻转，结果读回到可复用的 Texture2D。
        static Texture2D FlipHorizontally(ref Texture2D cache, Texture2D source)
        {
            int w = source.width, h = source.height;
            if (cache == null || cache.width != w || cache.height != h)
            {
                if (cache != null) Destroy(cache);
                cache = new Texture2D(w, h, TextureFormat.RGBA32, false);
            }

            // Blit 会改写 RenderTexture.active，必须先保存再 Blit。
            RenderTexture previous = RenderTexture.active;
            RenderTexture rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            UnityEngine.Graphics.Blit(source, rt, new Vector2(-1f, 1f), new Vector2(1f, 0f));
            RenderTexture.active = rt;
            cache.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            cache.Apply();
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);
            return cache;
        }
    }
}
