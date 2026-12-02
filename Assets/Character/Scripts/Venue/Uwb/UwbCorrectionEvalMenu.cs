#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace LetsPiu.Character.Uwb
{
    /// <summary>
    /// 纠偏延迟评测：Play 中（地图已加载）点菜单。网格用当前场景物理现建，
    /// 对 Sessions 里的会话按多组「总延迟 / 提前看」跑一遍，报告写到 uwb_records/eval/。
    /// </summary>
    static class UwbCorrectionEvalMenu
    {
        static readonly string[] Sessions =
        {
            "uwb_session_20261202_103038.jsonl",
            "uwb_session_20261202_103242.jsonl"
        };

        const float GridCell = 0.25f;
        const float OldGridRadius = 0.15f;
        const float OldGridPad = 0.15f;

        [MenuItem("LetsPiu/UWB/纠偏延迟评测（Play 中运行）")]
        static void Run()
        {
            if (!Application.isPlaying)
            {
                EditorUtility.DisplayDialog("纠偏延迟评测", "请先进入 Play（地图墙体在运行时才生成），再点此菜单。", "好");
                return;
            }

            VenueSpace space = UnityEngine.Object.FindObjectOfType<VenueSpace>();
            if (space == null)
            {
                EditorUtility.DisplayDialog("纠偏延迟评测", "场景里没有 VenueSpace。", "好");
                return;
            }

            string root = UwbRecordStore.DefaultDirectory;
            string evalDir = Path.Combine(root, "eval");
            Directory.CreateDirectory(evalDir);

            Physics.SyncTransforms();
            UwbVenueWalkGrid grid = BuildAndExport(space, evalDir, "grid_new", UwbRuntime.CorrectionAgentRadiusM, 0.05f);
            UwbVenueWalkGrid oldGrid = BuildAndExport(space, evalDir, "grid_old", OldGridRadius, OldGridPad);
            UwbVenueWalkGrid wallGrid = BuildAndExport(space, evalDir, "grid_wall", 0.01f, 0f);
            if (grid == null || !grid.Ready)
            {
                EditorUtility.DisplayDialog("纠偏延迟评测", "纠偏网格生成失败。", "好");
                return;
            }

            var variants = new List<UwbCorrectionEval.Variant>
            {
                new UwbCorrectionEval.Variant { name = "raw 不纠偏（参照）", delay = 2f, rawOnly = true },
                new UwbCorrectionEval.Variant { name = "2s 提前看0 新网格", delay = 2f, lookahead = 0f, grid = grid },
                new UwbCorrectionEval.Variant { name = "2s 提前看1 旧网格", delay = 2f, lookahead = 1f, grid = oldGrid },
                new UwbCorrectionEval.Variant { name = "2s 提前看1", delay = 2f, lookahead = 1f, grid = grid },
                new UwbCorrectionEval.Variant { name = "2s 提前看1.5", delay = 2f, lookahead = 1.5f, grid = grid },
                new UwbCorrectionEval.Variant { name = "2.5s 提前看1.5", delay = 2.5f, lookahead = 1.5f, grid = grid },
                new UwbCorrectionEval.Variant { name = "2.5s 提前看2", delay = 2.5f, lookahead = 2f, grid = grid },
                new UwbCorrectionEval.Variant { name = "3s 提前看1", delay = 3f, lookahead = 1f, grid = grid },
                new UwbCorrectionEval.Variant { name = "3s 提前看2", delay = 3f, lookahead = 2f, grid = grid },
                new UwbCorrectionEval.Variant { name = "4s 提前看1", delay = 4f, lookahead = 1f, grid = grid },
                new UwbCorrectionEval.Variant { name = "4s 提前看2", delay = 4f, lookahead = 2f, grid = grid },
                new UwbCorrectionEval.Variant { name = "4s 提前看3", delay = 4f, lookahead = 3f, grid = grid },
            };

            var report = new StringBuilder();
            report.Append("# 纠偏延迟评测 ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("\n\n");
            try
            {
                for (int s = 0; s < Sessions.Length; s++)
                {
                    string path = Path.Combine(root, "sessions", Sessions[s]);
                    if (!File.Exists(path))
                    {
                        report.Append("### ").Append(Sessions[s]).Append("\n文件不存在\n\n");
                        continue;
                    }

                    List<UwbCorrectionEval.Pose> poses = UwbCorrectionEval.LoadSession(path);
                    var results = new List<UwbCorrectionEval.Result>(variants.Count);
                    for (int v = 0; v < variants.Count; v++)
                    {
                        EditorUtility.DisplayProgressBar("纠偏延迟评测", $"{Sessions[s]}  {variants[v].name}",
                            (s * variants.Count + v) / (float)(Sessions.Length * variants.Count));
                        results.Add(UwbCorrectionEval.Run(poses, variants[v], wallGrid));
                    }

                    report.Append(UwbCorrectionEval.BuildReport(Sessions[s], results));
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            string reportPath = Path.Combine(evalDir,
                "report_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".md");
            File.WriteAllText(reportPath, report.ToString(), new UTF8Encoding(false));
            Debug.Log("[UwbEval] report " + reportPath + "\n" + report);
            EditorUtility.RevealInFinder(reportPath);
        }

        static UwbVenueWalkGrid BuildAndExport(VenueSpace space, string dir, string name, float radius, float pad)
        {
            UwbVenueWalkGrid g = UwbVenueWalkGrid.BuildForMap(space, 24f, 24f, GridCell, Layer.Obstacles, radius, pad);
            if (g != null)
                File.WriteAllText(Path.Combine(dir, name + ".txt"), g.ToText());
            return g;
        }
    }
}
#endif
