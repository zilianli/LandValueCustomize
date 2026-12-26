using System.Collections.Generic;
using Purpose = Colossal.Serialization.Entities.Purpose;
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Economy;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using LandValueCustomize.Components;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace LandValueCustomize.Systems
{
    /// <summary>
    /// Runs immediately AFTER vanilla RentAdjustSystem at the exact same 16-group UpdateFrame cadence
    /// (every 1,024 frames = 262144 / (16 * 16)), ensuring:
    /// 1. Only buildings in the current UpdateFrame group are processed.
    /// 2. Strict per-household verification: pr.m_Property == property, HasBuffer&lt;Resources&gt; (vanilla eligibility),
    ///    per-tick renter deduplication, and pr.m_Rent == policyRent (prevents buffering skipped households,
    ///    stale buffered values, legacy unverified records, or third-party rent overrides).
    /// 3. On suspension, restore the current market price and keep proof until the road effect ends.
    /// 4. Cleanup skips mutating rent on unverified legacy v1/v2 records (m_NeedsReconcile != 0) and never
    ///    falls back to adding policy discount back onto rent when baseline cannot be verified.
    /// </summary>
    public partial class RentBufferCustomizeSystem : GameSystemBase
    {
        private SimulationSystem m_SimulationSystem;
        private LandValueCustomizeSystem m_CustomizeSystem;
        private RentAdjustSystem m_RentAdjustSystem;
        private bool m_Suspended;
        // Diagnostics only. Never persist a guessed old lease or use it to write a price.
        private readonly Dictionary<Entity, Entity> m_PendingLegacy = new Dictionary<Entity, Entity>();
        private uint m_ObservedGroups;
        public int PendingLegacyCount => m_PendingLegacy.Count;
        private int m_LastPendingReport = -1;

        private EntityQuery m_EconomyParameterQuery;
        private EntityQuery m_BuildingGroupQuery;
        private EntityQuery m_AllRentBufferStatesQuery;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
            m_RentAdjustSystem = World.GetOrCreateSystemManaged<RentAdjustSystem>();
            m_CustomizeSystem = World.GetOrCreateSystemManaged<LandValueCustomizeSystem>();

            m_EconomyParameterQuery = GetEntityQuery(ComponentType.ReadOnly<EconomyParameterData>());

            m_BuildingGroupQuery = GetEntityQuery(
                ComponentType.ReadOnly<Building>(),
                ComponentType.ReadOnly<Renter>(),
                ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.ReadOnly<UpdateFrame>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<StorageProperty>(),
                ComponentType.Exclude<Temp>());

            // Query ALL entities holding RentBufferState (including orphans that lost PropertyRenter)
            m_AllRentBufferStatesQuery = GetEntityQuery(ComponentType.ReadWrite<RentBufferState>());
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return 262144 / (PropertyRenterSystem.kUpdatesPerDay * SimulationUtils.BUILDING_UPDATE_GROUP_COUNT);
        }

        public int RemainingRentBufferStateCount => m_AllRentBufferStatesQuery.CalculateEntityCount();

        /// <summary>
        /// Restores verified v3 buffered residential rents (cached per property) and removes ALL RentBufferState
        /// components, including orphan states. Unverified legacy v1/v2 records (m_NeedsReconcile != 0) have their
        /// marker removed without mutating rent by amount-matching alone, preventing cross-home rent corruption.
        /// Must be called AFTER LandValueCustomizeSystem.RestoreAllImmediately().
        /// </summary>
        public void CleanupAllRentBufferStates(
            out int restoredRents,
            out int removedStates,
            out int skippedChangedOrForeign,
            out int skippedUnverifiedLegacy)
        {
            restoredRents = 0;
            removedStates = 0;
            skippedChangedOrForeign = 0;
            skippedUnverifiedLegacy = 0;

            if (m_AllRentBufferStatesQuery.IsEmptyIgnoreFilter)
            {
                return;
            }

            bool hasEconomy = !m_EconomyParameterQuery.IsEmptyIgnoreFilter;
            EconomyParameterData economyParams = hasEconomy ? m_EconomyParameterQuery.GetSingleton<EconomyParameterData>() : default;

            var propertyVanillaRentCache = new NativeHashMap<Entity, int>(256, Allocator.Temp);
            var ecb = new EntityCommandBuffer(Allocator.Temp);
            var entities = m_AllRentBufferStatesQuery.ToEntityArray(Allocator.Temp);

            for (int i = 0; i < entities.Length; i++)
            {
                Entity holder = entities[i];
                var state = EntityManager.GetComponentData<RentBufferState>(holder);

                if (EntityManager.HasComponent<PropertyRenter>(holder) && EntityManager.HasComponent<Household>(holder))
                {
                    if (state.m_NeedsReconcile != 0 || state.m_Property == Entity.Null)
                    {
                        // Do NOT mutate rent on unverified legacy v1/v2 records using price equality alone;
                        // vanilla RentAdjustSystem will compute the true rent on its next cycle.
                        skippedUnverifiedLegacy++;
                        m_PendingLegacy[holder] = EntityManager.GetComponentData<PropertyRenter>(holder).m_Property;
                        m_ObservedGroups = 0;
                        m_LastPendingReport = -1;
                    }
                    else
                    {
                        var renter = EntityManager.GetComponentData<PropertyRenter>(holder);
                        Entity prop = renter.m_Property;

                        bool exactMatch = prop != Entity.Null &&
                                          prop == state.m_Property &&
                                          renter.m_Rent == state.m_LastBufferedRent;

                        if (exactMatch)
                        {
                            // The game can round a valid rent to zero. Reserve -1 for a failed lookup.
                            int restoredRent = -1;
                            if (hasEconomy && !propertyVanillaRentCache.TryGetValue(prop, out restoredRent))
                            {
                                if (!TryComputeVanillaPropertyRent(prop, ref economyParams, out restoredRent))
                                {
                                    restoredRent = -1;
                                }
                                propertyVanillaRentCache.TryAdd(prop, restoredRent);
                            }

                            // A failed lookup may use only the verified baseline for this same lease.
                            if (restoredRent < 0 && state.m_LastBaselineRent >= 0)
                            {
                                restoredRent = state.m_LastBaselineRent;
                            }

                            if (restoredRent >= 0 && restoredRent != renter.m_Rent)
                            {
                                renter.m_Rent = restoredRent;
                                EntityManager.SetComponentData(holder, renter);
                                restoredRents++;
                            }
                            else
                            {
                                skippedChangedOrForeign++;
                            }
                        }
                        else
                        {
                            skippedChangedOrForeign++;
                        }
                    }
                }

                ecb.RemoveComponent<RentBufferState>(holder);
                removedStates++;
            }

            entities.Dispose();
            propertyVanillaRentCache.Dispose();
            ecb.Playback(EntityManager);
            ecb.Dispose();
        }

        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            m_PendingLegacy.Clear();
            m_LegacyByGroup = null;
            m_ResolvedLegacy = null;
            m_LastPendingReport = -1;
            m_ObservedGroups = 0;
            m_Suspended = false;
        }

        // Check a lease when its own building was repriced. Road values can change
        // between groups, so comparing every lease to the last group's prices is unsafe.
        private List<Entity>[] m_LegacyByGroup;
        private List<Entity> m_ResolvedLegacy;

        private void ObserveLegacyCleanup(uint group, ref EconomyParameterData economyParams)
        {
            const int groups = SimulationUtils.BUILDING_UPDATE_GROUP_COUNT;
            if (m_PendingLegacy.Count == 0 || group >= groups) return;
            uint bit = 1u << (int)group;
            if ((m_ObservedGroups & bit) != 0) return;

            // Index once per round. A new cleanup resets the mask and rebuilds the index.
            if (m_ObservedGroups == 0)
            {
                m_LegacyByGroup = new List<Entity>[groups];
                m_ResolvedLegacy = new List<Entity>(m_PendingLegacy.Count);
                foreach (var entry in m_PendingLegacy)
                {
                    if (!EntityManager.HasComponent<PropertyRenter>(entry.Key) ||
                        EntityManager.GetComponentData<PropertyRenter>(entry.Key).m_Property != entry.Value)
                    {
                        m_ResolvedLegacy.Add(entry.Key);
                        continue;
                    }
                    if (entry.Value == Entity.Null || !EntityManager.HasComponent<UpdateFrame>(entry.Value)) continue;
                    uint owner = EntityManager.GetSharedComponent<UpdateFrame>(entry.Value).m_Index;
                    if (owner >= groups) continue;
                    if (m_LegacyByGroup[owner] == null) m_LegacyByGroup[owner] = new List<Entity>();
                    m_LegacyByGroup[owner].Add(entry.Key);
                }
            }

            m_ObservedGroups |= bit;
            var holders = m_LegacyByGroup[group];
            if (holders != null)
            {
                foreach (Entity holder in holders)
                {
                    if (!m_PendingLegacy.TryGetValue(holder, out Entity property)) continue;
                    if (!EntityManager.HasComponent<PropertyRenter>(holder))
                    {
                        m_ResolvedLegacy.Add(holder);
                        continue;
                    }
                    var renter = EntityManager.GetComponentData<PropertyRenter>(holder);
                    if (renter.m_Property != property ||
                        (EntityManager.HasComponent<UpdateFrame>(property) &&
                         EntityManager.GetSharedComponent<UpdateFrame>(property).m_Index == group &&
                         TryComputeVanillaPropertyRent(property, ref economyParams, out int price) &&
                         price == renter.m_Rent))
                        m_ResolvedLegacy.Add(holder);
                }
            }
            if (m_ObservedGroups != (1u << groups) - 1u) return;

            int observed = m_PendingLegacy.Count;
            foreach (Entity holder in m_ResolvedLegacy) m_PendingLegacy.Remove(holder);
            m_LegacyByGroup = null;
            m_ResolvedLegacy = null;
            m_ObservedGroups = 0;
            int pending = m_PendingLegacy.Count;
            if (pending != m_LastPendingReport)
            {
                string result = $"Legacy rent check after all groups: observed={observed}, unresolved={pending}.";
                if (pending > 0) Mod.Log.Warn(result + " Verify these rents before uninstalling.");
                else Mod.Log.Info(result);
            }
            m_LastPendingReport = pending > 0 ? pending : -1;
        }

        // Stop the discount without losing the identity needed by an immediate uninstall.
        // Return true only when the old marker is no longer required.
        private bool ReleaseDiscount(Entity holder, ref EconomyParameterData economyParams)
        {
            if (!EntityManager.HasComponent<PropertyRenter>(holder) ||
                !EntityManager.HasComponent<Household>(holder)) return true;
            var state = EntityManager.GetComponentData<RentBufferState>(holder);
            var pr = EntityManager.GetComponentData<PropertyRenter>(holder);
            Entity prop = pr.m_Property;
            bool verified = state.m_NeedsReconcile == 0 && state.m_Property != Entity.Null;
            if (verified && prop != state.m_Property) return true;
            if (!TryComputeVanillaPropertyRent(prop, ref economyParams, out int market)) return false;
            if (!verified) return pr.m_Rent == market;
            if (pr.m_Rent != market)
            {
                if (pr.m_Rent != state.m_LastBufferedRent) return false;
                pr.m_Rent = market;
                EntityManager.SetComponentData(holder, pr);
            }

            Entity edge = EntityManager.GetComponentData<Building>(prop).m_RoadEdge;
            if (!EntityManager.HasComponent<RoadLandValueState>(edge) ||
                EntityManager.GetComponentData<RoadLandValueState>(edge).m_ActualAppliedDelta == 0f)
                return true;

            if (state.m_LastDiscount != 0 || state.m_LastBufferedRent != market)
            {
                state.m_LastDiscount = 0;
                state.m_LastBufferedRent = market;
                state.m_LastPolicyRent = market;
                EntityManager.SetComponentData(holder, state);
            }
            return false;
        }

        private void SuspendDiscounts(ref EconomyParameterData economyParams)
        {
            var holders = m_AllRentBufferStatesQuery.ToEntityArray(Allocator.Temp);
            var ecb = new EntityCommandBuffer(Allocator.Temp);
            for (int i = 0; i < holders.Length; i++)
            {
                if (ReleaseDiscount(holders[i], ref economyParams))
                    ecb.RemoveComponent<RentBufferState>(holders[i]);
            }
            holders.Dispose();
            ecb.Playback(EntityManager);
            ecb.Dispose();
        }

        protected override void OnUpdate()
        {
            var settings = Mod.Settings;
            bool globalEnabled = settings == null || settings.GlobalEnabled;
            BuildingLevelStrategy strategy = settings != null ? settings.LevelStrategy : BuildingLevelStrategy.CoupledLevelUp;
            bool affectRoads = settings == null || settings.AffectRoadLandValue;
            float rentBufferRatio = settings != null ? math.clamp(settings.RentBufferRatio, 0f, 0.85f) : 0.40f;

            if (m_CustomizeSystem == null || m_EconomyParameterQuery.IsEmptyIgnoreFilter) return;
            bool activeRoads = m_CustomizeSystem.HasActiveRoadState;
            bool bufferingEnabled =
                globalEnabled &&
                (strategy == BuildingLevelStrategy.CoupledLevelUp || strategy == BuildingLevelStrategy.RentBufferOnly) &&
                affectRoads &&
                rentBufferRatio > 0.001f && activeRoads;

            bool hasRecords = !m_AllRentBufferStatesQuery.IsEmptyIgnoreFilter;
            if (!bufferingEnabled && !hasRecords && m_PendingLegacy.Count == 0) return;
            // A matching amount alone cannot tell whether a disabled or skipped system ran.
            bool adjusting = m_RentAdjustSystem != null && m_RentAdjustSystem.Enabled &&
                             m_RentAdjustSystem.LastSystemVersion != 0 &&
                             ChangeVersionUtility.DidChange(m_RentAdjustSystem.LastSystemVersion, LastSystemVersion);

            uint currentFrame = m_SimulationSystem.frameIndex;
            uint updateFrame = SimulationUtils.GetUpdateFrame(currentFrame, PropertyRenterSystem.kUpdatesPerDay, SimulationUtils.BUILDING_UPDATE_GROUP_COUNT);
            EconomyParameterData economyParams = m_EconomyParameterQuery.GetSingleton<EconomyParameterData>();
            if (adjusting) ObserveLegacyCleanup(updateFrame, ref economyParams);
            if (!activeRoads)
            {
                if (hasRecords) CleanupAllRentBufferStates(out _, out _, out _, out _);
                m_Suspended = false;
                return;
            }

            if (!bufferingEnabled && !m_Suspended && hasRecords)
                SuspendDiscounts(ref economyParams);
            m_Suspended = !bufferingEnabled;
            if (!adjusting || (!bufferingEnabled && !hasRecords)) return;

            m_BuildingGroupQuery.ResetFilter();
            m_BuildingGroupQuery.SetSharedComponentFilter(new UpdateFrame(updateFrame));
            if (m_BuildingGroupQuery.IsEmpty)
            {
                m_BuildingGroupQuery.ResetFilter();
                return;
            }

            var ecb = new EntityCommandBuffer(Allocator.Temp);
            var processedRenters = new NativeHashSet<Entity>(128, Allocator.Temp);
            var buildings = m_BuildingGroupQuery.ToEntityArray(Allocator.Temp);
            m_BuildingGroupQuery.ResetFilter();
            var rentLookup = GetComponentLookup<PropertyRenter>(true);

            for (int b = 0; b < buildings.Length; b++)
            {
                Entity property = buildings[b];
                int baselineRent = 0, policyRent = 0;
                bool hasPositiveExcess = bufferingEnabled &&
                    TryComputeExactPropertyRentPair(property, ref economyParams, out baselineRent, out policyRent);
                int excessRent = hasPositiveExcess ? math.max(0, policyRent - baselineRent) : 0;
                int discount = bufferingEnabled ? (int)math.round(excessRent * rentBufferRatio) : 0;
                if (discount <= 0 && !hasRecords) continue;
                var renters = EntityManager.GetBuffer<Renter>(property);
                for (int r = 0; r < renters.Length; r++)
                {
                    Entity renterEntity = renters[r].m_Renter;
                    if (renterEntity == Entity.Null ||
                        !EntityManager.HasComponent<Household>(renterEntity) ||
                        !EntityManager.HasComponent<PropertyRenter>(renterEntity))
                    {
                        continue;
                    }

                    bool hasState = EntityManager.HasComponent<RentBufferState>(renterEntity);
                    if (discount <= 0 && !hasState) continue;
                    PropertyRenter pr = EntityManager.GetComponentData<PropertyRenter>(renterEntity);
                    // A stale entry from the previous home must not claim the new home's slot.
                    if (pr.m_Property != property || !processedRenters.Add(renterEntity)) continue;

                    if (discount <= 0)
                    {
                        if (hasState && ReleaseDiscount(renterEntity, ref economyParams))
                            ecb.RemoveComponent<RentBufferState>(renterEntity);
                        continue;
                    }

                    if (!EntityManager.HasBuffer<Resources>(renterEntity) ||
                        !EntityManager.HasBuffer<HouseholdCitizen>(renterEntity) ||
                        EntityManager.HasComponent<Deleted>(renterEntity) ||
                        EntityManager.HasComponent<Temp>(renterEntity))
                    {
                        continue;
                    }

                    if (hasState)
                    {
                        RentBufferState prev = EntityManager.GetComponentData<RentBufferState>(renterEntity);
                        if (prev.m_NeedsReconcile == 0 && prev.m_Property == property && prev.m_LastAdjustFrame == currentFrame)
                        {
                            continue;
                        }
                    }

                    // The chunk change flag is an extra veto, not proof of a single household write.
                    if (pr.m_Rent != policyRent || !rentLookup.DidChange(renterEntity, LastSystemVersion))
                    {
                        continue;
                    }

                    int targetRent = math.max(baselineRent, policyRent - discount);

                    if (targetRent < pr.m_Rent)
                    {
                        int appliedDiscount = pr.m_Rent - targetRent;
                        pr.m_Rent = targetRent;
                        EntityManager.SetComponentData(renterEntity, pr);
                        if (m_PendingLegacy.Count != 0) m_PendingLegacy.Remove(renterEntity);

                        var newState = new RentBufferState
                        {
                            m_Property = property,
                            m_LastAdjustFrame = currentFrame,
                            m_LastPolicyRent = policyRent,
                            m_LastBaselineRent = baselineRent,
                            m_LastBufferedRent = targetRent,
                            m_LastDiscount = appliedDiscount,
                            m_NeedsReconcile = 0
                        };

                        if (hasState)
                        {
                            EntityManager.SetComponentData(renterEntity, newState);
                        }
                        else
                        {
                            ecb.AddComponent(renterEntity, newState);
                        }
                    }
                }
            }

            buildings.Dispose();
            processedRenters.Dispose();
            ecb.Playback(EntityManager);
            ecb.Dispose();
        }

        private bool TryComputeExactPropertyRentPair(Entity property, ref EconomyParameterData economyParams, out int baselineRent, out int policyRent)
        {
            baselineRent = 0;
            policyRent = 0;

            Entity roadEdge = EntityManager.GetComponentData<Building>(property).m_RoadEdge;
            if (roadEdge == Entity.Null ||
                !EntityManager.HasComponent<RoadLandValueState>(roadEdge) ||
                !EntityManager.HasComponent<Game.Net.LandValue>(roadEdge))
            {
                return false;
            }

            float roadActualDelta = EntityManager.GetComponentData<RoadLandValueState>(roadEdge).m_ActualAppliedDelta;
            if (roadActualDelta <= 0.01f)
            {
                return false;
            }

            Entity buildingPrefab = EntityManager.GetComponentData<PrefabRef>(property).m_Prefab;
            if (buildingPrefab == Entity.Null ||
                !EntityManager.HasComponent<BuildingPropertyData>(buildingPrefab) ||
                !EntityManager.HasComponent<BuildingData>(buildingPrefab) ||
                !EntityManager.HasComponent<SpawnableBuildingData>(buildingPrefab))
            {
                return false;
            }

            var propData = EntityManager.GetComponentData<BuildingPropertyData>(buildingPrefab);
            if (propData.m_ResidentialProperties <= 0)
            {
                return false;
            }

            var buildingData = EntityManager.GetComponentData<BuildingData>(buildingPrefab);
            var spawnData = EntityManager.GetComponentData<SpawnableBuildingData>(buildingPrefab);
            if (spawnData.m_ZonePrefab == Entity.Null || !EntityManager.HasComponent<ZoneData>(spawnData.m_ZonePrefab))
            {
                return false;
            }

            var zoneData = EntityManager.GetComponentData<ZoneData>(spawnData.m_ZonePrefab);
            bool ignoreLandValue = EntityManager.HasComponent<ZonePropertiesData>(spawnData.m_ZonePrefab) &&
                                   EntityManager.GetComponentData<ZonePropertiesData>(spawnData.m_ZonePrefab).m_IgnoreLandValue;

            if (ignoreLandValue)
            {
                return false;
            }

            int lotSize = buildingData.m_LotSize.x * buildingData.m_LotSize.y;
            float currentRoadLv = EntityManager.GetComponentData<Game.Net.LandValue>(roadEdge).m_LandValue;
            float vanillaRoadLv = math.max(0f, currentRoadLv - roadActualDelta);

            policyRent = PropertyUtils.GetRentPricePerRenter(
                propData, spawnData.m_Level, lotSize, currentRoadLv, zoneData.m_AreaType, ref economyParams, false);
            baselineRent = PropertyUtils.GetRentPricePerRenter(
                propData, spawnData.m_Level, lotSize, vanillaRoadLv, zoneData.m_AreaType, ref economyParams, false);

            return policyRent > baselineRent;
        }

        private bool TryComputeVanillaPropertyRent(Entity property, ref EconomyParameterData economyParams, out int rent)
        {
            rent = 0;
            if (!EntityManager.HasComponent<Building>(property) || !EntityManager.HasComponent<PrefabRef>(property))
            {
                return false;
            }

            Entity roadEdge = EntityManager.GetComponentData<Building>(property).m_RoadEdge;
            if (roadEdge == Entity.Null || !EntityManager.HasComponent<Game.Net.LandValue>(roadEdge))
            {
                return false;
            }

            Entity buildingPrefab = EntityManager.GetComponentData<PrefabRef>(property).m_Prefab;
            if (buildingPrefab == Entity.Null ||
                !EntityManager.HasComponent<BuildingPropertyData>(buildingPrefab) ||
                !EntityManager.HasComponent<BuildingData>(buildingPrefab) ||
                !EntityManager.HasComponent<SpawnableBuildingData>(buildingPrefab))
            {
                return false;
            }

            var propData = EntityManager.GetComponentData<BuildingPropertyData>(buildingPrefab);
            var buildingData = EntityManager.GetComponentData<BuildingData>(buildingPrefab);
            var spawnData = EntityManager.GetComponentData<SpawnableBuildingData>(buildingPrefab);
            if (spawnData.m_ZonePrefab == Entity.Null || !EntityManager.HasComponent<ZoneData>(spawnData.m_ZonePrefab))
            {
                return false;
            }

            var zoneData = EntityManager.GetComponentData<ZoneData>(spawnData.m_ZonePrefab);
            bool ignoreLandValue = EntityManager.HasComponent<ZonePropertiesData>(spawnData.m_ZonePrefab) &&
                                   EntityManager.GetComponentData<ZonePropertiesData>(spawnData.m_ZonePrefab).m_IgnoreLandValue;

            int lotSize = buildingData.m_LotSize.x * buildingData.m_LotSize.y;
            float vanillaRoadLv = EntityManager.GetComponentData<Game.Net.LandValue>(roadEdge).m_LandValue;

            rent = PropertyUtils.GetRentPricePerRenter(
                propData, spawnData.m_Level, lotSize, vanillaRoadLv, zoneData.m_AreaType, ref economyParams, ignoreLandValue);
            return rent >= 0;
        }
    }
}
