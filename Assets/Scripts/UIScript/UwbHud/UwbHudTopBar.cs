using TMPro;
using UnityEngine;

namespace LetsPiu.UI
{
    /// <summary>
    /// 顶部比分条：红蓝积分（同时驱动进度条）、剩余时间、两侧旗帜上的总淘汰数，以及比分条下方的任务说明。
    /// 数据读自 UwbHudData，只在变化时才写文字。
    /// ModeLabel / ScoreLabel 显示模式名左右两半（对齐 SCU 的拆字标题，如「荣耀」「积分」）。
    /// </summary>
    public class UwbHudTopBar : MonoBehaviour
    {
        [SerializeField] TMP_Text timerText;
        [SerializeField] TMP_Text redScoreText;
        [SerializeField] TMP_Text blueScoreText;
        [SerializeField] TMP_Text redEliminatedText;
        [SerializeField] TMP_Text blueEliminatedText;
        [SerializeField] TMP_Text taskTitleText;
        [SerializeField] TMP_Text taskBodyText;
        [SerializeField] TMP_Text modeLabelText;
        [SerializeField] TMP_Text scoreLabelText;
        [SerializeField] UwbScoreBar scoreBar;
        [SerializeField] GameObject taskBarRoot;

        int m_Seconds = int.MinValue;
        bool m_Waiting;
        int m_RedScore = int.MinValue;
        int m_BlueScore = int.MinValue;
        int m_RedEliminated = int.MinValue;
        int m_BlueEliminated = int.MinValue;
        string m_TaskTitle;
        string m_TaskBody;
        string m_ModeDisplayName;

        void Awake()
        {
            EnsureModeLabels();
        }

        public void SetTaskBarVisible(bool visible)
        {
            if (taskBarRoot == null && taskTitleText != null)
                taskBarRoot = taskTitleText.transform.parent != null
                    ? taskTitleText.transform.parent.gameObject
                    : null;
            if (taskBarRoot != null && taskBarRoot.activeSelf != visible)
                taskBarRoot.SetActive(visible);
        }

        public void Refresh()
        {
            EnsureModeLabels();

            bool waiting = UwbHudData.IsPreMatchWait;
            if (m_Waiting != waiting)
            {
                m_Waiting = waiting;
                m_Seconds = int.MinValue;
            }

            if (waiting)
            {
                // 赛前显示本场总时长，不倒计时
                int total = Mathf.Max(0, Mathf.RoundToInt(UwbHudData.MatchDurationSeconds));
                if (m_Seconds != total)
                {
                    m_Seconds = total;
                    if (timerText != null)
                        timerText.text = FormatClock(total);
                }
            }
            else
            {
                int seconds = UwbHudData.RemainSeconds < 0f ? -1 : Mathf.CeilToInt(UwbHudData.RemainSeconds);
                if (m_Seconds != seconds)
                {
                    m_Seconds = seconds;
                    if (timerText != null)
                        timerText.text = seconds < 0 ? "--:--" : FormatClock(seconds);
                }
            }

            bool scoreChanged = false;
            if (m_RedScore != UwbHudData.RedScore)
            {
                m_RedScore = UwbHudData.RedScore;
                if (redScoreText != null)
                    redScoreText.text = m_RedScore.ToString();
                scoreChanged = true;
            }

            if (m_BlueScore != UwbHudData.BlueScore)
            {
                m_BlueScore = UwbHudData.BlueScore;
                if (blueScoreText != null)
                    blueScoreText.text = m_BlueScore.ToString();
                scoreChanged = true;
            }

            if (scoreChanged && scoreBar != null)
                scoreBar.Apply(m_RedScore, m_BlueScore);

            if (m_RedEliminated != UwbHudData.RedEliminated)
            {
                m_RedEliminated = UwbHudData.RedEliminated;
                if (redEliminatedText != null)
                    redEliminatedText.text = m_RedEliminated.ToString();
            }

            if (m_BlueEliminated != UwbHudData.BlueEliminated)
            {
                m_BlueEliminated = UwbHudData.BlueEliminated;
                if (blueEliminatedText != null)
                    blueEliminatedText.text = m_BlueEliminated.ToString();
            }

            if (m_TaskTitle != UwbHudData.TaskTitle)
            {
                m_TaskTitle = UwbHudData.TaskTitle;
                if (taskTitleText != null)
                    taskTitleText.text = m_TaskTitle;
            }

            if (m_TaskBody != UwbHudData.TaskBody)
            {
                m_TaskBody = UwbHudData.TaskBody;
                if (taskBodyText != null)
                    taskBodyText.text = m_TaskBody;
            }

            if (m_ModeDisplayName != UwbHudData.ModeDisplayName)
            {
                m_ModeDisplayName = UwbHudData.ModeDisplayName;
                // 与 SCU ApplySplitModeTitle 一致：按屏幕左右写，不按节点名。
                // 预制体里 ScoreLabel 在左（x≈-109），ModeLabel 在右（x≈47）。
                SplitDisplayName(m_ModeDisplayName, out string leftHalf, out string rightHalf);
                TMP_Text leftText;
                TMP_Text rightText;
                ResolveLeftRightLabels(out leftText, out rightText);
                if (leftText != null)
                    leftText.text = leftHalf;
                if (rightText != null)
                    rightText.text = rightHalf;
            }
        }

        void EnsureModeLabels()
        {
            if (modeLabelText != null && scoreLabelText != null)
                return;
            Transform root = transform;
            if (modeLabelText == null)
            {
                var t = root.Find("ModeLabel");
                if (t != null)
                    modeLabelText = t.GetComponent<TMP_Text>();
            }
            if (scoreLabelText == null)
            {
                var t = root.Find("ScoreLabel");
                if (t != null)
                    scoreLabelText = t.GetComponent<TMP_Text>();
            }
        }

        void ResolveLeftRightLabels(out TMP_Text leftText, out TMP_Text rightText)
        {
            EnsureModeLabels();
            leftText = null;
            rightText = null;
            if (scoreLabelText == null && modeLabelText == null)
                return;
            if (scoreLabelText == null)
            {
                leftText = modeLabelText;
                return;
            }
            if (modeLabelText == null)
            {
                leftText = scoreLabelText;
                return;
            }

            float ax = ((RectTransform)scoreLabelText.transform).anchoredPosition.x;
            float bx = ((RectTransform)modeLabelText.transform).anchoredPosition.x;
            if (ax <= bx)
            {
                leftText = scoreLabelText;
                rightText = modeLabelText;
            }
            else
            {
                leftText = modeLabelText;
                rightText = scoreLabelText;
            }
        }

        static void SplitDisplayName(string displayName, out string left, out string right)
        {
            if (string.IsNullOrEmpty(displayName))
            {
                left = string.Empty;
                right = string.Empty;
                return;
            }

            if (displayName.Length <= 2)
            {
                left = displayName;
                right = string.Empty;
                return;
            }

            left = displayName.Substring(0, 2);
            right = displayName.Substring(2);
        }

        static string FormatClock(int seconds)
        {
            return (seconds / 60).ToString("D2") + ":" + (seconds % 60).ToString("D2");
        }
    }
}
