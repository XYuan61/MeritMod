using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using TaleWorlds.CampaignSystem;
using TaleWorlds.CampaignSystem.Party;
using TaleWorlds.CampaignSystem.Inventory;
using TaleWorlds.CampaignSystem.ViewModelCollection.Inventory;
using TaleWorlds.Core;
using MeritMod.Core;

namespace MeritMod.Core
{
    /// <summary>
    /// 装备界面重置修复：在进入装备界面时备份所有Hero角色的初始装备，Reset后手动恢复
    /// 解决刚建立的侍从Reset时装备消失的问题
    /// </summary>
    public static class InventoryResetManager
    {
        // 记录每个CharacterObject的初始装备（进入装备界面时的状态）
        private static Dictionary<CharacterObject, Equipment[]> _initialEquipments = new Dictionary<CharacterObject, Equipment[]>();

        // 标记是否已经备份（防止重复备份）
        private static bool _backedUp = false;

        public static void BackupAllHeroEquipments()
        {
            try
            {
                _initialEquipments.Clear();

                var roster = MobileParty.MainParty.MemberRoster;
                MeritDebug.Log("装备界面", string.Format("开始备份，MemberRoster.Count={0}", roster.Count));

                for (int i = 0; i < roster.Count; i++)
                {
                    var element = roster.GetElementCopyAtIndex(i);
                    var character = element.Character;
                    if (character == null) continue;

                    bool isHero = character.IsHero;
                    var hero = character.HeroObject;

                    // 记录HashCode用于对比
                    if (SquireManager.IsSquire(character))
                    {
                        MeritDebug.Log("装备界面", string.Format(
                            "  侍从[{0}]: Char.Hash={1}, IsHero={2}, HeroObject.Hash={3}, HeroObject!=null={4}, FirstBattleEquipment.Hash={5}",
                            character.StringId, character.GetHashCode(), isHero,
                            hero != null ? hero.GetHashCode() : -1,
                            hero != null,
                            character.FirstBattleEquipment != null ? character.FirstBattleEquipment.GetHashCode() : -1));
                    }

                    if (!isHero || hero == null) continue;

                    // 备份三套装备
                    var equipments = new Equipment[]
                    {
                        CloneEquipment(hero.BattleEquipment),
                        CloneEquipment(hero.CivilianEquipment),
                        CloneEquipment(hero.StealthEquipment)
                    };

                    _initialEquipments[character] = equipments;
                }

                _backedUp = true;
                MeritDebug.Log("装备界面", string.Format("进入界面时备份{0}个Hero角色的初始装备", _initialEquipments.Count));
            }
            catch (Exception ex)
            {
                MeritDebug.Log("装备界面", string.Format("备份初始装备异常: {0}", ex.Message));
            }
        }

        public static void RestoreAllHeroEquipments()
        {
            try
            {
                if (!_backedUp || _initialEquipments.Count == 0) return;

                int restoredCount = 0;
                foreach (var kvp in _initialEquipments)
                {
                    var character = kvp.Key;
                    var equipments = kvp.Value;

                    if (character == null || !character.IsHero) continue;

                    var hero = character.HeroObject;
                    if (hero == null) continue;

                    // 记录HashCode用于对比
                    if (SquireManager.IsSquire(character))
                    {
                        MeritDebug.Log("装备界面", string.Format(
                            "  恢复侍从[{0}]: Char.Hash={1}, Hero.Hash={2}, BattleEquipment.Hash={3}",
                            character.StringId, character.GetHashCode(), hero.GetHashCode(),
                            hero.BattleEquipment != null ? hero.BattleEquipment.GetHashCode() : -1));
                    }

                    // 恢复三套装备
                    if (equipments[0] != null && hero.BattleEquipment != null)
                    {
                        hero.BattleEquipment.FillFrom(equipments[0]);
                    }
                    if (equipments[1] != null && hero.CivilianEquipment != null)
                    {
                        hero.CivilianEquipment.FillFrom(equipments[1]);
                    }
                    if (equipments[2] != null && hero.StealthEquipment != null)
                    {
                        hero.StealthEquipment.FillFrom(equipments[2]);
                    }

                    restoredCount++;
                }

                if (restoredCount > 0)
                {
                    MeritDebug.Log("装备界面", string.Format("Reset后手动恢复{0}个Hero角色的初始装备", restoredCount));
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("装备界面", string.Format("恢复初始装备异常: {0}", ex.Message));
            }
        }

        public static void ClearBackup()
        {
            _initialEquipments.Clear();
            _backedUp = false;
        }

        private static Equipment CloneEquipment(Equipment source)
        {
            if (source == null) return null;
            try
            {
                var clone = new Equipment();
                clone.FillFrom(source);
                return clone;
            }
            catch
            {
                return source;
            }
        }
    }

