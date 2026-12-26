using System.Collections.Generic;
using Colossal;
using LandValueCustomize.Components;
using LandValueCustomize.Systems;

namespace LandValueCustomize.Localization
{
    public class LocaleEN : IDictionarySource
    {
        private readonly Setting m_Setting;

        public LocaleEN(Setting setting)
        {
            m_Setting = setting;
        }

        public IEnumerable<KeyValuePair<string, string>> ReadEntries(IList<IDictionaryEntryError> errors, Dictionary<string, int> indexCounts)
        {
            return new Dictionary<string, string>
            {
                // Single Unified Native District Policy
                { $"Policy.TITLE[{LandValuePolicySystem.kValuePolicyName}]", "Land Value Customize" },
                { $"Policy.DESCRIPTION[{LandValuePolicySystem.kValuePolicyName}]", "Adjust land value in this district. The effect fades beyond its borders. Select the district to see the range. In Options, choose Offset or Target Value and adjust the residential rent buffer." },

                // Mod Settings Tabs & Groups
                { m_Setting.GetSettingsLocaleID(), "Land Value Customize" },
                { m_Setting.GetOptionTabLocaleID(Setting.kGeneralTab), "General" },
                { m_Setting.GetOptionTabLocaleID(Setting.kAdvancedTab), "Advanced" },

                { m_Setting.GetOptionGroupLocaleID(Setting.kGeneralGroup), "General" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kMaintenanceGroup), "Save Maintenance & Uninstall Cleanup" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kGaussianGroup), "Falloff & Smoothing" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kCouplingGroup), "Attractiveness & Gradual Wellbeing Coupling" },
                { m_Setting.GetOptionGroupLocaleID(Setting.kBuildingGroup), "Spawnable Building Leveling & Rent Strategy" },

                // General
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.GlobalEnabled)), "Enable Mod" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.GlobalEnabled)), "Master switch. When disabled, modified land value cells and roads smoothly return to their vanilla baseline." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.ValueMode)), "Land Value Mode" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.ValueMode)), "Offset adds or subtracts the slider amount. Target Value gradually moves land value toward a target of zero or higher. The mode is saved per city." },
                { m_Setting.GetEnumValueLocaleID(LandValueMode.Offset), "Offset (±Δ)" },
                { m_Setting.GetEnumValueLocaleID(LandValueMode.Target), "Target Value" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.AffectRoadLandValue)), "Also Affect Road Land Value" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.AffectRoadLandValue)), "Independently apply Gaussian deltas to each road edge's own vanilla baseline with exact per-edge undo tracking." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.ShowRangeHighlight)), "Highlight Radiation Rings on Selection" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.ShowRangeHighlight)), "Draw rounded equal-distance accent rings (core, 1σ, 2σ, cutoff) around the selected district." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.DefaultLandValueDelta)), "Default Policy Land Value" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.DefaultLandValueDelta)), "Default slider value when enabling the Land Value Customize policy." },

                // Maintenance
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.CleanupAllPolicies)), "Clean Up All Mod Policies & State" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.CleanupAllPolicies)), "Back up first. Removes mod policies and legacy data and restores land values and verified rents. Resume simulation for a full rent cycle, check LandValueCustomize.log for unresolved items, then save to a new slot." },
                { m_Setting.GetOptionWarningLocaleID(nameof(Setting.CleanupAllPolicies)), "Remove all Land Value Customize policies from districts and restore land value baselines in this city? This cannot be undone." },

                // Advanced: Gaussian
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.BaseSigmaMeters)), "Base Falloff Distance (m)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.BaseSigmaMeters)), "Starting width of the falloff in meters. At one standard deviation, about 61% of the effect remains." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.SigmaPerLandValue)), "Land Value → Spread Scaling (m/LV)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.SigmaPerLandValue)), "Additional Gaussian σ (meters) per unit of central land value magnitude." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.MaxSigmaMeters)), "Maximum Falloff Distance (m)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.MaxSigmaMeters)), "Limits the width of the falloff in meters. The cutoff multiplier sets the outer boundary." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.TransitionRate)), "Transition Speed" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.TransitionRate)), "Per-tick convergence fraction (2%–100%) shared by land value and gradual wellbeing compensation." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.GaussianCutoffSigma)), "Gaussian Cutoff (×σ)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.GaussianCutoffSigma)), "Beyond this multiple of σ, the Gaussian weight is clamped to zero (at 3.0σ single-point weight is ~1.1%)." },

                // Advanced: Coupling
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.AutoBalanceEnabled)), "Enable Attractiveness & Wellbeing Coupling" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.AutoBalanceEnabled)), "Applies only where net land value gain is positive. Disabling turns off all attractiveness, extra livability, and wellbeing compensation." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.LandValueToAttractivenessRatio)), "Net Land Value Gain → Attractiveness" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.LandValueToAttractivenessRatio)), "Percentage of actual positive land value gain converted into residential attractiveness." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.LandValueToHappinessRatio)), "Net Land Value Gain → Gradual Wellbeing" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.LandValueToHappinessRatio)), "Percentage of actual positive land value gain converted into gradual citizen wellbeing compensation (overall Happiness also depends on Health)." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.ExtraLivabilityBonus)), "Extra Livability Baseline" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.ExtraLivabilityBonus)), "Additional attractiveness & wellbeing bonus applied only when Auto-Balance is enabled and net land value gain is positive." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.HappinessFloorBase)), "Gradual Wellbeing Floor Target" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.HappinessFloorBase)), "Gradual wellbeing floor target (0–90) inside net-positive zones (0 = disabled)." },

                // Advanced: Building Leveling Strategy
                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.LevelStrategy)), "Spawnable Building Leveling Strategy" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.LevelStrategy)), "Controls how spawnable buildings respond to net-positive custom land value." },
                { m_Setting.GetEnumValueLocaleID(BuildingLevelStrategy.CoupledLevelUp), "Coupled Level-Up (Recommended)" },
                { m_Setting.GetEnumValueLocaleID(BuildingLevelStrategy.RentBufferOnly), "Dynamic Rent Buffer Only" },
                { m_Setting.GetEnumValueLocaleID(BuildingLevelStrategy.LockAppearance), "Lock Appearance (Limit Upgrades)" },
                { m_Setting.GetEnumValueLocaleID(BuildingLevelStrategy.Vanilla), "Vanilla Simulation (No Intervention)" },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.RentBufferRatio)), "Excess Rent Buffer (Residential Only)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.RentBufferRatio)), "Subsidizes only the excess residential rent fraction caused by positive land value gain, applied once per vanilla rent recalculation." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.LevelUpBoostStrength)), "Level-Up Condition Boost Strength" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.LevelUpBoostStrength)), "Multiplier for gentle BuildingCondition boost under Coupled Level-Up mode (preserves existing condition progress)." },

                { m_Setting.GetOptionLabelLocaleID(nameof(Setting.LockLevelCap)), "Lock Appearance Level Cap (1–5)" },
                { m_Setting.GetOptionDescLocaleID(nameof(Setting.LockLevelCap)), "Under Lock Appearance mode, spawnable buildings at or above this level are prevented from leveling up (1 = lock all levels)." }
            };
        }

        public void Unload()
        {
        }
    }
}
