using Colossal.Serialization.Entities;
using Game;
using Game.Buildings;
using Game.Citizens;
using Game.Common;
using Game.Objects;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace LandValueCustomize.Systems
{
    /// <summary>
    /// Runs after vanilla CitizenHappinessSystem to apply gradual citizen wellbeing compensation
    /// strictly where actual net land value gain is positive.
    /// Includes a fractional carry accumulator so low transition rates (e.g. 2%) smoothly advance
    /// byte-stored m_WellBeing without rounding stalls.
    /// </summary>
    public partial class HappinessCustomizeSystem : GameSystemBase
    {
        private LandValueCustomizeSystem m_CustomizeSystem;
        private EntityQuery m_CitizenQuery;
        private NativeHashMap<Entity, float> m_FractionalCarry;
        private int m_PruneCounter;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_CustomizeSystem = World.GetOrCreateSystemManaged<LandValueCustomizeSystem>();
            m_FractionalCarry = new NativeHashMap<Entity, float>(1024, Allocator.Persistent);

            m_CitizenQuery = GetEntityQuery(
                ComponentType.ReadWrite<Citizen>(),
                ComponentType.ReadOnly<HouseholdMember>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());
        }

        protected override void OnDestroy()
        {
            if (m_FractionalCarry.IsCreated)
            {
                m_FractionalCarry.Dispose();
            }
            base.OnDestroy();
        }

        protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            if (m_FractionalCarry.IsCreated)
            {
                m_FractionalCarry.Clear();
            }
        }

        public void ClearFractionalCarry()
        {
            if (m_FractionalCarry.IsCreated)
            {
                m_FractionalCarry.Clear();
            }
        }

        private void PruneStaleCarryEntries()
        {
            if (!m_FractionalCarry.IsCreated || m_FractionalCarry.Count == 0)
            {
                return;
            }

            var keys = m_FractionalCarry.GetKeyArray(Allocator.Temp);
            for (int i = 0; i < keys.Length; i++)
            {
                Entity e = keys[i];
                if (!EntityManager.Exists(e) || EntityManager.HasComponent<Deleted>(e))
                {
                    m_FractionalCarry.Remove(e);
                }
            }
            keys.Dispose();
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return 262144 / LandValueSystem.kUpdatesPerDay;
        }

        protected override void OnUpdate()
        {
            var settings = Mod.Settings;
            bool globalEnabled = settings == null || settings.GlobalEnabled;
            bool autoBalance = settings == null || settings.AutoBalanceEnabled;

            if (!globalEnabled || !autoBalance || m_CustomizeSystem == null ||
                !m_CustomizeSystem.HasActiveCellState || m_CitizenQuery.IsEmptyIgnoreFilter)
            {
                return;
            }

            float rate = settings != null ? math.clamp(settings.TransitionRate, 0.02f, 1.0f) : 0.15f;
            float floorBase = settings != null ? math.clamp(settings.HappinessFloorBase, 0, 90) : 60f;

            var propertyGainCache = new NativeHashMap<Entity, float>(512, Allocator.Temp);
            var citizens = m_CitizenQuery.ToEntityArray(Allocator.Temp);

            for (int c = 0; c < citizens.Length; c++)
            {
                Entity citizenEntity = citizens[c];
                HouseholdMember member = EntityManager.GetComponentData<HouseholdMember>(citizenEntity);
                Entity household = member.m_Household;
                if (household == Entity.Null || !EntityManager.HasComponent<PropertyRenter>(household))
                {
                    continue;
                }

                Entity property = EntityManager.GetComponentData<PropertyRenter>(household).m_Property;
                if (property == Entity.Null)
                {
                    continue;
                }

                if (!propertyGainCache.TryGetValue(property, out float netGain))
                {
                    netGain = 0f;
                    if (EntityManager.HasComponent<Transform>(property))
                    {
                        float3 homePos = EntityManager.GetComponentData<Transform>(property).m_Position;
                        netGain = m_CustomizeSystem.GetActualCellDelta(homePos);
                    }
                    propertyGainCache.TryAdd(property, netGain);
                }

                if (netGain <= 0.1f)
                {
                    m_FractionalCarry.Remove(citizenEntity);
                    continue;
                }

                float wellbeingBonus = PolicyCouplingMath.GetEffectiveWellbeingFromNetGain(netGain, settings);
                if (wellbeingBonus <= 0.05f && floorBase <= 0f)
                {
                    continue;
                }

                Citizen citizen = EntityManager.GetComponentData<Citizen>(citizenEntity);
                float current = citizen.m_WellBeing;
                float stepDelta = wellbeingBonus * rate;

                if (floorBase > 0f)
                {
                    float floorStrength = math.saturate(netGain / 40f);
                    float protectedFloor = floorBase * floorStrength;
                    if (current + stepDelta < protectedFloor)
                    {
                        float floorTarget = math.lerp(current + stepDelta, protectedFloor, rate);
                        stepDelta = floorTarget - current;
                    }
                }

                // Accumulate fractional carry so small steps (e.g. +0.24 at 2% rate) never stall at integer rounding
                m_FractionalCarry.TryGetValue(citizenEntity, out float carry);
                float totalDelta = stepDelta + carry;
                int wholeDelta = (int)math.floor(totalDelta);
                float nextCarry = totalDelta - wholeDelta;

                if (wholeDelta > 0)
                {
                    byte newWellBeing = (byte)math.clamp(citizen.m_WellBeing + wholeDelta, 0, 100);
                    if (newWellBeing != citizen.m_WellBeing)
                    {
                        citizen.m_WellBeing = newWellBeing;
                        EntityManager.SetComponentData(citizenEntity, citizen);
                    }
                    if (newWellBeing >= 100)
                    {
                        nextCarry = 0f;
                    }
                }

                if (nextCarry > 0.0001f)
                {
                    m_FractionalCarry[citizenEntity] = nextCarry;
                }
                else
                {
                    m_FractionalCarry.Remove(citizenEntity);
                }
            }

            citizens.Dispose();
            propertyGainCache.Dispose();

            // Periodically prune dead/deleted citizen entries from m_FractionalCarry to avoid unbounded growth
            if (++m_PruneCounter >= 16)
            {
                m_PruneCounter = 0;
                PruneStaleCarryEntries();
            }
        }
    }
}
