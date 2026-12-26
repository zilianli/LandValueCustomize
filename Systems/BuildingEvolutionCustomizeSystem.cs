using Game;
using Game.Buildings;
using Game.Common;
using Game.Objects;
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
    /// Handles BuildingCondition adjustments (CoupledLevelUp &amp; LockAppearance) before BuildingUpkeepSystem.
    /// Residential rent buffering is handled separately by RentBufferCustomizeSystem aligned with RentAdjustSystem's
    /// 16-group UpdateFrame cycle.
    /// </summary>
    public partial class BuildingEvolutionCustomizeSystem : GameSystemBase
    {
        private LandValueCustomizeSystem m_CustomizeSystem;
        private EntityQuery m_BuildingConditionQuery;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_CustomizeSystem = World.GetOrCreateSystemManaged<LandValueCustomizeSystem>();

            m_BuildingConditionQuery = GetEntityQuery(
                ComponentType.ReadWrite<BuildingCondition>(),
                ComponentType.ReadOnly<Building>(),
                ComponentType.ReadOnly<Transform>(),
                ComponentType.ReadOnly<PrefabRef>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return 262144 / LandValueSystem.kUpdatesPerDay;
        }

        protected override void OnUpdate()
        {
            var settings = Mod.Settings;
            bool globalEnabled = settings == null || settings.GlobalEnabled;
            BuildingLevelStrategy strategy = settings != null ? settings.LevelStrategy : BuildingLevelStrategy.CoupledLevelUp;

            if (!globalEnabled ||
                (strategy != BuildingLevelStrategy.CoupledLevelUp && strategy != BuildingLevelStrategy.LockAppearance) ||
                m_CustomizeSystem == null)
            {
                return;
            }

            if (!m_CustomizeSystem.HasActiveCellState && !m_CustomizeSystem.HasActiveRoadState)
            {
                return;
            }

            if (m_BuildingConditionQuery.IsEmptyIgnoreFilter)
            {
                return;
            }

            float boostStrength = settings != null ? math.clamp(settings.LevelUpBoostStrength, 0.1f, 3.0f) : 1.0f;
            int lockLevelCap = settings != null ? math.clamp(settings.LockLevelCap, 1, 5) : 1;

            var buildings = m_BuildingConditionQuery.ToEntityArray(Allocator.Temp);
            for (int b = 0; b < buildings.Length; b++)
            {
                Entity buildingEntity = buildings[b];
                Entity prefab = EntityManager.GetComponentData<PrefabRef>(buildingEntity).m_Prefab;
                if (prefab == Entity.Null || !EntityManager.HasComponent<SpawnableBuildingData>(prefab))
                {
                    continue;
                }

                float netGain = GetBuildingNetLandValueGain(buildingEntity);
                if (netGain <= 0.1f)
                {
                    continue;
                }

                BuildingCondition cond = EntityManager.GetComponentData<BuildingCondition>(buildingEntity);

                if (strategy == BuildingLevelStrategy.LockAppearance)
                {
                    int level = EntityManager.GetComponentData<SpawnableBuildingData>(prefab).m_Level;
                    if (level >= lockLevelCap && cond.m_Condition > 0)
                    {
                        // Clamp ONLY positive level-up progress; preserve any existing negative progress
                        cond.m_Condition = 0;
                        EntityManager.SetComponentData(buildingEntity, cond);
                    }
                }
                else if (strategy == BuildingLevelStrategy.CoupledLevelUp)
                {
                    int delta = (int)math.round(netGain * 0.12f * boostStrength);
                    if (delta > 0)
                    {
                        cond.m_Condition += delta;
                        EntityManager.SetComponentData(buildingEntity, cond);
                    }
                }
            }
            buildings.Dispose();
        }

        private float GetBuildingNetLandValueGain(Entity buildingEntity)
        {
            Building building = EntityManager.GetComponentData<Building>(buildingEntity);
            if (building.m_RoadEdge != Entity.Null && EntityManager.HasComponent<RoadLandValueState>(building.m_RoadEdge))
            {
                return EntityManager.GetComponentData<RoadLandValueState>(building.m_RoadEdge).m_ActualAppliedDelta;
            }

            float3 pos3 = EntityManager.GetComponentData<Transform>(buildingEntity).m_Position;
            return m_CustomizeSystem.GetActualCellDelta(pos3);
        }
    }
}
