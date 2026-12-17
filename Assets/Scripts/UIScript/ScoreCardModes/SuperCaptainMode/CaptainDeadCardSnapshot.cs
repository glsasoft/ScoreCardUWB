using System.Collections.Generic;
using System.IO;
using LetsPiu.Base;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.UI;

namespace LetsPiu.UI.ScoreCardCommon
{
    // 队长卡片截图组件：同一帧内用画面相机离屏渲染两次（存活外观、死亡外观），
    // 渲染时只保留这张卡片自身的内容，从渲染结果中裁出卡片区域，再用卡片形状贴图的 alpha 做遮罩。
    // 两次渲染和外观还原都在同一帧的 Update 阶段完成，屏幕上不会出现灰色卡片。
    // 队长死亡流程里自动调用；也可在 Inspector 的组件菜单里手动触发。
    public class CaptainDeadCardSnapshot : MonoBehaviour
    {
        [SerializeField] string captureName = "Captain";
        [SerializeField] ScoreCardFightPlayerItem item;
        [SerializeField] Camera sourceCamera;
        // 卡片形状遮罩：只取 alpha。存活用彩色卡片贴图，死亡用灰色卡片贴图，留空则不遮罩。
        [SerializeField] Texture2D aliveMask;
        [SerializeField] Texture2D deadMask;
        // 遮罩贴图按蓝队（右侧，凸面朝左）绘制，红队卡片轮廓是左右镜像，需要勾选。
        [SerializeField] bool mirrorMaskHorizontally;
        [SerializeField] bool saveToDisk = true;

        public RectTransform CardRect => item != null ? (RectTransform)item.transform : null;
        public Texture2D AliveShot { get; private set; }
        public Texture2D DeadShot { get; private set; }

        readonly List<Transform> m_CardParts = new List<Transform>();
        readonly List<Renderer> m_HiddenRenderers = new List<Renderer>();
        readonly List<CanvasRenderer> m_CulledGraphics = new List<CanvasRenderer>();

        void Awake()
        {
            if (item == null) item = GetComponent<ScoreCardFightPlayerItem>();
        }

        void OnDestroy()
        {
            if (AliveShot != null) Destroy(AliveShot);
            if (DeadShot != null) Destroy(DeadShot);
        }

        [ContextMenu("截取存活图和死亡图")]
        void CaptureFromContextMenu() => CaptureDeathSequenceNow();

        // cardBgEffect：存活外观下替代卡片底图的彩色背景特效，不在卡片节点下，需要显式传入才会被截进去。
        public void CaptureDeathSequenceNow(GameObject cardBgEffect = null)
        {
            if (item == null) return;
            Camera cam = ResolveCamera();
            if (cam == null)
            {
                Debug.LogWarning("[CaptainDeadCardSnapshot] 找不到截图相机");
                return;
            }

            // 相机视口可能不是整屏（固定 16:9 留黑边）。RT 取整屏大小，视口比例才与上屏一致。
            int fullW = Screen.width, fullH = Screen.height;
            RectInt rect = GetCardPixelRect(cam, fullW, fullH);
            if (rect.width <= 0 || rect.height <= 0)
            {
                Debug.LogWarning("[CaptainDeadCardSnapshot] 卡片不在相机画面内");
                return;
            }

            LogCaptureContext(cam, rect, cardBgEffect);

            RenderTexture oldTarget = cam.targetTexture;
            RenderTexture rt = RenderTexture.GetTemporary(fullW, fullH, 24, RenderTextureFormat.ARGB32);
            try
            {
                IsolateCard(cardBgEffect);
                AliveShot = Replace(AliveShot, RenderCard(cam, rt, rect, "alive", aliveMask));
                item.SetSnapshotDeadVisual(true);
                DeadShot = Replace(DeadShot, RenderCard(cam, rt, rect, "dead", deadMask));
            }
            finally
            {
                item.SetSnapshotDeadVisual(false);
                RestoreIsolation();
                cam.targetTexture = oldTarget;
                RenderTexture.ReleaseTemporary(rt);
                // 本帧上屏前把被剔除的 UI 重新合批，避免出现一帧缺失。
                Canvas.ForceUpdateCanvases();
            }
        }

        // 截图位置排查日志：卡片、背景特效的屏幕 X 范围（像素）要和截图区域对得上；
        // 卡片层级链上每一级的 anchoredPosition 能看出是哪一级把卡片挪走了。
        void LogCaptureContext(Camera cam, RectInt rect, GameObject cardBgEffect)
        {
            var card = (RectTransform)item.transform;
            var sb = new System.Text.StringBuilder();
            sb.Append($"[CaptainDeadCardSnapshot][位置] {captureName} frame={Time.frameCount}");
            sb.Append($"\n  截图区域 x=[{rect.x},{rect.xMax}] y=[{rect.y},{rect.yMax}] 宽={rect.width} 高={rect.height}");
            sb.Append($"\n  相机={cam.name} 像素={cam.pixelWidth}x{cam.pixelHeight} pixelRect={cam.pixelRect} 位置={cam.transform.position}");
            sb.Append($"\n  卡片 activeInHierarchy={card.gameObject.activeInHierarchy} 屏幕x={ScreenXRange(cam, card)} rect宽={card.rect.width} anchoredPosition={card.anchoredPosition} pivot={card.pivot} 世界位置={card.position}");
            sb.Append($"\n  卡片层级={PathWithPos(card)}");

            Canvas canvas = card.GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                Canvas root = canvas.rootCanvas;
                sb.Append($"\n  Canvas={root.name} 模式={root.renderMode} scaleFactor={root.scaleFactor} 世界缩放={root.transform.lossyScale.x} 相机={(root.worldCamera != null ? root.worldCamera.name : "无")}");
            }

