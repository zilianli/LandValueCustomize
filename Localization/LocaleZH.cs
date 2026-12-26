using System.Collections.Generic;
using Colossal;
using LandValueCustomize.Components;
using LandValueCustomize.Systems;

namespace LandValueCustomize.Localization
{
    public class LocaleZH : IDictionarySource
    {
        private readonly Setting m_Setting;

        public LocaleZH(Setting setting)
        {
            m_Setting = setting;
        }

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
        {
            return new Dictionary<string, string>
            {
                // Single Unified Native District Policy
                { $"Policy.TITLE[{LandValuePolicySystem.kValuePolicyName}]", "许家印" },
                { $"Policy.DESCRIPTION[{LandValuePolicySystem.kValuePolicyName}]", "拖动滑块调整区内地价，影响向区外逐渐减弱。选中行政区可查看影响范围。在模组选项中可切换增量偏移和目标地价，并设置住宅租金缓冲。" },

                // Mod Settings Tabs & Groups
                { m_Setting.GetSettingsLocaleID(), "许家印" },
                { m_Setting.GetOptionTabLocaleID(Setting.kGeneralTab), "常规设置" },
                { m_Setting.GetOptionTabLocaleID(Setting.kAdvancedTab), "高级参数" },

                { m_Setting.GetOptionGroupLocaleID(Setting.kGeneralGroup), "基础开关" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kMaintenanceGroup), "存档维护与卸载清理" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kGaussianGroup), "正态分布动态辐射与渐变" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kCouplingGroup), "吸引力与渐进福祉联动（按净涨幅触发）" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kBuildingGroup), "自长建筑升级与租金处理策略" },

                // General
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.GlobalEnabled)), "启用模组" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.GlobalEnabled)), "总开关：关闭后所有地价格网与路段将平滑还原至原版基线，并停止后续修改。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.ValueMode)), "地价数值模式" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.ValueMode)), "增量偏移会在原有地价上加减滑块数值。目标地价会让地价逐渐接近指定值，最低为零。每座城市单独保存所选模式。" },
                { m_Setting.GetEnumValueLocaleID(LandValueMode.Offset), "增量偏移 (±Δ)" },
                { m_Setting.GetEnumValueLocaleID(LandValueMode.Target), "目标地价" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.AffectRoadLandValue)), "同步作用于道路地价" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.AffectRoadLandValue)), "按每条路段自身的原版基线独立施加正态衰减，并随存档精确记录撤销值；关闭时仅调整地价格网，不直接干预路段租金。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.ShowRangeHighlight)), "选中行政区时显示着重色辐射环" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.ShowRangeHighlight)), "选中启用了本政策的行政区时，在地图上用圆角等距着重色环高亮标出核心边界及 1σ / 2σ / 截断边界（净涨价呈翠绿→琥珀金，净降价呈青蓝→深冰蓝）。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.DefaultLandValueDelta)), "政策默认地价值" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.DefaultLandValueDelta)), "首次在行政区勾选「许家印」政策时的默认滑块初值。" },

                // Maintenance
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.CleanupAllPolicies)), "一键清理本模组政策与残留状态" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.CleanupAllPolicies)), "请先备份。清理会还原地价及可核实的租金，移除本模组政策和旧数据。旧租约需恢复模拟，等原版完成一轮调租，再查看 LandValueCustomize.log，确认无待核对项后另存新档。" },
                { m_Setting.GetOptionWarningLocaleID(nameof(Setting.CleanupAllPolicies)), "确定要移除当前城市中所有行政区的「许家印」政策并还原地价基线吗？此操作无法撤销。" },

                // Advanced: Gaussian
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.BaseSigmaMeters)), "基础衰减距离（米）" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.BaseSigmaMeters)), "区外地价影响的基础衰减距离，单位为米。距离边界一个标准差时，约保留 61% 的影响。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.SigmaPerLandValue)), "地价 → 辐射扩散系数 (米/地价)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.SigmaPerLandValue)), "中心地价每变化 1 点，额外增加的正态标准差 σ（米）。数值越大，高地价区向外辐射越远。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.MaxSigmaMeters)), "衰减距离上限（米）" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.MaxSigmaMeters)), "限制衰减距离的最大值，单位为米。实际影响范围的外边界还取决于截断倍数。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.TransitionRate)), "渐变过渡速率" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.TransitionRate)), "每次模拟刻地价与福祉补偿平滑收敛的比例（2%–100%，数值越小变化越温和）。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.GaussianCutoffSigma)), "正态截断范围 (×σ)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.GaussianCutoffSigma)), "超出该倍数的 σ 距离后权重归零（默认 3.0σ，此时单点高斯权重衰减至约 1.1%）。" },

                // Advanced: Coupling
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.AutoBalanceEnabled)), "启用吸引力与渐进福祉联动补偿" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.AutoBalanceEnabled)), "仅在净地价涨幅为正的区域生效；关闭后将完全停用吸引力、额外宜居基数、福祉补偿与保底基准。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.LandValueToAttractivenessRatio)), "净地价涨幅 → 住宅吸引力系数" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.LandValueToAttractivenessRatio)), "按实际净地价正向增幅转化为住宅环境与道路吸引力加成的比例（默认 65%）。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.LandValueToHappinessRatio)), "净地价涨幅 → 渐进福祉补偿系数" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.LandValueToHappinessRatio)), "按实际净地价正向增幅渐进补偿居民主观福祉 (WellBeing) 的比例（注：原版综合幸福度还受健康度影响）。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.ExtraLivabilityBonus)), "额外宜居附加基数" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.ExtraLivabilityBonus)), "仅在启用自动联动且净地价涨幅为正时生效的附加吸引力/福祉微调值（默认 0）。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.HappinessFloorBase)), "高地价区福祉渐进保底目标" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.HappinessFloorBase)), "在净涨价辐射区内，居民主观福祉 (WellBeing) 低于该值时将按过渡速率渐进拉升（0 表示关闭）。" },

                // Advanced: Building Leveling Strategy
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.LevelStrategy)), "自长建筑升级策略" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.LevelStrategy)), "控制净涨价区域内自长建筑的升级与住宅租金表现：联动促升级 / 动态租金缓冲 / 风貌锁定 / 纯原版模拟。" },
                { m_Setting.GetEnumValueLocaleID(BuildingLevelStrategy.CoupledLevelUp), "联动促升级（推荐高端区）" },
                { m_Setting.GetEnumValueLocaleID(BuildingLevelStrategy.RentBufferOnly), "动态租金缓冲（贴近原版节奏）" },
                { m_Setting.GetEnumValueLocaleID(BuildingLevelStrategy.LockAppearance), "风貌锁定（限制升级）" },
                { m_Setting.GetEnumValueLocaleID(BuildingLevelStrategy.Vanilla), "纯原版自然模拟（不干预）" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.RentBufferRatio)), "超额租金缓冲比例（仅住宅）" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.RentBufferRatio)), "仅对受地价净涨幅影响的住宅租户，按该比例补贴由模组引起的超额租金部分（同一轮原版调租仅抵扣一次，不会重复打折）。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.LevelUpBoostStrength)), "建筑状况促升级强度" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.LevelUpBoostStrength)), "在「联动促升级」模式下，随净地价涨幅向自长建筑状况 (BuildingCondition) 渐进注入升级助力的倍率（保留原有进度，不清空负进度）。" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.LockLevelCap)), "风貌锁定最高等级 (1–5 级)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.LockLevelCap)), "在「风貌锁定」模式下，达到或高于该等级的自长建筑将被抑制继续升级（设为 1 即全等级锁定；已进入配送材料的升级仍可能完成）。" }
            };
        }

        public void Unload()
        {
        }
    }
}
