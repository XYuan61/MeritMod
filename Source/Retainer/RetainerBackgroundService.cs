using System;
using MeritMod.Core;
using TaleWorlds.CampaignSystem;
using TaleWorlds.Core;

namespace MeritMod.Retainer
{
    /// <summary>
    /// 【亲兵背景】侍从背景提前到亲兵阶段：编为亲兵时生成并存进 VeteranRecord，
    /// 晋升（侍从/领主/同伴）直接沿用档案文本与人格倾向；晋升侍从另有 1000 战功门槛（不影响侍从等级判定）。
    /// </summary>
    public static class RetainerBackgroundService
    {
        /// <summary>晋升侍从的战功门槛（只是门槛，不影响侍从等级判定）。</summary>
        public const int SquirePromotionMeritThreshold = 1000;

        /// <summary>拿到亲兵背景；档案里没有则生成一次并写入档案（旧档亲兵 / 首次查看时懒生成）。</summary>
        public static string Ensure(VeteranRecord record, CharacterObject sourceTroop = null)
        {
            if (record == null) return "";
            if (!string.IsNullOrEmpty(record.RetainerBackgroundText)) return record.RetainerBackgroundText;
            if (!record.IsRetainer) return "";
            try
            {
                CharacterObject troop = sourceTroop;
                if (troop == null) troop = RetainerService.GetCharacterObject(record.TroopId);
                string cultureId = troop != null ? SquireBackgroundGenerator.CultureIdOf(troop) : "";
                SquireBackgroundGenerator.BackgroundResult bg = SquireBackgroundGenerator.Generate(cultureId);
                if (bg == null) return "";
                string text = SquireBackgroundGenerator.BuildBackgroundParagraph(bg);
                if (!string.IsNullOrEmpty(text)) record.RetainerBackgroundText = text;
                if (bg.TraitLevels != null) record.RetainerBackgroundTraits = (int[])bg.TraitLevels.Clone();
                MeritDebug.Log("亲兵背景", string.Format("已生成亲兵背景：{0}（{1} 句）", record.DisplayName ?? record.TroopId, text != null ? text.Split('\n').Length : 0));
                return text ?? "";
            }
            catch (Exception ex) { MeritDebug.Log("亲兵背景", "生成异常: " + ex.Message); return ""; }
        }

        /// <summary>把档案里存的人格倾向写进原生特质（与背景文本一致）。</summary>
        public static void ApplyStoredTraits(Hero hero, VeteranRecord record)
        {
            if (hero == null || record == null || record.RetainerBackgroundTraits == null) return;
            try
            {
                int n = Math.Min(record.RetainerBackgroundTraits.Length, 5);
                for (int i = 0; i < n; i++)
                {
                    try { hero.SetTraitLevel(SquireBackgroundGenerator.ToTraitObject((BgTrait)i), record.RetainerBackgroundTraits[i]); }
                    catch (Exception ex) { MeritDebug.Log("亲兵背景", "写特质异常: " + ex.Message); }
                }
            }
            catch (Exception ex) { MeritDebug.Log("亲兵背景", "ApplyStoredTraits 异常: " + ex.Message); }
        }
    }
}