    /// <summary>
    /// Patch InventoryLogic.SetCurrentStateAsInitial，在原版备份初始状态后也备份我们的装备
    /// </summary>
    [HarmonyPatch(typeof(InventoryLogic), "SetCurrentStateAsInitial")]
    public static class InventorySetCurrentStatePatch
    {
        static void Postfix()
        {
            // 原版备份初始状态后，我们也备份所有Hero角色的初始装备
            InventoryResetManager.BackupAllHeroEquipments();
        }
    }

    /// <summary>
    /// Patch InventoryLogic.Reset，在原生重置前后检查装备状态
    /// </summary>
    [HarmonyPatch(typeof(InventoryLogic), "Reset")]
    public static class InventoryResetPatch
    {
        static void Prefix(InventoryLogic __instance)
        {
            // Reset前检查原版_partyInitialEquipment
            try
            {
                var partyInitialEquipmentField = typeof(InventoryLogic).GetField("_partyInitialEquipment",
                    BindingFlags.NonPublic | BindingFlags.Instance);
                MeritDebug.Log("装备界面", string.Format("反射检查: _partyInitialEquipment字段={0}", partyInitialEquipmentField != null ? "找到" : "未找到"));

                if (partyInitialEquipmentField != null)
                {
                    var partyEquipment = partyInitialEquipmentField.GetValue(__instance);
                    MeritDebug.Log("装备界面", string.Format("反射检查: partyEquipment={0}", partyEquipment != null ? "非空" : "null"));

                    if (partyEquipment != null)
                    {
                        // CharacterEquipments是属性，用GetProperty获取
                        var characterEquipmentsProp = partyEquipment.GetType().GetProperty("CharacterEquipments",
                            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                        MeritDebug.Log("装备界面", string.Format("反射检查: CharacterEquipments属性={0}", characterEquipmentsProp != null ? "找到" : "未找到"));

                        if (characterEquipmentsProp != null)
                        {
                            var dict = characterEquipmentsProp.GetValue(partyEquipment) as System.Collections.IDictionary;
                            MeritDebug.Log("装备界面", string.Format("反射检查: dict={0}", dict != null ? "非空" : "null"));

                            if (dict != null)
                            {
                                MeritDebug.Log("装备界面", string.Format("原版_partyInitialEquipment包含{0}个角色", dict.Count));
                                foreach (var key in dict.Keys)
                                {
                                    var charObj = key as CharacterObject;
                                    if (SquireManager.IsSquire(charObj))
                                    {
                                        var equipments = dict[key] as Equipment[];
                                        int battleItemCount = 0;
                                        if (equipments != null && equipments.Length > 0 && equipments[0] != null)
                                        {
                                            for (int j = 0; j < 12; j++)
                                            {
                                                if (equipments[0][j].Item != null) battleItemCount++;
                                            }
                                        }

                                        // 记录字典中character的HashCode和FirstBattleEquipment的HashCode和装备类型
                                        var firstBattleEq = charObj.FirstBattleEquipment;
                                        // 跨版本兼容：1.3 无 Equipment.ItemEquipmentType 属性，改用两版本都有的 IsCivilian/IsBattle/IsStealth
                                        string eqType;
                                        if (firstBattleEq == null) eqType = "null";
                                        else if (firstBattleEq.IsCivilian) eqType = "Civilian";
                                        else if (firstBattleEq.IsStealth) eqType = "Stealth";
                                        else eqType = "Battle";
                                        MeritDebug.Log("装备界面", string.Format(
                                            "  原版备份: {0}, Char.Hash={1}, IsHero={2}, HeroObject.Hash={3}, FirstBattleEq.Hash={4}, EqType={5}, 战斗装备物品数={6}",
                                            charObj.StringId, charObj.GetHashCode(), charObj.IsHero,
                                            charObj.HeroObject != null ? charObj.HeroObject.GetHashCode() : -1,
                                            firstBattleEq != null ? firstBattleEq.GetHashCode() : -1,
                                            eqType,
                                            battleItemCount));
                                    }
                                }
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("装备界面", string.Format("检查原版_partyInitialEquipment异常: {0}", ex.Message));
            }

            // Reset前检查侍从装备
            try
            {
                var roster = MobileParty.MainParty.MemberRoster;
                for (int i = 0; i < roster.Count; i++)
                {
                    var character = roster.GetElementCopyAtIndex(i).Character;
                    if (!SquireManager.IsSquire(character)) continue;

                    var hero = character.HeroObject;
                    if (hero == null) continue;

                    var battleEq = hero.BattleEquipment;
                    int itemCount = 0;
                    for (int j = 0; j < 12; j++)
                    {
                        if (battleEq[j].Item != null) itemCount++;
                    }

                    MeritDebug.Log("装备界面", string.Format(
                        "  [Reset前] {0}: BattleEquipment物品数={1}, Hash={2}",
                        character.StringId, itemCount, battleEq != null ? battleEq.GetHashCode() : -1));
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("装备界面", string.Format("Reset前检查异常: {0}", ex.Message));
            }
        }

        static void Postfix()
        {
            // Reset后检查侍从装备
            try
            {
                var roster = MobileParty.MainParty.MemberRoster;
                for (int i = 0; i < roster.Count; i++)
                {
                    var character = roster.GetElementCopyAtIndex(i).Character;
                    if (!SquireManager.IsSquire(character)) continue;

                    var hero = character.HeroObject;
                    if (hero == null) continue;

                    var battleEq = hero.BattleEquipment;
                    int itemCount = 0;
                    for (int j = 0; j < 12; j++)
                    {
                        if (battleEq[j].Item != null) itemCount++;
                    }

                    MeritDebug.Log("装备界面", string.Format(
                        "  [Reset后-原版] {0}: BattleEquipment物品数={1}, Hash={2}",
                        character.StringId, itemCount, battleEq != null ? battleEq.GetHashCode() : -1));
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("装备界面", string.Format("Reset后检查异常: {0}", ex.Message));
            }

            // 手动恢复已禁用，纯粹测试原版Reset是否生效
            // InventoryResetManager.RestoreAllHeroEquipments();

            // 恢复后再次检查
            try
            {
                var roster = MobileParty.MainParty.MemberRoster;
                for (int i = 0; i < roster.Count; i++)
                {
                    var character = roster.GetElementCopyAtIndex(i).Character;
                    if (!SquireManager.IsSquire(character)) continue;

                    var hero = character.HeroObject;
                    if (hero == null) continue;

                    var battleEq = hero.BattleEquipment;
                    int itemCount = 0;
                    for (int j = 0; j < 12; j++)
                    {
                        if (battleEq[j].Item != null) itemCount++;
                    }

                    // 静默手动恢复后的日志，测试原版Reset是否生效
                    // MeritDebug.Log("装备界面", string.Format(
                    //     "  [Reset后-我们恢复] {0}: BattleEquipment物品数={1}, Hash={2}",
                    //     character.StringId, itemCount, battleEq != null ? battleEq.GetHashCode() : -1));
                }
            }
            catch (Exception ex)
            {
                MeritDebug.Log("装备界面", string.Format("恢复后检查异常: {0}", ex.Message));
            }
        }
    }

    /// <summary>
    /// Patch SPInventoryVM.OnFinalize，在关闭装备界面时清除备份
    /// </summary>
    [HarmonyPatch(typeof(SPInventoryVM), "OnFinalize")]
    public static class InventoryVMFinalizePatch
    {
        static void Postfix()
        {
            InventoryResetManager.ClearBackup();
        }
    }
}