            Animator animator = card.GetComponentInParent<Animator>();
            if (animator != null && animator.isActiveAndEnabled && animator.layerCount > 0)
            {
                AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);
                sb.Append($"\n  Animator={animator.name} speed={animator.speed} 当前状态normalizedTime={state.normalizedTime:F3} 状态hash={state.shortNameHash}");
            }

            if (cardBgEffect != null)
            {
                var fx = cardBgEffect.transform as RectTransform;
                sb.Append($"\n  背景特效 active={cardBgEffect.activeSelf} 屏幕x={(fx != null ? ScreenXRange(cam, fx) : "非RectTransform")} anchoredPosition={(fx != null ? fx.anchoredPosition.ToString() : "-")} pivot={(fx != null ? fx.pivot.ToString() : "-")} 缩放={cardBgEffect.transform.localScale}");
                sb.Append($"\n  背景特效渲染器屏幕x={RendererScreenXRange(cam, cardBgEffect)}");
            }

            Debug.Log(sb.ToString());
        }

        static string ScreenXRange(Camera cam, RectTransform rt)
        {
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            float min = float.MaxValue, max = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                float x = cam.WorldToScreenPoint(corners[i]).x;
                min = Mathf.Min(min, x);
                max = Mathf.Max(max, x);
            }
            return $"[{min:F0},{max:F0}]";
        }

        static string RendererScreenXRange(Camera cam, GameObject go)
        {
            bool any = false;
            Bounds bounds = default;
            foreach (var r in go.GetComponentsInChildren<Renderer>(true))
            {
                if (r is ParticleSystemRenderer) continue;
                if (!any) { bounds = r.bounds; any = true; }
                else bounds.Encapsulate(r.bounds);
            }
            if (!any) return "无网格渲染器";
            float min = cam.WorldToScreenPoint(bounds.min).x;
            float max = cam.WorldToScreenPoint(bounds.max).x;
            return $"[{Mathf.Min(min, max):F0},{Mathf.Max(min, max):F0}]（仅非粒子渲染器）";
        }

        static string PathWithPos(Transform t)
        {
            var parts = new List<string>();
            for (; t != null; t = t.parent)
            {
                string pos = t is RectTransform r ? $"({r.anchoredPosition.x:F1},{r.anchoredPosition.y:F1})" : "";
                parts.Add(t.name + pos);
            }
            parts.Reverse();
            return string.Join("/", parts);
        }

        // 离屏渲染期间只保留卡片自身：其余 Renderer 暂时关闭，其余 UI 暂时剔除，熊猫等叠在卡片上的特效不会进截图。
        // 只改 enabled / cull，不改激活状态，动画和粒子进度不受影响；必须在同一帧内调用 RestoreIsolation，屏幕上看不到变化。
        void IsolateCard(GameObject cardBgEffect)
        {
            m_CardParts.Clear();
            item.CollectSnapshotParts(m_CardParts);
            if (cardBgEffect != null) m_CardParts.Add(cardBgEffect.transform);

            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                if (!r.enabled || IsCardPart(r.transform)) continue;
                r.enabled = false;
                m_HiddenRenderers.Add(r);
            }

            foreach (var g in FindObjectsByType<Graphic>(FindObjectsSortMode.None))
            {
                if (!g.isActiveAndEnabled || IsCardPart(g.transform)) continue;
                // 连杀名字用的是世界空间 TextMeshPro，没有 CanvasRenderer；访问 canvasRenderer 会抛异常，截图中断后顶栏队长卡片就不会播裂开变灰。
                if (!g.TryGetComponent(out CanvasRenderer cr) || cr.cull) continue;
                cr.cull = true;
                m_CulledGraphics.Add(cr);
            }
        }

        // 只还原被 IsolateCard 改过的对象。
        void RestoreIsolation()
        {
            foreach (var r in m_HiddenRenderers)
                if (r != null) r.enabled = true;
            foreach (var cr in m_CulledGraphics)
                if (cr != null) cr.cull = false;
            m_HiddenRenderers.Clear();
            m_CulledGraphics.Clear();
            m_CardParts.Clear();
        }

        bool IsCardPart(Transform t)
        {
            for (int i = 0; i < m_CardParts.Count; i++)
                if (t.IsChildOf(m_CardParts[i])) return true;
            return false;
        }

        // 渲染失败（fresh 为空）时保留旧图。
        static Texture2D Replace(Texture2D old, Texture2D fresh)
        {
            if (fresh == null) return old;
            if (old != null) Destroy(old);
            return fresh;
        }

        RectInt GetCardPixelRect(Camera cam, int fullW, int fullH)
        {
            var corners = new Vector3[4];
            ((RectTransform)item.transform).GetWorldCorners(corners);
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector3 p = cam.WorldToScreenPoint(corners[i]);
                minX = Mathf.Min(minX, p.x);
                maxX = Mathf.Max(maxX, p.x);
                minY = Mathf.Min(minY, p.y);
                maxY = Mathf.Max(maxY, p.y);
            }

            int x = Mathf.Clamp(Mathf.FloorToInt(minX), 0, fullW - 1);
            int y = Mathf.Clamp(Mathf.FloorToInt(minY), 0, fullH - 1);
            int w = Mathf.Clamp(Mathf.CeilToInt(maxX) - x, 0, fullW - x);
            int h = Mathf.Clamp(Mathf.CeilToInt(maxY) - y, 0, fullH - y);
            return new RectInt(x, y, w, h);
        }

        Texture2D RenderCard(Camera cam, RenderTexture rt, RectInt rect, string tag, Texture2D mask)
        {
            Canvas.ForceUpdateCanvases();
            RenderTexture previous = RenderTexture.active;
            // 临时 RT 内容是上次使用的残留，隔离后卡片周围不再有背景覆盖，先清成透明。
            RenderTexture.active = rt;
            GL.Clear(true, true, Color.clear);
            RenderTexture.active = previous;
            cam.targetTexture = rt;
            RenderCameraStandalone(cam);

            var tex = new Texture2D(rect.width, rect.height, TextureFormat.RGBA32, false);
            RenderTexture.active = rt;
            tex.ReadPixels(new Rect(rect.x, rect.y, rect.width, rect.height), 0, 0);
            RenderTexture.active = previous;

            if (mask != null) ApplyAlphaMask(tex, mask, mirrorMaskHorizontally);
            tex.Apply();

            string path = saveToDisk && Application.isEditor ? SavePng(tex, tag) : "未保存";
            Debug.Log($"[CaptainDeadCardSnapshot] {captureName} 截取{tag}图，相机={cam.name}，区域=({rect.x},{rect.y},{rect.width},{rect.height})，路径={path}");
            return tex;
        }

        // UWB 的 UICamera 是 URP Overlay 相机，单独 Render() 会被 URP 直接跳过，截图只剩透明黑。
        // 截图瞬间临时改成 Base 并清成透明，渲染完立刻还原，同一帧内屏幕上看不到变化。
        static void RenderCameraStandalone(Camera cam)
        {
            var data = cam.GetUniversalAdditionalCameraData();
            if (data == null || data.renderType != CameraRenderType.Overlay)
            {
                cam.Render();
                return;
            }

            CameraClearFlags oldFlags = cam.clearFlags;
            Color oldColor = cam.backgroundColor;
            data.renderType = CameraRenderType.Base;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.clear;
            try
            {
                cam.Render();
            }
            finally
            {
                data.renderType = CameraRenderType.Overlay;
                cam.clearFlags = oldFlags;
                cam.backgroundColor = oldColor;
            }
        }

        // mask 贴图不可读，先 Blit 缩放到目标尺寸的 RT，再读回 alpha。
        static void ApplyAlphaMask(Texture2D tex, Texture2D mask, bool mirror)
        {
            int w = tex.width, h = tex.height;
            // Blit 会改写 RenderTexture.active，必须先保存再 Blit。
            RenderTexture previous = RenderTexture.active;
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32);
            UnityEngine.Graphics.Blit(mask, rt);
            RenderTexture.active = rt;
            var maskTex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            maskTex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(rt);

            Color32[] pixels = tex.GetPixels32();
            Color32[] alpha = maskTex.GetPixels32();
            for (int y = 0; y < h; y++)
            {
                int row = y * w;
                for (int x = 0; x < w; x++)
                    pixels[row + x].a = alpha[row + (mirror ? w - 1 - x : x)].a;
            }
            tex.SetPixels32(pixels);
            Destroy(maskTex);
        }

        // 画面实际使用的相机：优先已激活的 UICamera，其次主相机。
        Camera ResolveCamera()
        {
            if (sourceCamera != null) return sourceCamera;
            if (UIRoot.S != null && UIRoot.S.uiCamera != null && UIRoot.S.uiCamera.isActiveAndEnabled)
                return UIRoot.S.uiCamera;
            if (CameraMgr.S != null && CameraMgr.S.mainCamera != null) return CameraMgr.S.mainCamera;
            return Camera.main;
        }

        string SavePng(Texture2D tex, string tag)
        {
            string root = Application.isEditor
                ? Path.Combine(Directory.GetParent(Application.dataPath).FullName, "CaptainCardCaptures")
                : Application.persistentDataPath;
            Directory.CreateDirectory(root);
            string path = Path.Combine(root, $"{captureName}_{tag}.png");
            File.WriteAllBytes(path, tex.EncodeToPNG());
            return path;
        }
    }
}
