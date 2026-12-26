using Colossal.Mathematics;
using Game;
using Game.Common;
using Game.Net;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace LandValueCustomize.Systems
{
    /// <summary>
    /// Applies residential attractiveness boosts strictly proportional to the actual net positive
    /// land value gain computed by LandValueCustomizeSystem (respecting AutoBalanceEnabled).
    /// </summary>
    public partial class AttractivenessCustomizeSystem : GameSystemBase
    {
        private TerrainAttractivenessSystem m_TerrainAttractivenessSystem;
        private ZoneAmbienceSystem m_ZoneAmbienceSystem;
        private LandValueCustomizeSystem m_CustomizeSystem;
        private EntityQuery m_RoadAvailabilityQuery;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_TerrainAttractivenessSystem = World.GetOrCreateSystemManaged<TerrainAttractivenessSystem>();
            m_ZoneAmbienceSystem = World.GetOrCreateSystemManaged<ZoneAmbienceSystem>();
            m_CustomizeSystem = World.GetOrCreateSystemManaged<LandValueCustomizeSystem>();

            m_RoadAvailabilityQuery = GetEntityQuery(
                ComponentType.ReadWrite<ResourceAvailability>(),
                ComponentType.ReadOnly<Curve>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return 262144 / TerrainAttractivenessSystem.kUpdatesPerDay;
        }

        protected override void OnUpdate()
        {
            var settings = Mod.Settings;
            bool globalEnabled = settings == null || settings.GlobalEnabled;
            bool autoBalance = settings == null || settings.AutoBalanceEnabled;

            if (!globalEnabled || !autoBalance || m_CustomizeSystem == null || !m_CustomizeSystem.HasActiveCellState)
            {
                return;
            }

            // 1. TerrainAttractiveness cell map (driven by actual net positive land value gain at each cell)
            NativeArray<TerrainAttractiveness> attractMap = m_TerrainAttractivenessSystem.GetMap(false, out JobHandle attractDeps);
            attractDeps.Complete();

            for (int i = 0; i < attractMap.Length; i++)
            {
                float3 center3 = TerrainAttractivenessSystem.GetCellCenter(i);
                float netGain = m_CustomizeSystem.GetActualCellDelta(center3);
                float bonus = PolicyCouplingMath.GetEffectiveAttractivenessFromNetGain(netGain, settings);
                if (bonus > 0.01f)
                {
                    TerrainAttractiveness cell = attractMap[i];
                    cell.m_ForestBonus = math.max(0f, cell.m_ForestBonus + bonus * 0.01f);
                    attractMap[i] = cell;
                }
            }
            m_TerrainAttractivenessSystem.AddWriter(Dependency);

            // 2. ZoneAmbienceSystem residential ambience
            NativeArray<ZoneAmbienceCell> ambienceMap = m_ZoneAmbienceSystem.GetMap(false, out JobHandle ambienceDeps);
            ambienceDeps.Complete();

            for (int i = 0; i < ambienceMap.Length; i++)
            {
                float3 center3 = ZoneAmbienceSystem.GetCellCenter(i);
                float netGain = m_CustomizeSystem.GetActualCellDelta(center3);
                float bonus = PolicyCouplingMath.GetEffectiveAttractivenessFromNetGain(netGain, settings);
                if (bonus > 0.01f)
                {
                    ZoneAmbienceCell cell = ambienceMap[i];
                    float delta = bonus * 0.5f;
                    cell.m_Value.m_ResidentialLow = math.max(0f, cell.m_Value.m_ResidentialLow + delta);
                    cell.m_Value.m_ResidentialMedium = math.max(0f, cell.m_Value.m_ResidentialMedium + delta);
                    cell.m_Value.m_ResidentialHigh = math.max(0f, cell.m_Value.m_ResidentialHigh + delta);
                    cell.m_Value.m_ResidentialMixed = math.max(0f, cell.m_Value.m_ResidentialMixed + delta);
                    cell.m_Value.m_ResidentialLowRent = math.max(0f, cell.m_Value.m_ResidentialLowRent + delta);
                    ambienceMap[i] = cell;
                }
            }
            m_ZoneAmbienceSystem.AddWriter(Dependency);

            // 3. Road ResourceAvailability[Attractiveness] (O(1) cell lookup per road edge — no polygon loop!)
            if (!m_RoadAvailabilityQuery.IsEmptyIgnoreFilter)
            {
                int attractIdx = (int)AvailableResource.Attractiveness;
                var roadEntities = m_RoadAvailabilityQuery.ToEntityArray(Allocator.Temp);
                for (int r = 0; r < roadEntities.Length; r++)
                {
                    Entity road = roadEntities[r];
                    Curve curve = EntityManager.GetComponentData<Curve>(road);
                    float3 mid = MathUtils.Position(curve.m_Bezier, 0.5f);
                    float netGain = m_CustomizeSystem.GetActualCellDelta(mid);
                    float bonus = PolicyCouplingMath.GetEffectiveAttractivenessFromNetGain(netGain, settings);
                    if (bonus <= 0.01f)
                    {
                        continue;
                    }

                    DynamicBuffer<ResourceAvailability> avail = EntityManager.GetBuffer<ResourceAvailability>(road);
                    if (avail.Length > attractIdx)
                    {
                        ResourceAvailability elem = avail[attractIdx];
                        float delta = bonus * 0.02f;
                        elem.m_Availability = math.max(float2.zero, elem.m_Availability + new float2(delta, delta));
                        avail[attractIdx] = elem;
                    }
                }
                roadEntities.Dispose();
            }
        }
    }
}
