//=====================================================================
//  HTNX工具箱 —— 尺寸检查：批量选中“悬空/断链”尺寸
//  入口：菜单「HTNX工具箱 → 选中悬空尺寸...」
//  说明：NX 在尺寸关联断开后会把它保留为 retained annotation，
//        IsRetained == true；本工具只选这些尺寸，不删除、不改动。
//=====================================================================
using System;
using System.Collections.Generic;
using NXOpen;
using NXOpen.Annotations;
using NXOpen.Drawings;

namespace NoteTool.Core
{
    public static class RetainedCoreEntry
    {
        /// <summary>
        /// 菜单入口：扫描当前图纸页，批量选中悬空尺寸。
        /// </summary>
        public static void Run(string baseDir)
        {
            try
            {
                Part work = NxHelper.WorkPart;
                if (work == null)
                {
                    ShowInfo("请先打开一张图纸。");
                    return;
                }

                List<Dimension> dims = FindRetainedDimensions(work, true);
                if (dims.Count == 0)
                {
                    ShowInfo("当前图纸页没有悬空尺寸（NX 保留的断链尺寸）。");
                    return;
                }

                int selected = SelectDimensions(dims);
                ShowInfo("已选中 " + selected + " 个悬空尺寸（当前图纸页）。\n" +
                    "可以直接删除，或重新标注/编辑关联。");
            }
            catch (Exception ex)
            {
                ShowInfo("扫描悬空尺寸失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 找当前图纸页上的 retained 尺寸；找不到图纸页时退回整个部件。
        /// </summary>
        public static List<Dimension> FindRetainedDimensions(Part work, bool currentSheetOnly)
        {
            List<Dimension> result = new List<Dimension>();
            if (work == null) return result;

            HashSet<Tag> sheetViewTags = currentSheetOnly ? GetCurrentSheetViewTags(work) : null;
            Dimension[] dimensions = null;
            try { dimensions = work.Dimensions.ToArray(); }
            catch { return result; }

            for (int i = 0; i < dimensions.Length; i++)
            {
                Dimension dim = dimensions[i];
                try
                {
                    if (!dim.IsRetained) continue;
                    if (sheetViewTags != null && sheetViewTags.Count > 0 &&
                        !BelongsToSheet(dim, sheetViewTags)) continue;
                    result.Add(dim);
                }
                catch
                {
                    // 个别异常对象跳过，不影响其余尺寸。
                }
            }
            return result;
        }

        /// <summary>
        /// 用 NX 全局选择列表批量选中，返回实际选中数量。
        /// </summary>
        public static int SelectDimensions(List<Dimension> dims)
        {
            if (dims == null || dims.Count == 0) return 0;
            Selection selection = UI.GetUI().SelectionManager;
            try { selection.ClearGlobalSelectionList(); } catch { }

            TaggedObject[] objects = new TaggedObject[dims.Count];
            for (int i = 0; i < dims.Count; i++) objects[i] = dims[i];
            selection.RequestSelections(objects);
            return selection.GetNumSelectedObjects();
        }

        private static HashSet<Tag> GetCurrentSheetViewTags(Part work)
        {
            HashSet<Tag> result = new HashSet<Tag>();
            try
            {
                DrawingSheet sheet = work.DrawingSheets.CurrentDrawingSheet;
                if (sheet == null) return result;
                DraftingView[] views = sheet.SheetDraftingViews.ToArray();
                for (int i = 0; i < views.Length; i++) result.Add(views[i].Tag);
            }
            catch
            {
            }
            return result;
        }

        private static bool BelongsToSheet(Dimension dim, HashSet<Tag> sheetViewTags)
        {
            DraftingView first = GetOwnerView(dim, true);
            DraftingView second = GetOwnerView(dim, false);
            if (first != null && sheetViewTags.Contains(first.Tag)) return true;
            if (second != null && sheetViewTags.Contains(second.Tag)) return true;
            // 没有归属视图的自由尺寸，无法判断图纸页，保守地保留。
            return first == null && second == null;
        }

        private static DraftingView GetOwnerView(Dimension dim, bool first)
        {
            try
            {
                Associativity a = first ? dim.GetFirstAssociativity() : dim.GetSecondAssociativity();
                return a == null ? null : a.ObjectView as DraftingView;
            }
            catch
            {
                return null;
            }
        }

        private static void ShowInfo(string message)
        {
            try
            {
                UI.GetUI().NXMessageBox.Show("HTNX工具箱 · 尺寸检查", NXMessageBox.DialogType.Information, message);
            }
            catch
            {
                try
                {
                    System.Windows.Forms.MessageBox.Show(message, "HTNX工具箱 · 尺寸检查",
                        System.Windows.Forms.MessageBoxButtons.OK,
                        System.Windows.Forms.MessageBoxIcon.Information);
                }
                catch
                {
                }
            }
        }
    }
}
