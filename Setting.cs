using Colossal.IO.AssetDatabase;
using Game.Modding;
using Game.Settings;
using Game.UI;
using LandValueCustomize.Components;
using LandValueCustomize.Systems;
using Unity.Entities;

namespace LandValueCustomize
{
    [FileLocation(nameof(LandValueCustomize))]
    [SettingsUITabOrder(kGeneralTab, kAdvancedTab)]
    [SettingsUIGroupOrder(kGeneralGroup, kMaintenanceGroup, kGaussianGroup, kCouplingGroup, kBuildingGroup)]
    [SettingsUIShowGroupName(kGeneralGroup, kMaintenanceGroup, kGaussianGroup, kCouplingGroup, kBuildingGroup)]
    public class Setting : ModSetting
    {
        public const string kGeneralTab = "General";
        public const string kAdvancedTab = "Advanced";

        public const string kGeneralGroup = "General";
        public const string kMaintenanceGroup = "Maintenance";
        public const string kGaussianGroup = "Gaussian";
        public const string kCouplingGroup = "Coupling";
        public const string kBuildingGroup = "Building";

        public Setting(IMod mod) : base(mod)
        {
            SetDefaults();
        }

        // === General Tab ===

        [SettingsUISection(kGeneralTab, kGeneralGroup)]
        public bool GlobalEnabled { get; set; }

        [SettingsUISection(kGeneralTab, kGeneralGroup)]
        public LandValueMode ValueMode { get; set; }

        [SettingsUISection(kGeneralTab, kGeneralGroup)]
        public bool AffectRoadLandValue { get; set; }

        [SettingsUISection(kGeneralTab, kGeneralGroup)]
        public bool ShowRangeHighlight { get; set; }

        [SettingsUISection(kGeneralTab, kGeneralGroup)]
        [SettingsUISlider(min = -200f, max = 500f, step = 10f, scalarMultiplier = 1, unit = Unit.kInteger)]
        public float DefaultLandValueDelta { get; set; }

        [SettingsUISection(kGeneralTab, kMaintenanceGroup)]
        [SettingsUIButton]
        [SettingsUIConfirmation]
        public bool CleanupAllPolicies
        {
            set
            {
                var world = World.DefaultGameObjectInjectionWorld;
                if (world == null) return;
                var policySys = world.GetExistingSystemManaged<LandValuePolicySystem>();
                policySys?.RequestCleanupAll();
            }
        }

        // === Advanced Tab: 1. Dynamic Gaussian Radiation ===

        [SettingsUISection(kAdvancedTab, kGaussianGroup)]
        [SettingsUISlider(min = 20f, max = 300f, step = 10f, scalarMultiplier = 1, unit = Unit.kFloatSingleFraction)]
        public float BaseSigmaMeters { get; set; }

        [SettingsUISection(kAdvancedTab, kGaussianGroup)]
        [SettingsUISlider(min = 0.0f, max = 1.0f, step = 0.05f, scalarMultiplier = 1, unit = Unit.kFloatTwoFractions)]
        public float SigmaPerLandValue { get; set; }

        [SettingsUISection(kAdvancedTab, kGaussianGroup)]
        [SettingsUISlider(min = 100f, max = 800f, step = 20f, scalarMultiplier = 1, unit = Unit.kFloatSingleFraction)]
        public float MaxSigmaMeters { get; set; }

        [SettingsUISection(kAdvancedTab, kGaussianGroup)]
        [SettingsUISlider(min = 0.02f, max = 1.0f, step = 0.02f, scalarMultiplier = 100, unit = Unit.kPercentage)]
        public float TransitionRate { get; set; }

        [SettingsUISection(kAdvancedTab, kGaussianGroup)]
        [SettingsUISlider(min = 1.5f, max = 4.0f, step = 0.5f, scalarMultiplier = 1, unit = Unit.kFloatSingleFraction)]
        public float GaussianCutoffSigma { get; set; }

        // === Advanced Tab: 2. Attractiveness & Wellbeing Auto-Coupling ===

        [SettingsUISection(kAdvancedTab, kCouplingGroup)]
        public bool AutoBalanceEnabled { get; set; }

        [SettingsUISection(kAdvancedTab, kCouplingGroup)]
        [SettingsUISlider(min = 0.0f, max = 1.5f, step = 0.05f, scalarMultiplier = 100, unit = Unit.kPercentage)]
        public float LandValueToAttractivenessRatio { get; set; }

        [SettingsUISection(kAdvancedTab, kCouplingGroup)]
        [SettingsUISlider(min = 0.0f, max = 0.5f, step = 0.01f, scalarMultiplier = 100, unit = Unit.kPercentage)]
        public float LandValueToHappinessRatio { get; set; }

        [SettingsUISection(kAdvancedTab, kCouplingGroup)]
        [SettingsUISlider(min = -50f, max = 150f, step = 5f, scalarMultiplier = 1, unit = Unit.kInteger)]
        public float ExtraLivabilityBonus { get; set; }

        [SettingsUISection(kAdvancedTab, kCouplingGroup)]
        [SettingsUISlider(min = 0, max = 90, step = 5, scalarMultiplier = 1, unit = Unit.kInteger)]
        public int HappinessFloorBase { get; set; }

        // === Advanced Tab: 3. Spawnable Building Leveling & Rent Strategy ===

        [SettingsUISection(kAdvancedTab, kBuildingGroup)]
        public BuildingLevelStrategy LevelStrategy { get; set; }

        [SettingsUISection(kAdvancedTab, kBuildingGroup)]
        [SettingsUISlider(min = 0.0f, max = 0.85f, step = 0.05f, scalarMultiplier = 100, unit = Unit.kPercentage)]
        public float RentBufferRatio { get; set; }

        [SettingsUISection(kAdvancedTab, kBuildingGroup)]
        [SettingsUISlider(min = 0.1f, max = 3.0f, step = 0.1f, scalarMultiplier = 100, unit = Unit.kPercentage)]
        public float LevelUpBoostStrength { get; set; }

        [SettingsUISection(kAdvancedTab, kBuildingGroup)]
        [SettingsUISlider(min = 1, max = 5, step = 1, scalarMultiplier = 1, unit = Unit.kInteger)]
        public int LockLevelCap { get; set; }

        public override void SetDefaults()
        {
            GlobalEnabled = true;
            ValueMode = LandValueMode.Offset;
            AffectRoadLandValue = true;
            ShowRangeHighlight = true;
            DefaultLandValueDelta = 80f;

            BaseSigmaMeters = 60f;
            SigmaPerLandValue = 0.35f;
            MaxSigmaMeters = 500f;
            TransitionRate = 0.15f;
            GaussianCutoffSigma = 3.0f;

            AutoBalanceEnabled = true;
            LandValueToAttractivenessRatio = 0.65f;
            LandValueToHappinessRatio = 0.15f;
            ExtraLivabilityBonus = 0f;
            HappinessFloorBase = 60;

            LevelStrategy = BuildingLevelStrategy.CoupledLevelUp;
            RentBufferRatio = 0.40f;
            LevelUpBoostStrength = 1.0f;
            LockLevelCap = 1;
        }
    }
}
