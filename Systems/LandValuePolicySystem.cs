using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Areas;
using Game.Common;
using Game.Policies;
using Game.Prefabs;
using Game.Tools;
using LandValueCustomize.Components;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace LandValueCustomize.Systems
{
    /// <summary>
    /// Registers the single native CS2 District PolicySliderPrefab,
    /// migrates legacy v1/v2 LandValueDistrictData components on load, keeps PolicySliderData default
    /// in sync with settings, and provides a one-click cleanup routine for safe uninstallation.
    /// </summary>
    public partial class LandValuePolicySystem : GameSystemBase
    {
        public const string kValuePolicyName = "LandValueCustomize_ValuePolicy";
        public const string kLegacyRangePolicyName = "LandValueCustomize_RangePolicy";

        private PrefabSystem m_PrefabSystem;
        private EntityQuery m_LegacyDistrictQuery;
        private EntityQuery m_AllLegacyDataQuery;
        private EntityQuery m_AllDistrictPoliciesQuery;

        private bool m_Registered;
        private bool m_CleanupRequested;
        private float m_LastSyncedDefault;

        public Entity ValuePolicyPrefabEntity { get; private set; }

        protected override void OnCreate()
        {
            base.OnCreate();
            m_PrefabSystem = World.GetOrCreateSystemManaged<PrefabSystem>();

            m_AllLegacyDataQuery = GetEntityQuery(ComponentType.ReadWrite<LandValueDistrictData>());
            m_LegacyDistrictQuery = GetEntityQuery(
                ComponentType.ReadOnly<District>(),
                ComponentType.ReadWrite<LandValueDistrictData>(),
                ComponentType.ReadWrite<Policy>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());

            m_AllDistrictPoliciesQuery = GetEntityQuery(
                ComponentType.ReadOnly<District>(),
                ComponentType.ReadWrite<Policy>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());

            RegisterPolicy();
        }

        public void RequestCleanupAll()
        {
            m_CleanupRequested = true;
        }

        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            m_CleanupRequested = false; // Never carry a queued cleanup into another city.
            if (!m_Registered)
            {
                RegisterPolicy();
            }
            MigrateLegacyDistrictData();
        }

        protected override void OnUpdate()
        {
            if (!m_Registered)
            {
                RegisterPolicy();
            }

            SyncSliderDefaultIfChanged();

            if (m_CleanupRequested)
            {
                m_CleanupRequested = false;
                ExecuteCleanupAll();
            }
        }

        private void RegisterPolicy()
        {
            if (m_PrefabSystem == null || m_Registered)
            {
                return;
            }

            float defaultVal = Mod.Settings != null ? Mod.Settings.DefaultLandValueDelta : 80f;

            var valuePrefab = ScriptableObject.CreateInstance<PolicySliderPrefab>();
            valuePrefab.name = kValuePolicyName;
            valuePrefab.m_Visibility = PolicyVisibility.Default;
            valuePrefab.m_Category = PolicyCategory.CityPlanning;
            valuePrefab.m_SliderRange = new Bounds1(-500f, 1500f);
            valuePrefab.m_SliderDefault = defaultVal;
            valuePrefab.m_SliderStep = 10f;
            valuePrefab.m_Unit = PolicySliderUnit.money;

            var districtMod = valuePrefab.AddComponent<DistrictModifiers>();
            districtMod.m_Modifiers = new DistrictModifierInfo[0];

            var uiObj = valuePrefab.AddComponent<UIObject>();
            uiObj.m_Icon = Mod.PolicyIcon;
            uiObj.m_Priority = 900;

            if (m_PrefabSystem.AddPrefab(valuePrefab))
            {
                ValuePolicyPrefabEntity = m_PrefabSystem.GetEntity(valuePrefab);
                m_Registered = ValuePolicyPrefabEntity != Entity.Null;
                m_LastSyncedDefault = defaultVal;
                if (m_Registered)
                {
                    Mod.Log.Info($"Registered native District Policy: {kValuePolicyName} ({ValuePolicyPrefabEntity})");
                }
            }
        }

        private void SyncSliderDefaultIfChanged()
        {
            if (!m_Registered || ValuePolicyPrefabEntity == Entity.Null || Mod.Settings == null)
            {
                return;
            }

            float desired = Mod.Settings.DefaultLandValueDelta;
            if (math.abs(desired - m_LastSyncedDefault) < 0.01f)
            {
                return;
            }

            if (EntityManager.HasComponent<PolicySliderData>(ValuePolicyPrefabEntity))
            {
                var sliderData = EntityManager.GetComponentData<PolicySliderData>(ValuePolicyPrefabEntity);
                sliderData.m_Default = math.clamp(desired, sliderData.m_Range.min, sliderData.m_Range.max);
                EntityManager.SetComponentData(ValuePolicyPrefabEntity, sliderData);
            }
            m_LastSyncedDefault = desired;
        }

        private void MigrateLegacyDistrictData()
        {
            if (!m_Registered || ValuePolicyPrefabEntity == Entity.Null || m_LegacyDistrictQuery.IsEmptyIgnoreFilter)
            {
                return;
            }

            var entities = m_LegacyDistrictQuery.ToEntityArray(Allocator.Temp);
            int migrated = 0;

            for (int i = 0; i < entities.Length; i++)
            {
                Entity district = entities[i];
                var legacy = EntityManager.GetComponentData<LandValueDistrictData>(district);
                if (legacy.m_Enabled)
                {
                    var policies = EntityManager.GetBuffer<Policy>(district);
                    bool found = false;
                    for (int p = 0; p < policies.Length; p++)
                    {
                        if (policies[p].m_Policy == ValuePolicyPrefabEntity)
                        {
                            found = true;
                            break;
                        }
                    }

                    if (!found)
                    {
                        policies.Add(new Policy(ValuePolicyPrefabEntity, PolicyFlags.Active, math.clamp(legacy.m_LandValue, -500f, 1500f)));
                        migrated++;
                    }
                    // The single-slider design cannot express the two independent legacy values.
                    // Retain them as inactive metadata until explicit cleanup. Do not re-add a deleted policy.
                    legacy.m_Enabled = false;
                    EntityManager.SetComponentData(district, legacy);
                }
            }

            entities.Dispose();
            if (migrated > 0)
            {
                Mod.Log.Info($"Migrated land value for {migrated} district(s). Legacy sigma and livability retained as inactive data until cleanup.");
            }
        }

        private bool IsModPolicy(Entity policy, Entity legacyRangePrefab, out bool unresolved)
        {
            unresolved = false;
            if (policy != Entity.Null && (policy == ValuePolicyPrefabEntity || policy == legacyRangePrefab))
                return true;
            if (policy == Entity.Null || !EntityManager.HasComponent<PrefabData>(policy))
            {
                unresolved = true;
                return false;
            }

            var data = EntityManager.GetComponentData<PrefabData>(policy);
            if (data.m_Index >= 0) return false;
            // Negative indices refer to the live obsolete-prefab table, not the save's loaded indices.
            try
            {
                PrefabID id = m_PrefabSystem.GetObsoleteID(data);
                if (id.Equals(new PrefabID(nameof(PolicySliderPrefab), kLegacyRangePolicyName)) ||
                    id.Equals(new PrefabID(nameof(PolicySliderPrefab), kValuePolicyName)))
                    return true;
                unresolved = true;
            }
            catch (System.ArgumentOutOfRangeException)
            {
                unresolved = true;
            }
            return false;
        }

        private void ExecuteCleanupAll()
        {
            Mod.Log.Info("Executing one-click cleanup of all Land Value Customize policies and state...");

            // 1. Remove all active & inactive Policy entries referencing current Value or legacy Range prefabs
            Entity legacyRangePrefab = Entity.Null;
            if (m_PrefabSystem != null && m_PrefabSystem.TryGetPrefab(new PrefabID(nameof(PolicySliderPrefab), kLegacyRangePolicyName), out PrefabBase legacyBase))
            {
                legacyRangePrefab = m_PrefabSystem.GetEntity(legacyBase);
            }

            int removedPolicies = 0;
            if (!m_AllDistrictPoliciesQuery.IsEmptyIgnoreFilter)
            {
                var districts = m_AllDistrictPoliciesQuery.ToEntityArray(Allocator.Temp);
                for (int i = 0; i < districts.Length; i++)
                {
                    var buffer = EntityManager.GetBuffer<Policy>(districts[i]);
                    for (int p = buffer.Length - 1; p >= 0; p--)
                    {
                        Entity pol = buffer[p].m_Policy;
                        if (IsModPolicy(pol, legacyRangePrefab, out _))
                        {
                            buffer.RemoveAt(p);
                            removedPolicies++;
                        }
                    }
                }
                districts.Dispose();
            }

            // 2. Remove any lingering legacy components
            if (!m_AllLegacyDataQuery.IsEmptyIgnoreFilter)
            {
                EntityManager.RemoveComponent<LandValueDistrictData>(m_AllLegacyDataQuery);
            }

            // 3. Immediately restore all cell and road land value deltas & clear state entities FIRST
            var lvSys = World.GetExistingSystemManaged<LandValueCustomizeSystem>();
            lvSys?.RestoreAllImmediately();

            // 4. Restore verified v3 buffered residential rents (and remove ALL orphan/legacy RentBufferState components)
            int restoredRents = 0;
            int removedRentStates = 0;
            int skippedChangedOrForeign = 0;
            int skippedUnverifiedLegacy = 0;
            var rentSys = World.GetExistingSystemManaged<RentBufferCustomizeSystem>();
            if (rentSys != null)
            {
                rentSys.CleanupAllRentBufferStates(out restoredRents, out removedRentStates, out skippedChangedOrForeign, out skippedUnverifiedLegacy);
            }

            // 5. Clear Happiness fractional carry cache
            var happySys = World.GetExistingSystemManaged<HappinessCustomizeSystem>();
            happySys?.ClearFractionalCarry();

            // 6. Post-cleanup residual verification (including re-scanning district policies)
            int remainingPolicies = 0;
            int unresolvedPolicies = 0;
            if (!m_AllDistrictPoliciesQuery.IsEmptyIgnoreFilter)
            {
                var districts = m_AllDistrictPoliciesQuery.ToEntityArray(Allocator.Temp);
                for (int i = 0; i < districts.Length; i++)
                {
                    var buffer = EntityManager.GetBuffer<Policy>(districts[i]);
                    for (int p = 0; p < buffer.Length; p++)
                    {
                        Entity pol = buffer[p].m_Policy;
                        if (IsModPolicy(pol, legacyRangePrefab, out bool unresolved)) remainingPolicies++;
                        if (unresolved) unresolvedPolicies++;
                    }
                }
                districts.Dispose();
            }

            int remainingRoadStates = lvSys != null ? lvSys.RemainingRoadStateCount : 0;
            int remainingStateEntities = lvSys != null ? lvSys.RemainingStateEntityCount : 0;
            int remainingRentStates = rentSys != null ? rentSys.RemainingRentBufferStateCount : 0;
            int remainingLegacy = m_AllLegacyDataQuery.CalculateEntityCount();
            int pending = rentSys?.PendingLegacyCount ?? 0;
            bool incomplete = unresolvedPolicies + remainingPolicies + remainingRoadStates +
                              remainingStateEntities + remainingRentStates + remainingLegacy + pending != 0 ||
                              rentSys == null || lvSys == null;

            string result =
                $"Cleanup pass. Removed {removedPolicies} policy reference(s), removed {removedRentStates} rent state(s) " +
                $"(restored {restoredRents}, skippedChangedOrForeign {skippedChangedOrForeign}, skippedUnverifiedLegacy {skippedUnverifiedLegacy}). " +
                $"Residuals: policies={remainingPolicies}, unresolvedPolicies={unresolvedPolicies}, roadStates={remainingRoadStates}, " +
                $"rentStates={remainingRentStates}, stateEntities={remainingStateEntities}, legacyDistricts={remainingLegacy}, pendingLegacy={pending}.";
            if (incomplete) Mod.Log.Warn(result + " Check unresolved references and allow a full rent cycle before saving a copy.");
            else Mod.Log.Info(result);
        }

        /// <summary>
        /// Reads the active Land Value policy adjustment and computes the coupled Gaussian sigma.
        /// </summary>
        public bool TryGetDistrictPolicyValues(
            DynamicBuffer<Policy> policies,
            out float landValue,
            out float sigmaMeters)
        {
            landValue = 0f;
            sigmaMeters = 0f;

            if (ValuePolicyPrefabEntity == Entity.Null)
            {
                return false;
            }

            for (int i = 0; i < policies.Length; i++)
            {
                Policy p = policies[i];
                if ((p.m_Flags & PolicyFlags.Active) != 0 && p.m_Policy == ValuePolicyPrefabEntity)
                {
                    landValue = p.m_Adjustment;
                    sigmaMeters = PolicyCouplingMath.GetEffectiveSigmaMeters(landValue, Mod.Settings);
                    return true;
                }
            }

            return false;
        }
    }
}
