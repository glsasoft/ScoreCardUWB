using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LetsPiu.UI
{
    /// <summary>
    /// 底部队员卡片：编号角标、头像、姓名、击杀/死亡。
    /// 10 人档沿用 PSD 横版卡片；20 人档改竖版（头像在上、编号压头像下缘、姓名居中、击杀/死亡在下）；
    /// 40 人档头像居中，显示姓名、战绩和复活倒计时。
    /// </summary>
    public class UwbPlayerCardItem : MonoBehaviour
    {
        [SerializeField] UwbAvatarView avatarView;
        [SerializeField] TMP_Text numberText;
        [SerializeField] TMP_Text nameText;
        [SerializeField] TMP_Text killsText;
        [SerializeField] TMP_Text deathsText;
        [SerializeField] GameObject statsRow;
        [SerializeField] TMP_Text deadTipText;
        [SerializeField] CanvasGroup contentGroup;
        [SerializeField] float deadAlpha = 0.5f;

        const int Bg = 0;
        const int Border = 1;
        const int Badge = 2;
        const int Number = 3;
        const int Name = 4;
        const int Avatar = 5;
        const int KillLabel = 6;
        const int Kills = 7;
        const int DeathLabel = 8;
        const int Deaths = 9;
        const int DeadTip = 10;

        static readonly string[] ChildPaths =
        {
            "Content/Bg",
            "Content/Border",
            "Content/Badge",
            "Content/Number",
            "Content/Name",
            "Content/Avatar",
            "Content/StatsRow/KillLabel",
            "Content/StatsRow/Kills",
            "Content/StatsRow/DeathLabel",
            "Content/StatsRow/Deaths",
            "Content/DeadTip",
        };

        struct Snap
        {
            public Vector2 pos;
            public Vector2 size;
            public Vector3 scale;
            public float font;
            public TextAlignmentOptions align;
            public TextOverflowModes overflow;
            public bool wrap;
            public string str;
            public int sibling;
        }

        // 所有卡片共用 10 人档的原始布局；克隆体可能来自已改过的模板，所以只在第一次（未改动时）记录
        static Snap[] s_Base;

        readonly RectTransform[] m_Rts = new RectTransform[ChildPaths.Length];
        readonly TMP_Text[] m_Txts = new TMP_Text[ChildPaths.Length];
        bool m_Bound;

        Sprite m_Avatar;
        int m_Number = int.MinValue;
        string m_Name;
        int m_Kills = int.MinValue;
        int m_Deaths = int.MinValue;
        int m_Revive = int.MinValue;
        bool m_Dead;
        bool m_HasState;
        UwbHudRosterMode m_Density = UwbHudRosterMode.Ten;
        bool m_ShowEmptySlot;

        public RectTransform Rect => (RectTransform)transform;

        public int PlayerNumber => m_Number;

        // UWB 的流光和加分按连杀档位变色，与玩家队色无关。
        const int ExtraScoreBlueMaxCombo = 4;
        const float ExtraScoreHoldSeconds = 1.5f;
        const float ExtraScoreEndSeconds = 0.95f;
        const int ExtraScoreOrderOffset = 60;

        GameObject m_ExtraScoreVfx;
        Coroutine m_ExtraScoreRoutine;

        // SCU 20v20 的底光和描边尺寸。冲击波网格直径 2，粒径 5，节点缩放约 31.8。
        const float StreakAuthoredWidth = 531f;
        const float StreakAuthoredHeight = 198f;
        const float StreakRingDiameter = 318f;
        const int StreakOrderOffset = 20;
        const float StreakHoldSeconds = 2f;
        const float StreakFadeSeconds = 0.5f;

        GameObject m_StreakVfx;
        Coroutine m_StreakRoutine;

        /// <summary>连杀特效：卡片流光（每次连杀都播）加 Combo N 数字（extraScore 大于 0 才播）。</summary>
        public void PlayComboEffects(int comboCount, int extraScore)
        {
            if (comboCount <= 0 || !isActiveAndEnabled)
                return;
            PlayStreak(comboCount);
            PlayExtraScore(comboCount, extraScore);
        }

        void PlayStreak(int comboCount)
        {
            UwbHighlightConfig config = UwbHighlightConfig.Load();
            GameObject prefab = config == null
                ? null
                : (comboCount > ExtraScoreBlueMaxCombo ? config.cardStreakRed : config.cardStreakBlue);
            if (prefab == null)
                return;

            StopStreak();

            GameObject go = Instantiate(prefab, transform, false);
            m_StreakVfx = go;

            UnityEngine.Rect card = Rect.rect;
            float sx = card.width > 1f ? card.width / StreakAuthoredWidth : 1f;
            float sy = card.height > 1f ? card.height / StreakAuthoredHeight : 1f;
            float fit = Mathf.Min(sx, sy);
            Transform t = go.transform;
            t.localRotation = Quaternion.identity;
            t.localScale = Vector3.one * fit;
            t.localPosition = card.center;

            // 只有底光和描边需要贴满卡片，扫光、圆环和星点保持等比。
            // 首场直接用 10 人模板时还没有走过布局绑定。
            RectTransform avatar = avatarView != null ? avatarView.transform as RectTransform : null;
            Vector3 center = avatar != null ? avatar.TransformPoint(avatar.rect.center) : t.position;
            foreach (Transform child in go.GetComponentsInChildren<Transform>(true))
            {
                child.gameObject.layer = gameObject.layer;
                switch (child.name)
                {
                    case "Glow":
                    case "OutLine":
                        child.localScale = Vector3.Scale(child.localScale, new Vector3(sx / fit, sy / fit, 1f));
                        break;
                    case "ShockWave":
                        child.position = center;
                        if (avatar != null)
                            child.localScale *= avatar.rect.width * avatar.localScale.x / (StreakRingDiameter * fit);
                        break;
                    case "Lizi":
                        child.position = center;
                        var main = child.GetComponent<ParticleSystem>().main;
                        main.scalingMode = ParticleSystemScalingMode.Hierarchy;
                        break;
                }
            }

            ApplyVfxOrder(go, StreakOrderOffset);
            go.SetActive(true);
            m_StreakRoutine = StartCoroutine(RunStreak(go));
        }

        System.Collections.IEnumerator RunStreak(GameObject go)
        {
            yield return new WaitForSecondsRealtime(StreakHoldSeconds);
            foreach (ParticleSystem ps in go.GetComponentsInChildren<ParticleSystem>(true))
                ps.Stop(false, ParticleSystemStopBehavior.StopEmitting);
            yield return new WaitForSecondsRealtime(StreakFadeSeconds);
            m_StreakRoutine = null;
            StopStreak();
        }

        void StopStreak()
        {
            if (m_StreakRoutine != null)
            {
                StopCoroutine(m_StreakRoutine);
                m_StreakRoutine = null;
            }

            if (m_StreakVfx != null)
            {
                Destroy(m_StreakVfx);
                m_StreakVfx = null;
            }
        }

        /// <summary>连杀加分特效：按本卡片当前尺寸缩放，先播进入动画，停留后播淡出动画再销毁。extraScore 小于等于 0 不播。</summary>
        void PlayExtraScore(int comboCount, int extraScore)
        {
            if (comboCount <= 0 || extraScore <= 0 || !isActiveAndEnabled)
                return;

            UwbHighlightConfig config = UwbHighlightConfig.Load();
            GameObject prefab = config == null
                ? null
                : (comboCount > ExtraScoreBlueMaxCombo ? config.cardExtraScoreRed : config.cardExtraScoreBlue);
            if (prefab == null)
                return;

            StopExtraScore();

            GameObject go = Instantiate(prefab, transform, false);
            m_ExtraScoreVfx = go;
            Transform t = go.transform;
            t.localRotation = Quaternion.identity;
            // 预制体在 Default 层，UI 相机不渲染，要跟卡片同层
            foreach (Transform child in go.GetComponentsInChildren<Transform>(true))
                child.gameObject.layer = gameObject.layer;

            // 原动画将重影纵向放大到近两倍，小卡只保留主文字的弹入和淡出。
            t.Find("Canvas_Eff").gameObject.SetActive(false);
            t.Find("VFX").localScale *= 0.6f;
            t.Find("Canvas/Numerical").GetComponent<TMP_Text>().text = extraScore.ToString();
            if (comboCount <= ExtraScoreBlueMaxCombo)
            {
                // 蓝档原来的浅色字面缩小后会和白描边融在一起。
                foreach (var text in t.Find("Canvas").GetComponentsInChildren<TMP_Text>())
                    text.color = new Color(0.07f, 0.25f, 0.65f);
            }

            // 含描边的 COMBO 和两位数字约 250×65，视觉中心在原点左下。
            UnityEngine.Rect card = Rect.rect;
            bool wide = m_Density == UwbHudRosterMode.Ten;
            float width = card.width * (wide ? 0.6f : 0.76f);
            float fit = Mathf.Min(width / 250f, card.height * 0.275f / 65f);
            // 横卡避开右上编号，竖卡放在头像上，双排卡放在战绩下方。
            float x = wide ? 0.36f : 0.5f;
            float y = wide ? 0.87f : m_Density == UwbHudRosterMode.Twenty ? 0.8f : 0.19f;
            t.localScale = Vector3.one * fit;
            t.localPosition = card.min + new Vector2(card.width * x, card.height * y)
                + new Vector2(extraScore < 10 ? 40f : 20f, 22f) * fit;

            ApplyVfxOrder(go, ExtraScoreOrderOffset);
            go.SetActive(true);
            PlayVfxState(go, "Combo_Enter");
            m_ExtraScoreRoutine = StartCoroutine(RunExtraScore(go));
        }

        System.Collections.IEnumerator RunExtraScore(GameObject go)
        {
            yield return new WaitForSecondsRealtime(ExtraScoreHoldSeconds);
            PlayVfxState(go, "Combo_End");
            yield return new WaitForSecondsRealtime(ExtraScoreEndSeconds);
            m_ExtraScoreRoutine = null;
            StopExtraScore();
        }

        void StopExtraScore()
        {
            if (m_ExtraScoreRoutine != null)
            {
                StopCoroutine(m_ExtraScoreRoutine);
                m_ExtraScoreRoutine = null;
            }

            if (m_ExtraScoreVfx != null)
            {
                Destroy(m_ExtraScoreVfx);
                m_ExtraScoreVfx = null;
            }
        }

        void OnDisable()
        {
            StopExtraScore();
            StopStreak();
        }

        static void PlayVfxState(GameObject go, string state)
        {
            var animator = go.GetComponent<Animator>();
            if (animator == null || !animator.isActiveAndEnabled)
                return;
            animator.Play(state, 0, 0f);
            animator.Update(0f);
        }

        // 特效预制体里粒子的 sortingOrder 很小，会被面板 Canvas 压住，按 HUD 层级整体抬高
        void ApplyVfxOrder(GameObject go, int orderOffset)
        {
            // HUD 面板 Canvas 自己 overrideSorting（例如 100），rootCanvas 是上层的 0，必须取祖先里最高的
            int hudOrder = 0;
            foreach (Canvas c in GetComponentsInParent<Canvas>(true))
                hudOrder = Mathf.Max(hudOrder, c.sortingOrder);
            int baseOrder = hudOrder + orderOffset;
            foreach (Renderer r in go.GetComponentsInChildren<Renderer>(true))
                r.sortingOrder += baseOrder;
            foreach (Canvas c in go.GetComponentsInChildren<Canvas>(true))
            {
                c.overrideSorting = true;
                c.sortingOrder += baseOrder;
            }
        }

        public void SetEmpty()
        {
            // 10 人档空槽保留占位；20/40 多余槽隐藏
            if (m_ShowEmptySlot)
            {
                if (!gameObject.activeSelf)
                    gameObject.SetActive(true);
                if (contentGroup != null)
                    contentGroup.alpha = 0.15f;
                if (statsRow != null)
                    statsRow.SetActive(false);
                if (deadTipText != null)
                    deadTipText.gameObject.SetActive(false);
                if (nameText != null)
                    nameText.text = string.Empty;
                if (numberText != null)
                    numberText.text = string.Empty;
                if (avatarView != null)
                    avatarView.SetSprite(null);
            }
            else if (gameObject.activeSelf)
            {
                gameObject.SetActive(false);
            }

            m_HasState = false;
            // 文字已清空，缓存也要作废，否则同一个人再回来时不会重写文字
            m_Number = int.MinValue;
            m_Name = null;
            m_Avatar = null;
            m_Kills = int.MinValue;
            m_Deaths = int.MinValue;
        }

        public void Apply(UwbHudPlayer player)
        {
            if (!gameObject.activeSelf)
                gameObject.SetActive(true);

            if (m_Number != player.number)
            {
                m_Number = player.number;
                if (numberText != null)
                    numberText.text = player.number.ToString("D2");
            }

            if (m_Name != player.name)
            {
                m_Name = player.name;
                if (nameText != null)
                    nameText.text = player.name;
            }

            if (m_Avatar != player.avatar)
            {
                m_Avatar = player.avatar;
                if (avatarView != null)
                    avatarView.SetSprite(player.avatar);
            }

            if (m_Kills != player.kills)
            {
                m_Kills = player.kills;
                if (killsText != null)
                    killsText.text = player.kills.ToString("D2");
            }

            if (m_Deaths != player.deaths)
            {
                m_Deaths = player.deaths;
                if (deathsText != null)
                    deathsText.text = player.deaths.ToString("D2");
            }

            bool dead = player.IsDead;
            if (!m_HasState || m_Dead != dead || (dead && m_Revive != player.reviveSeconds))
            {
                m_HasState = true;
                m_Dead = dead;
                m_Revive = player.reviveSeconds;
                if (contentGroup != null)
                    contentGroup.alpha = dead ? deadAlpha : 1f;
                // 10 人档倒计时替换战绩，20 人档另占一行，40 人档替换中间的头像。
                bool forty = m_Density == UwbHudRosterMode.Forty;
                if (forty)
                    SetActive(Avatar, !dead);
                if (statsRow != null)
                    statsRow.SetActive(!dead || m_Density != UwbHudRosterMode.Ten);
                if (deadTipText != null)
                {
                    deadTipText.gameObject.SetActive(dead);
                    if (dead)
                        deadTipText.text = player.reviveSeconds > 0
                            ? player.reviveSeconds + (forty ? "s\n可复活" : "s可复活")
                            : "待复活";
                }
            }
        }

        Image m_BorderImage;
        Sprite m_BorderSprite;
        Color m_BorderColor = Color.white;
        bool m_Overridden;

        static Sprite s_RedBorderSprite;
        static Sprite s_BlueBorderSprite;
        static Sprite s_TeamBorderSprite;

        /// <summary>非红蓝模式覆盖：statusText 非空时替换战绩行；accent 为队伍色，用来给圆角描边上色。必须在 Apply 之后调用。</summary>
        public void SetOverride(string statusText, float alpha, Color? accent)
        {
            m_Overridden = true;
            if (contentGroup != null)
                contentGroup.alpha = alpha;
            if (statusText != null)
            {
                if (m_Density == UwbHudRosterMode.Forty)
                    SetActive(Avatar, false);
                if (statsRow != null)
                    statsRow.SetActive(false);
                if (deadTipText != null)
                {
                    deadTipText.gameObject.SetActive(true);
                    deadTipText.text = statusText;
                }
            }

            BindChildren();
            HideTeamAccent();
            ApplyBorderTeamColor(accent);
        }

        public void ClearOverride()
        {
            if (!m_Overridden)
                return;
            m_Overridden = false;
            m_HasState = false;
            HideTeamAccent();
            ApplyBorderTeamColor(null);
        }

        // 旧版联盟卡片会在底部生成队伍色条，清掉以免热更后还留着
        void HideTeamAccent()
        {
            Transform accent = transform.Find("TeamAccent");
            if (accent != null)
                accent.gameObject.SetActive(false);
        }

        void ApplyBorderTeamColor(Color? teamColor)
        {
            CacheBorderImage();
            SetActive(Border, true);
            if (m_BorderImage == null)
                return;

            if (!teamColor.HasValue)
            {
                if (m_BorderSprite != null)
                    m_BorderImage.sprite = m_BorderSprite;
                m_BorderImage.color = m_BorderColor;
                return;
            }

            RememberBorderSprites();
            Color color = teamColor.Value;
            color.a = 1f;
            // 红、蓝直接用积分模式那两张描边，和其他队色只换颜色
            if (SameColor(color, LetsPiu.UI.ScoreCardCommon.AllianceTeamUtil.TeamColor(0)) && s_RedBorderSprite != null)
            {
                m_BorderImage.sprite = s_RedBorderSprite;
                m_BorderImage.color = Color.white;
                return;
            }

            if (SameColor(color, LetsPiu.UI.ScoreCardCommon.AllianceTeamUtil.TeamColor(1)) && s_BlueBorderSprite != null)
            {
                m_BorderImage.sprite = s_BlueBorderSprite;
                m_BorderImage.color = Color.white;
                return;
            }

            Sprite teamBorder = TeamBorderSprite(m_BorderSprite != null ? m_BorderSprite : m_BorderImage.sprite);
            if (teamBorder != null)
                m_BorderImage.sprite = teamBorder;
            m_BorderImage.color = color;
        }

        void CacheBorderImage()
        {
            if (m_BorderImage != null)
                return;
            if (m_Rts[Border] == null)
                return;
            m_BorderImage = m_Rts[Border].GetComponent<Image>();
            if (m_BorderImage == null)
                return;
            m_BorderSprite = m_BorderImage.sprite;
            m_BorderColor = m_BorderImage.color;
            RememberSprite(m_BorderSprite);
        }

        static void RememberBorderSprites()
        {
            if (s_RedBorderSprite != null && s_BlueBorderSprite != null)
                return;
            UwbPlayerCardItem[] cards = FindObjectsByType<UwbPlayerCardItem>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (int i = 0; i < cards.Length; i++)
            {
                if (cards[i] == null)
                    continue;
                Transform border = cards[i].transform.Find("Content/Border");
                Image image = border != null ? border.GetComponent<Image>() : null;
                if (image != null)
                    RememberSprite(image.sprite);
            }
        }

        static void RememberSprite(Sprite sprite)
        {
            if (sprite == null)
                return;
            if (sprite.name.IndexOf("blue", System.StringComparison.OrdinalIgnoreCase) >= 0)
                s_BlueBorderSprite = sprite;
            else if (sprite.name.IndexOf("red", System.StringComparison.OrdinalIgnoreCase) >= 0)
                s_RedBorderSprite = sprite;
        }

        static bool SameColor(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) < 0.02f
                && Mathf.Abs(a.g - b.g) < 0.02f
                && Mathf.Abs(a.b - b.b) < 0.02f;
        }

        // 红蓝描边切图本身带队色，绿紫黄要先收成明暗框，再乘队伍色
        static Sprite TeamBorderSprite(Sprite source)
        {
            if (s_TeamBorderSprite != null)
                return s_TeamBorderSprite;
            if (source == null || source.texture == null)
                return null;

            Texture2D readable = CopyTexture(source.texture);
            if (readable == null)
                return null;

            Color[] pixels = readable.GetPixels();
            for (int i = 0; i < pixels.Length; i++)
            {
                Color p = pixels[i];
                float lum = p.r * 0.299f + p.g * 0.587f + p.b * 0.114f;
                // 提亮后再乘队色，绿紫黄描边的亮度才接近积分模式红蓝描边
                lum = Mathf.Clamp01(lum * 1.65f);
                pixels[i] = new Color(lum, lum, lum, p.a);
            }

            readable.SetPixels(pixels);
            readable.Apply(false, false);
            readable.name = "hud_card_border_team";
            readable.hideFlags = HideFlags.HideAndDontSave;

            Rect rect = source.rect;
            Vector2 pivot = new Vector2(
                rect.width > 0f ? source.pivot.x / rect.width : 0.5f,
                rect.height > 0f ? source.pivot.y / rect.height : 0.5f);
            s_TeamBorderSprite = Sprite.Create(readable, rect, pivot, source.pixelsPerUnit, 0, SpriteMeshType.FullRect, source.border);
            s_TeamBorderSprite.name = "hud_card_border_team";
            s_TeamBorderSprite.hideFlags = HideFlags.HideAndDontSave;
            return s_TeamBorderSprite;
        }

        static Texture2D CopyTexture(Texture source)
        {
            int width = source.width;
            int height = source.height;
            RenderTexture rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            UnityEngine.Graphics.Blit(source, rt);
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            var copy = new Texture2D(width, height, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
            copy.Apply(false, false);
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            return copy;
        }

        /// <summary>按 10/20/40 档切换卡片版式。w/h 是该档单张卡片尺寸（画布单位）。</summary>
        public void ApplyRosterDensity(UwbHudRosterMode mode, bool keepEmptySlotVisible, float w, float h)
        {
            m_Density = mode;
            m_ShowEmptySlot = keepEmptySlotVisible;
            m_HasState = false;

            BindChildren();
            CaptureBaseline();
            RestoreBaseline();

            bool forty = mode == UwbHudRosterMode.Forty;
            SetActive(Badge, !forty);
            SetActive(Number, !forty);

            // 头像跟随整卡的存活、死亡和空槽透明度。
            SetActive(Avatar, true);

            if (mode == UwbHudRosterMode.Twenty)
                LayoutTwenty(w, h);
            else if (forty)
                LayoutForty(w, h);
        }

        void BindChildren()
        {
            if (m_Bound)
                return;
            m_Bound = true;
            for (int i = 0; i < ChildPaths.Length; i++)
            {
                Transform t = transform.Find(ChildPaths[i]);
                if (t == null)
                    continue;
                m_Rts[i] = (RectTransform)t;
                m_Txts[i] = t.GetComponent<TMP_Text>();
            }
        }

        void CaptureBaseline()
        {
            if (s_Base != null)
                return;
            s_Base = new Snap[ChildPaths.Length];
            for (int i = 0; i < ChildPaths.Length; i++)
            {
                RectTransform rt = m_Rts[i];
                if (rt == null)
                    continue;
                var s = new Snap
                {
                    pos = rt.anchoredPosition,
                    size = rt.sizeDelta,
                    scale = rt.localScale,
                    sibling = rt.GetSiblingIndex(),
                };
                TMP_Text t = m_Txts[i];
                if (t != null)
                {
                    s.font = t.fontSize;
                    s.align = t.alignment;
                    s.overflow = t.overflowMode;
                    s.wrap = t.enableWordWrapping;
                    s.str = t.text;
                }

                s_Base[i] = s;
            }
        }

        void RestoreBaseline()
        {
            for (int i = 0; i < ChildPaths.Length; i++)
            {
                RectTransform rt = m_Rts[i];
                if (rt == null)
                    continue;
                Snap s = s_Base[i];
                rt.anchoredPosition = s.pos;
                rt.sizeDelta = s.size;
                rt.localScale = s.scale;
                rt.SetSiblingIndex(s.sibling);
                TMP_Text t = m_Txts[i];
                if (t == null)
                    continue;
                t.fontSize = s.font;
                t.alignment = s.align;
                t.overflowMode = s.overflow;
                t.enableWordWrapping = s.wrap;
                if (i == KillLabel || i == DeathLabel)
                    t.text = s.str;
            }
        }

        void SetActive(int key, bool active)
        {
            if (m_Rts[key] != null)
                m_Rts[key].gameObject.SetActive(active);
        }

        // 局部坐标：左上角为原点，y 向下为正
        void Place(int key, float x, float y, float w, float h)
        {
            RectTransform rt = m_Rts[key];
            if (rt == null)
                return;
            rt.anchoredPosition = new Vector2(x, -y);
            rt.sizeDelta = new Vector2(w, h);
        }

        void Style(int key, float font, TextAlignmentOptions align)
        {
            TMP_Text t = m_Txts[key];
            if (t == null)
                return;
            t.fontSize = font;
            t.alignment = align;
            t.overflowMode = TextOverflowModes.Overflow;
        }

        // 单行显示，超宽时按字宽截断并加省略号；矩形要高于一行字高，否则 TMP 一个字都不显示，所以配合顶部对齐
        void StyleSingleLineEllipsis(int key, float font)
        {
            TMP_Text t = m_Txts[key];
            if (t == null)
                return;
            t.fontSize = font;
            t.alignment = TextAlignmentOptions.Top;
            t.enableWordWrapping = false;
            t.overflowMode = TextOverflowModes.Ellipsis;
        }

        void SetText(int key, string s)
        {
            if (m_Txts[key] != null)
                m_Txts[key].text = s;
        }

        // 20 人档：头像在上，编号压头像下缘，姓名居中，击杀/死亡在下，倒计时再下一行
        void LayoutTwenty(float w, float h)
        {
            Place(Bg, 0f, 0f, w, h);
            Place(Border, 0f, 0f, w, h);

            const float AvatarScale = 0.85f;
            float avatarSize = m_Rts[Avatar] != null ? s_Base[Avatar].size.x * AvatarScale : 0f;
            const float AvatarTop = 4f;
            if (m_Rts[Avatar] != null)
            {
                m_Rts[Avatar].localScale = Vector3.one * AvatarScale;
                m_Rts[Avatar].anchoredPosition = new Vector2((w - avatarSize) * 0.5f, -AvatarTop);
            }

            float avatarBottom = AvatarTop + avatarSize;
            const float BadgeW = 34f;
            const float BadgeH = 19f;
            float badgeY = avatarBottom - BadgeH * 0.5f - 2f;
            Place(Badge, (w - BadgeW) * 0.5f, badgeY, BadgeW, BadgeH);
            Place(Number, (w - BadgeW) * 0.5f, badgeY, BadgeW, BadgeH);
            Style(Number, 11f, TextAlignmentOptions.Center);

            float nameY = badgeY + BadgeH + 2f;
            Place(Name, 2f, nameY, w - 4f, 20f);
            StyleSingleLineEllipsis(Name, 13f);

            LayoutStatsRow(w, nameY + 18f, 20f, 10f, 14f);
            Place(DeadTip, 2f, nameY + 36f, w - 4f, 15f);
            Style(DeadTip, 11f, TextAlignmentOptions.Center);
        }

        // 40 人档：上方留给昵称，战绩分列两侧，避免白字压在原色头像上。
        void LayoutForty(float w, float h)
        {
            Place(Bg, 0f, 0f, w, h);
            Place(Border, 0f, 0f, w, h);
            Place(Name, 2f, 1f, w - 4f, 20f);
            StyleSingleLineEllipsis(Name, 12f);

            const float NameHeight = 14f;
            float centerY = (NameHeight + h - 2f) * 0.5f;
            float size = Mathf.Min(h - NameHeight - 2f, w * 0.45f);
            float side = (w - size) * 0.5f;
            if (m_Rts[Avatar] != null)
            {
                m_Rts[Avatar].localScale = Vector3.one * (size / s_Base[Avatar].size.x);
                m_Rts[Avatar].anchoredPosition = new Vector2(side, size * 0.5f - centerY);
            }

            SetText(KillLabel, "击");
            SetText(DeathLabel, "死");
            Place(KillLabel, 2f, centerY - 19f, side - 2f, 14f);
            Place(DeathLabel, w - side, centerY - 19f, side - 2f, 14f);
            Place(Kills, 2f, centerY - 9f, side - 2f, 16f);
            Place(Deaths, w - side, centerY - 9f, side - 2f, 16f);
            Style(KillLabel, 9f, TextAlignmentOptions.Center);
            Style(DeathLabel, 9f, TextAlignmentOptions.Center);
            Style(Kills, 12f, TextAlignmentOptions.Center);
            Style(Deaths, 12f, TextAlignmentOptions.Center);

            Place(DeadTip, 2f, NameHeight, w - 4f, h - NameHeight - 2f);
            Style(DeadTip, 10f, TextAlignmentOptions.Center);
        }

        // 一行「击 00 死 00」居中排在卡片宽度内
        void LayoutStatsRow(float w, float y, float rowH, float labelFont, float valueFont)
        {
            SetText(KillLabel, "击");
            SetText(DeathLabel, "死");

            const float LabelW = 12f;
            const float ValueW = 21f;
            const float Gap = 6f;
            float groupW = LabelW + ValueW;
            float total = groupW * 2f + Gap;
            float x0 = (w - total) * 0.5f;

            Place(KillLabel, x0, y, LabelW, rowH);
            Place(Kills, x0 + LabelW, y, ValueW, rowH);
            Place(DeathLabel, x0 + groupW + Gap, y, LabelW, rowH);
            Place(Deaths, x0 + groupW + Gap + LabelW, y, ValueW, rowH);

            Style(KillLabel, labelFont, TextAlignmentOptions.Left);
            Style(DeathLabel, labelFont, TextAlignmentOptions.Left);
            Style(Kills, valueFont, TextAlignmentOptions.Left);
            Style(Deaths, valueFont, TextAlignmentOptions.Left);
        }
    }
}
