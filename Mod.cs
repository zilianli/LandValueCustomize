using System.IO;
using Colossal.UI;
using Colossal.IO.AssetDatabase;
using Colossal.Logging;
using Game;
using Game.Modding;
using Game.SceneFlow;
using Game.Simulation;
using LandValueCustomize.Localization;
using LandValueCustomize.Systems;

namespace LandValueCustomize
{
    public class Mod : IMod
    {
        public static readonly ILog Log = LogManager.GetLogger(nameof(LandValueCustomize)).SetShowsErrorsInUI(false);
        public static Setting Settings { get; private set; }

        private const string IconHost = "landvaluecustomize";
        private const string IconName = "LandValuePolicy.svg";
        private const string DefaultIcon = "Media/Game/Icons/LandValue.svg";
        internal static string PolicyIcon { get; private set; } = DefaultIcon;

        private void RegisterPolicyIcon()
        {
            // The publisher can install the assembly in a versioned mod directory.
            try
            {
                string file = GameManager.instance.modManager.TryGetExecutableAsset(this, out var asset)
                    ? asset.path : typeof(Mod).Assembly.Location;
                string directory = Path.GetDirectoryName(file);
                if (!string.IsNullOrEmpty(directory))
                {
                    string icons = Path.Combine(directory, "Icons");
                    if (File.Exists(Path.Combine(icons, IconName)) && UIManager.defaultUISystem != null)
                    {
                        UIManager.defaultUISystem.AddHostLocation(IconHost, icons, false, 0);
                        PolicyIcon = $"coui://{IconHost}/{IconName}";
                        Log.Info($"Registered policy icon {PolicyIcon}");
                        return;
                    }
                }
                Log.Warn("Policy icon unavailable. Using the built-in land value icon.");
            }
            catch (System.Exception ex)
            {
                Log.Warn($"Using the built-in land value icon. {ex.Message}");
            }
        }

        public void OnLoad(UpdateSystem updateSystem)
        {
            Log.Info($"Loading Land Value Customize {typeof(Mod).Assembly.GetName().Version}...");

            RegisterPolicyIcon();
            Settings = new Setting(this);
            Settings.RegisterInOptionsUI();

            GameManager.instance.localizationManager.AddSource("en-US", new LocaleEN(Settings));
            GameManager.instance.localizationManager.AddSource("zh-HANS", new LocaleZH(Settings));

            AssetDatabase.global.LoadSettings(nameof(LandValueCustomize), Settings, new Setting(this));

            // Register native District Policy prefabs (like Roadside Parking Fee)
            updateSystem.UpdateAt<LandValuePolicySystem>(SystemUpdatePhase.PrefabUpdate);

            // Register simulation systems around vanilla LandValue, Attractiveness, Happiness, RentAdjust & BuildingUpkeep
            updateSystem.UpdateBefore<LandValuePreSystem, LandValueSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<LandValueCustomizeSystem, LandValueSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<AttractivenessCustomizeSystem, TerrainAttractivenessSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<HappinessCustomizeSystem, CitizenHappinessSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateAfter<RentBufferCustomizeSystem, RentAdjustSystem>(SystemUpdatePhase.GameSimulation);
            updateSystem.UpdateBefore<BuildingEvolutionCustomizeSystem, BuildingUpkeepSystem>(SystemUpdatePhase.GameSimulation);

            // Register 3D in-world colored Gaussian radiation ring overlay when a District is selected
            updateSystem.UpdateAt<LandValueOverlaySystem>(SystemUpdatePhase.Rendering);

            Log.Info("Land Value Customize loaded successfully.");
        }

        public void OnDispose()
        {
            Log.Info("Disposing Land Value Customize mod...");
            if (PolicyIcon != DefaultIcon)
            {
                PolicyIcon = DefaultIcon;
                UIManager.defaultUISystem?.RemoveHostLocation(IconHost);
            }
            if (Settings != null)
            {
                Settings.UnregisterInOptionsUI();
                Settings = null;
            }
        }
    }
}
