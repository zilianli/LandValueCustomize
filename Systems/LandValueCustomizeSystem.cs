using Colossal.Mathematics;
using Colossal.Serialization.Entities;
using Game;
using Game.Areas;
using Game.Common;
using Game.Net;
using Game.Policies;
using Game.Simulation;
using Game.Tools;
using LandValueCustomize.Components;
using LandValueCustomize.Math;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace LandValueCustomize.Systems
{
    /// <summary>
    /// Snapshot of an active customized district polygon driven by the native District Policy.
    /// </summary>
    public struct DistrictPolygonSnapshot
    {
        public int VertexStart;
        public int VertexCount;
        public float2 BoundsMin;
        public float2 BoundsMax;
        public float LandValue;
        public float SigmaMeters;
    }

    /// <summary>
    /// Shared coupling math. All attractiveness/wellbeing/leveling compensations are driven
    /// strictly by actual net positive land value gain (never by raw negative or lower targets).
    /// </summary>
    public static class PolicyCouplingMath
    {
        public static float GetEffectiveSigmaMeters(float landValue, Setting s)
        {
            float baseSigma = s != null ? math.clamp(s.BaseSigmaMeters, 20f, 300f) : 60f;
            float perLv = s != null ? math.clamp(s.SigmaPerLandValue, 0f, 1.0f) : 0.35f;
            float maxSigma = s != null ? math.clamp(s.MaxSigmaMeters, 100f, 800f) : 500f;
            // Ensure maxSigma is honored even if user sets MaxSigmaMeters < BaseSigmaMeters
            float effectiveBase = math.min(baseSigma, maxSigma);
            float mag = (s != null && s.ValueMode == LandValueMode.Target)
                ? math.abs(math.max(0f, landValue) - 100f)
                : math.abs(landValue);
            return math.clamp(effectiveBase + mag * perLv, 20f, maxSigma);
        }

        public static float GetEffectiveAttractivenessFromNetGain(float netPositiveGain, Setting s)
        {
            if (netPositiveGain <= 0.1f || (s != null && !s.AutoBalanceEnabled))
            {
                return 0f;
            }
            float ratio = s != null ? s.LandValueToAttractivenessRatio : 0.65f;
            float extra = s != null ? s.ExtraLivabilityBonus : 0f;
            return math.clamp(netPositiveGain * ratio + extra * 1.2f, 0f, 500f);
        }

        public static float GetEffectiveWellbeingFromNetGain(float netPositiveGain, Setting s)
        {
            if (netPositiveGain <= 0.1f || (s != null && !s.AutoBalanceEnabled))
            {
                return 0f;
            }
            float ratio = s != null ? s.LandValueToHappinessRatio : 0.15f;
            float extra = s != null ? s.ExtraLivabilityBonus : 0f;
            return math.clamp(netPositiveGain * ratio + extra * 0.25f, 0f, 60f);
        }
    }

    /// <summary>
    /// Runs immediately BEFORE vanilla LandValueSystem to undo ONLY the exact actual deltas
    /// previously written to LandValueCell and road Game.Net.LandValue edges.
    /// </summary>
    public partial class LandValuePreSystem : GameSystemBase
    {
        private LandValueSystem m_LandValueSystem;
        private LandValueCustomizeSystem m_CustomizeSystem;
        private EntityQuery m_RoadStateQuery;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_LandValueSystem = World.GetOrCreateSystemManaged<LandValueSystem>();
            m_CustomizeSystem = World.GetOrCreateSystemManaged<LandValueCustomizeSystem>();

            m_RoadStateQuery = GetEntityQuery(
                ComponentType.ReadWrite<Game.Net.LandValue>(),
                ComponentType.ReadWrite<RoadLandValueState>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return 262144 / LandValueSystem.kUpdatesPerDay;
        }

        protected override void OnUpdate()
        {
            if (m_CustomizeSystem == null || !m_CustomizeSystem.HasState)
            {
                return;
            }

            // 1. Undo exact actual applied cell deltas (fast-path skip if none active)
            if (m_CustomizeSystem.HasActiveCellState)
            {
                var actualDeltas = m_CustomizeSystem.ActualCellDeltas;
                NativeArray<LandValueCell> map = m_LandValueSystem.GetMap(false, out JobHandle deps);
                deps.Complete();

                int len = math.min(map.Length, actualDeltas.Length);
                for (int i = 0; i < len; i++)
                {
                    float actual = actualDeltas[i];
                    if (actual != 0f)
                    {
                        LandValueCell cell = map[i];
                        cell.m_LandValue = math.max(0f, cell.m_LandValue - actual);
                        map[i] = cell;
                        actualDeltas[i] = 0f;
                    }
                }

                m_LandValueSystem.AddWriter(Dependency);
            }

            // 2. Undo exact actual applied road edge deltas independently
            if (!m_RoadStateQuery.IsEmptyIgnoreFilter)
            {
                var roads = m_RoadStateQuery.ToEntityArray(Allocator.Temp);
                for (int i = 0; i < roads.Length; i++)
                {
                    Entity road = roads[i];
                    var state = EntityManager.GetComponentData<RoadLandValueState>(road);
                    if (state.m_ActualAppliedDelta != 0f)
                    {
                        var roadLv = EntityManager.GetComponentData<Game.Net.LandValue>(road);
                        roadLv.m_LandValue = math.max(0f, roadLv.m_LandValue - state.m_ActualAppliedDelta);
                        EntityManager.SetComponentData(road, roadLv);

                        state.m_ActualAppliedDelta = 0f;
                        EntityManager.SetComponentData(road, state);
                    }
                }
                roads.Dispose();
            }
        }
    }

    /// <summary>
    /// Runs immediately AFTER vanilla LandValueSystem to apply single-stage smoothed,
    /// Gaussian-faded land value deltas to both the 128x128 LandValueCell grid and
    /// independent road Game.Net.LandValue edges, persisting sparse state across save/reload.
    /// </summary>
    public partial class LandValueCustomizeSystem : GameSystemBase
    {
        private const int kMaxRoadCacheEntries = 262144;
        private const int kTileDim = 64;
        private const float kMapSize = 14336f;
        private const float kHalfMap = kMapSize * 0.5f;
        private const float kInvTileSize = kTileDim / kMapSize;

        private struct CachedRoadField
        {
            public float2 MidPoint;
            public ulong TileSignature;
            public float OffsetSum;
            public float TargetWeightedSum;
            public float TargetWeightSum;
            public float MaxTargetWeight;
        }

        private LandValueSystem m_LandValueSystem;
        private LandValuePolicySystem m_PolicySystem;
        private EntityQuery m_DistrictQuery;
        private EntityQuery m_RoadLandValueQuery;
        private EntityQuery m_RoadStateQuery;
        private EntityQuery m_SingletonStateQuery;
        private EntityQuery m_AllRoadStates;

        private NativeArray<float> m_SmoothedRequestedDelta;
        private NativeArray<float> m_ActualAppliedDelta;
        private NativeHashMap<Entity, CachedRoadField> m_RoadFieldCache;
        private NativeArray<CachedRoadField> m_CellFieldCache;
        private NativeList<Entity> m_CachedRoadKeys;
        private int m_SweepCursor;
        private bool m_HasActiveCellState;
        private LandValueMode? m_ModeBeforeCity;

        public bool HasState => m_SmoothedRequestedDelta.IsCreated && m_ActualAppliedDelta.IsCreated;
        public bool HasActiveCellState => m_HasActiveCellState;
        public bool HasActiveRoadState => !m_RoadStateQuery.IsEmptyIgnoreFilter;
        public int RemainingRoadStateCount => m_AllRoadStates.CalculateEntityCount();
        public int RemainingStateEntityCount => m_SingletonStateQuery.CalculateEntityCount();
        public NativeArray<float> ActualCellDeltas => m_ActualAppliedDelta;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_LandValueSystem = World.GetOrCreateSystemManaged<LandValueSystem>();
            m_PolicySystem = World.GetOrCreateSystemManaged<LandValuePolicySystem>();

            m_DistrictQuery = GetEntityQuery(
                ComponentType.ReadOnly<District>(),
                ComponentType.ReadOnly<Policy>(),
                ComponentType.ReadOnly<Game.Areas.Node>(),
                ComponentType.ReadOnly<Geometry>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());

            m_RoadLandValueQuery = GetEntityQuery(
                ComponentType.ReadWrite<Game.Net.LandValue>(),
                ComponentType.ReadOnly<Curve>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());

            m_RoadStateQuery = GetEntityQuery(
                ComponentType.ReadWrite<Game.Net.LandValue>(),
                ComponentType.ReadWrite<RoadLandValueState>(),
                ComponentType.Exclude<Deleted>(),
                ComponentType.Exclude<Temp>());

            m_AllRoadStates = GetEntityQuery(ComponentType.ReadWrite<RoadLandValueState>());
            m_SingletonStateQuery = GetEntityQuery(
                ComponentType.ReadWrite<LandValueModStateHeader>(),
                ComponentType.ReadWrite<LandValueCellStateEntry>());

            int cellCount = LandValueSystem.kTextureSize * LandValueSystem.kTextureSize;
            m_SmoothedRequestedDelta = new NativeArray<float>(cellCount, Allocator.Persistent);
            m_ActualAppliedDelta = new NativeArray<float>(cellCount, Allocator.Persistent);
            m_RoadFieldCache = new NativeHashMap<Entity, CachedRoadField>(4096, Allocator.Persistent);
            m_CachedRoadKeys = new NativeList<Entity>(4096, Allocator.Persistent);
            m_CellFieldCache = new NativeArray<CachedRoadField>(cellCount, Allocator.Persistent);
            m_HasActiveCellState = false;
        }

        protected override void OnDestroy()
        {
            if (m_SmoothedRequestedDelta.IsCreated) m_SmoothedRequestedDelta.Dispose();
            if (m_ActualAppliedDelta.IsCreated) m_ActualAppliedDelta.Dispose();
            if (m_RoadFieldCache.IsCreated) m_RoadFieldCache.Dispose();
            if (m_CachedRoadKeys.IsCreated) m_CachedRoadKeys.Dispose();
            if (m_CellFieldCache.IsCreated) m_CellFieldCache.Dispose();
            base.OnDestroy();
        }

        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);
            LeaveCity();
        }

        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);
            RestoreStateFromSave();
        }

        // Runs before the next city is read. The game's ClearSystem does not recognize the state
        // entity, so without this it would survive and be restored into, then saved with, that city.
        private void LeaveCity()
        {
            ClearRamState();
            if (!m_SingletonStateQuery.IsEmptyIgnoreFilter)
            {
                EntityManager.DestroyEntity(m_SingletonStateQuery);
            }

            // Undo a mode that came from the old city's save, not one the player chose in the options.
            if (m_ModeBeforeCity.HasValue && Mod.Settings != null)
            {
                Mod.Settings.ValueMode = m_ModeBeforeCity.Value;
            }
            m_ModeBeforeCity = null;
        }

        private void ClearRamState()
        {
            if (HasState)
            {
                for (int i = 0; i < m_SmoothedRequestedDelta.Length; i++)
                {
                    m_SmoothedRequestedDelta[i] = 0f;
                    m_CellFieldCache[i] = default;
                    m_ActualAppliedDelta[i] = 0f;
                }
            }
            ResetRoadCache();
            m_HasActiveCellState = false;
        }

        private void RestoreStateFromSave()
        {
            ClearRamState();
            if (m_SingletonStateQuery.IsEmptyIgnoreFilter)
            {
                return;
            }

            var entities = m_SingletonStateQuery.ToEntityArray(Allocator.Temp);
            if (entities.Length > 0)
            {
                Entity stateEntity = entities[0];
                var header = EntityManager.GetComponentData<LandValueModStateHeader>(stateEntity);

                // Restore city-specific ValueMode so switching cities does not silently reinterpret policy values
                if (Mod.Settings != null && (header.m_SavedValueMode == (byte)LandValueMode.Offset || header.m_SavedValueMode == (byte)LandValueMode.Target))
                {
                    var savedMode = (LandValueMode)header.m_SavedValueMode;
                    if (Mod.Settings.ValueMode != savedMode)
                    {
                        Mod.Log.Info($"Restored city LandValueMode from save header: {savedMode} (was {Mod.Settings.ValueMode})");
                        m_ModeBeforeCity = Mod.Settings.ValueMode;
                        Mod.Settings.ValueMode = savedMode;
                    }
                }

                int maxLen = m_SmoothedRequestedDelta.Length;
                if (header.m_CellCount > 0 && header.m_CellCount != maxLen)
                {
                    Mod.Log.Warn($"Saved cell count ({header.m_CellCount}) differs from runtime cell count ({maxLen}); clamping restored entries.");
                }

                var buffer = EntityManager.GetBuffer<LandValueCellStateEntry>(stateEntity);
                for (int i = 0; i < buffer.Length; i++)
                {
                    var entry = buffer[i];
                    if (entry.m_CellIndex >= 0 && entry.m_CellIndex < maxLen)
                    {
                        m_SmoothedRequestedDelta[entry.m_CellIndex] = entry.m_SmoothedRequestedDelta;
                        m_ActualAppliedDelta[entry.m_CellIndex] = entry.m_ActualAppliedDelta;
                        if (entry.m_SmoothedRequestedDelta != 0f || entry.m_ActualAppliedDelta != 0f)
                        {
                            m_HasActiveCellState = true;
                        }
                    }
                }
            }
            entities.Dispose();
        }

        private void SyncStateToSaveEntity(LandValueMode mode, bool hasAnyActivePolicy)
        {
            // Keep state header alive whenever there is any active cell state, road state, or active policy
            // so city-specific ValueMode always survives save/reload even if no cell centers are hit.
            if (!m_HasActiveCellState && !HasActiveRoadState && !hasAnyActivePolicy)
            {
                if (!m_SingletonStateQuery.IsEmptyIgnoreFilter)
                {
                    EntityManager.DestroyEntity(m_SingletonStateQuery);
                }
                return;
            }

            Entity stateEntity;
            if (m_SingletonStateQuery.IsEmptyIgnoreFilter)
            {
                stateEntity = EntityManager.CreateEntity(
                    ComponentType.ReadWrite<LandValueModStateHeader>(),
                    ComponentType.ReadWrite<LandValueCellStateEntry>());
            }
            else
            {
                var entities = m_SingletonStateQuery.ToEntityArray(Allocator.Temp);
                stateEntity = entities[0];
                for (int i = 1; i < entities.Length; i++)
                {
                    EntityManager.DestroyEntity(entities[i]);
                }
                entities.Dispose();
            }

            EntityManager.SetComponentData(stateEntity, new LandValueModStateHeader
            {
                m_CellCount = m_SmoothedRequestedDelta.Length,
                m_SavedValueMode = (byte)mode
            });

            var buffer = EntityManager.GetBuffer<LandValueCellStateEntry>(stateEntity);
            buffer.Clear();
            if (m_HasActiveCellState)
            {
                for (int i = 0; i < m_SmoothedRequestedDelta.Length; i++)
                {
                    float req = m_SmoothedRequestedDelta[i];
                    float act = m_ActualAppliedDelta[i];
                    if (req != 0f || act != 0f)
                    {
                        buffer.Add(new LandValueCellStateEntry
                        {
                            m_CellIndex = i,
                            m_SmoothedRequestedDelta = req,
                            m_ActualAppliedDelta = act
                        });
                    }
                }
            }
        }

        /// <summary>
        /// Immediately undoes all applied cell and road deltas and removes all mod state components.
        /// Used by the one-click cleanup button before uninstalling.
        /// </summary>
        public void RestoreAllImmediately()
        {
            if (HasState && m_HasActiveCellState)
            {
                NativeArray<LandValueCell> map = m_LandValueSystem.GetMap(false, out JobHandle deps);
                deps.Complete();

                int len = math.min(map.Length, m_ActualAppliedDelta.Length);
                for (int i = 0; i < len; i++)
                {
                    float act = m_ActualAppliedDelta[i];
                    if (act != 0f)
                    {
                        LandValueCell cell = map[i];
                        cell.m_LandValue = math.max(0f, cell.m_LandValue - act);
                        map[i] = cell;
                    }
                }
                m_LandValueSystem.AddWriter(Dependency);
            }

            ClearRamState();

            if (!m_SingletonStateQuery.IsEmptyIgnoreFilter)
            {
                EntityManager.DestroyEntity(m_SingletonStateQuery);
            }

            if (!m_RoadStateQuery.IsEmptyIgnoreFilter)
            {
                var roads = m_RoadStateQuery.ToEntityArray(Allocator.Temp);
                for (int i = 0; i < roads.Length; i++)
                {
                    Entity road = roads[i];
                    var state = EntityManager.GetComponentData<RoadLandValueState>(road);
                    if (state.m_ActualAppliedDelta != 0f)
                    {
                        var roadLv = EntityManager.GetComponentData<Game.Net.LandValue>(road);
                        roadLv.m_LandValue = math.max(0f, roadLv.m_LandValue - state.m_ActualAppliedDelta);
                        EntityManager.SetComponentData(road, roadLv);
                    }
                }
                roads.Dispose();
            }
            // Include orphan edges no longer carrying a LandValue component.
            if (!m_AllRoadStates.IsEmptyIgnoreFilter)
                EntityManager.RemoveComponent<RoadLandValueState>(m_AllRoadStates);
        }

        /// <summary>
        /// Returns the actual net land value delta currently applied at the given world position.
        /// </summary>
        public float GetActualCellDelta(float3 worldPos)
        {
            if (!HasState || !m_HasActiveCellState)
            {
                return 0f;
            }

            int idx = LandValueSystem.GetCellIndex(worldPos);
            if (idx >= 0 && idx < m_ActualAppliedDelta.Length)
            {
                return m_ActualAppliedDelta[idx];
            }
            return 0f;
        }

        /// <summary>
        /// Returns both actual net delta and current total land value at the given world position.
        /// </summary>
        public void GetActualCellDeltaAndTotal(float3 worldPos, out float actualDelta, out float totalLandValue)
        {
            actualDelta = 0f;
            totalLandValue = 0f;
            if (!HasState || !m_HasActiveCellState)
            {
                return;
            }

            int idx = LandValueSystem.GetCellIndex(worldPos);
            if (idx >= 0 && idx < m_ActualAppliedDelta.Length)
            {
                actualDelta = m_ActualAppliedDelta[idx];
                NativeArray<LandValueCell> map = m_LandValueSystem.GetMap(true, out JobHandle deps);
                deps.Complete();
                if (idx < map.Length)
                {
                    totalLandValue = map[idx].m_LandValue;
                }
                m_LandValueSystem.AddReader(Dependency);
            }
        }

        public override int GetUpdateInterval(SystemUpdatePhase phase)
        {
            return 262144 / LandValueSystem.kUpdatesPerDay;
        }

        protected override void OnUpdate()
        {
            var settings = Mod.Settings;
            bool globalEnabled = settings == null || settings.GlobalEnabled;
            float cutoff = settings != null ? settings.GaussianCutoffSigma : 3.0f;
            bool affectRoads = settings == null || settings.AffectRoadLandValue;
            LandValueMode mode = settings != null ? settings.ValueMode : LandValueMode.Offset;
            float transitionRate = settings != null ? math.clamp(settings.TransitionRate, 0.02f, 1.0f) : 0.15f;

            var polygons = new NativeList<DistrictPolygonSnapshot>(Allocator.Temp);
            var vertices = new NativeList<float2>(Allocator.Temp);

            bool hasAnyActivePolicy = false;
            if (m_PolicySystem != null && !m_DistrictQuery.IsEmptyIgnoreFilter)
            {
                var entities = m_DistrictQuery.ToEntityArray(Allocator.Temp);
                for (int i = 0; i < entities.Length; i++)
                {
                    Entity entity = entities[i];
                    var policies = EntityManager.GetBuffer<Policy>(entity);
                    if (!m_PolicySystem.TryGetDistrictPolicyValues(policies, out float lv, out float sigma))
                    {
                        continue;
                    }

                    // Keep city-mode header alive even if GlobalEnabled is temporarily toggled off
                    hasAnyActivePolicy = true;

                    if (!globalEnabled)
                    {
                        continue;
                    }

                    // In Offset mode, a 0 slider has zero effect and should not touch cells or roads
                    if (mode == LandValueMode.Offset && math.abs(lv) < 0.01f)
                    {
                        continue;
                    }

                    var nodes = EntityManager.GetBuffer<Game.Areas.Node>(entity);
                    if (nodes.Length < 3)
                    {
                        continue;
                    }

                    var geom = EntityManager.GetComponentData<Geometry>(entity);
                    float maxDist = math.max(sigma, 1f) * cutoff;

                    int start = vertices.Length;
                    for (int n = 0; n < nodes.Length; n++)
                    {
                        float3 pos = nodes[n].m_Position;
                        vertices.Add(new float2(pos.x, pos.z));
                    }

                    polygons.Add(new DistrictPolygonSnapshot
                    {
                        VertexStart = start,
                        VertexCount = nodes.Length,
                        BoundsMin = new float2(geom.m_Bounds.min.x - maxDist, geom.m_Bounds.min.z - maxDist),
                        BoundsMax = new float2(geom.m_Bounds.max.x + maxDist, geom.m_Bounds.max.z + maxDist),
                        LandValue = mode == LandValueMode.Target ? math.max(0f, lv) : lv,
                        SigmaMeters = sigma
                    });
                }
                entities.Dispose();
            }

            // Fast-path early exit: zero active policies and zero pending rollback state -> zero overhead!
            if (polygons.Length == 0 && !m_HasActiveCellState && m_RoadStateQuery.IsEmptyIgnoreFilter)
            {
                if (m_RoadFieldCache.Count != 0) ResetRoadCache();
                SyncStateToSaveEntity(mode, hasAnyActivePolicy);
                polygons.Dispose();
                vertices.Dispose();
                return;
            }

            NativeArray<float2> vertexArray = vertices.AsArray();

            // Build 64x64 spatial tile candidate index over active district expanded AABBs (O(1) tile lookup for cells & roads)
            int totalTiles = kTileDim * kTileDim;

            var tileCounts = new NativeArray<int>(totalTiles, Allocator.Temp);
            var tileOffsets = new NativeArray<int>(totalTiles, Allocator.Temp);
            var tileCandidates = new NativeList<int>(polygons.Length * 16, Allocator.Temp);

            if (polygons.Length > 0)
            {
                BuildSpatialTileIndex(polygons, kTileDim, kHalfMap, kInvTileSize, tileCounts, tileOffsets, tileCandidates);
            }
            NativeArray<int> tileCandidateArray = tileCandidates.AsArray();
            var tileSignatures = new NativeArray<ulong>(totalTiles, Allocator.Temp);
            if (polygons.Length != 0)
                BuildTileSignatures(mode, cutoff, polygons, vertexArray, tileCounts, tileOffsets, tileCandidateArray, tileSignatures);

            // 1. Update 128x128 LandValueCell grid with single-stage smoothing & exact actual delta tracking
            if (polygons.Length > 0 || m_HasActiveCellState)
            {
                NativeArray<LandValueCell> map = m_LandValueSystem.GetMap(false, out JobHandle deps);
                deps.Complete();

                int cellCount = math.min(map.Length, m_SmoothedRequestedDelta.Length);
                bool anyCellActive = false;

                for (int i = 0; i < cellCount; i++)
                {
                    float prevRequested = m_SmoothedRequestedDelta[i];
                    float desiredDelta = 0f;

                    if (polygons.Length > 0)
                    {
                        float3 center3 = LandValueSystem.GetCellCenter(i);
                        float2 p = new float2(center3.x, center3.z);
                        int tileIdx = GetTileIndex(p);
                        if (tileCounts[tileIdx] > 0)
                        {
                            CachedRoadField field = m_CellFieldCache[i];
                            if (!Matches(field, p, tileSignatures[tileIdx]))
                            {
                                field = EvaluateRawFieldFromCandidates(p, mode, polygons, vertexArray, cutoff,
                                    tileOffsets[tileIdx], tileCounts[tileIdx], tileCandidateArray);
                                field.TileSignature = tileSignatures[tileIdx];
                                m_CellFieldCache[i] = field;
                            }
                            desiredDelta = ComputeDesiredDeltaFromField(field, map[i].m_LandValue, mode);
                        }
                    }

                    if (desiredDelta == 0f && math.abs(prevRequested) < 0.01f)
                    {
                        m_SmoothedRequestedDelta[i] = 0f;
                        m_ActualAppliedDelta[i] = 0f;
                        continue;
                    }

                    float nextRequested = math.lerp(prevRequested, desiredDelta, transitionRate);
                    if (desiredDelta == 0f && math.abs(nextRequested) < 0.01f)
                    {
                        nextRequested = 0f;
                    }

                    float vanillaValue = map[i].m_LandValue;
                    float finalValue = math.max(0f, vanillaValue + nextRequested);
                    float actualDelta = finalValue - vanillaValue;

                    LandValueCell cell = map[i];
                    cell.m_LandValue = finalValue;
                    map[i] = cell;

                    m_SmoothedRequestedDelta[i] = nextRequested;
                    m_ActualAppliedDelta[i] = actualDelta;

                    if (nextRequested != 0f || actualDelta != 0f)
                    {
                        anyCellActive = true;
                    }
                }

                m_HasActiveCellState = anyCellActive;
                m_LandValueSystem.AddWriter(Dependency);
            }

            if ((!affectRoads || polygons.Length == 0) && m_RoadFieldCache.Count != 0)
                ResetRoadCache();

            // 2. Independently update road Game.Net.LandValue edges using O(1) steady-state cache + 64x64 spatial tile index (ECB batched)
            if (affectRoads && polygons.Length > 0 && !m_RoadLandValueQuery.IsEmptyIgnoreFilter)
            {
                SweepRoadCache(tileCounts);
                var ecb = new EntityCommandBuffer(Allocator.Temp);
                var roadEntities = m_RoadLandValueQuery.ToEntityArray(Allocator.Temp);
                for (int r = 0; r < roadEntities.Length; r++)
                {
                    Entity road = roadEntities[r];

                    Curve curve = EntityManager.GetComponentData<Curve>(road);
                    float3 mid = MathUtils.Position(curve.m_Bezier, 0.5f);
                    float2 p = new float2(mid.x, mid.z);
                    int tileIdx = GetTileIndex(p);
                    CachedRoadField field = default;
                    if (tileCounts[tileIdx] != 0)
                    {
                        ulong signature = tileSignatures[tileIdx];
                        bool known = m_RoadFieldCache.TryGetValue(road, out field);
                        bool cacheHit = known && Matches(field, p, signature);
                        if (!cacheHit)
                        {
                            field = EvaluateRawFieldFromCandidates(p, mode, polygons, vertexArray, cutoff,
                                tileOffsets[tileIdx], tileCounts[tileIdx], tileCandidateArray);
                            field.TileSignature = signature;
                            if (known || m_RoadFieldCache.Count < kMaxRoadCacheEntries)
                            {
                                m_RoadFieldCache[road] = field;
                                if (!known) m_CachedRoadKeys.Add(road);
                            }
                        }
                    }

                    bool hasFieldEffect = mode == LandValueMode.Offset
                        ? math.abs(field.OffsetSum) > 0.0001f
                        : field.TargetWeightSum > 1e-5f;
                    bool hasState = EntityManager.HasComponent<RoadLandValueState>(road);
                    if (!hasFieldEffect && !hasState)
                    {
                        continue;
                    }

                    float prevRequested = hasState ? EntityManager.GetComponentData<RoadLandValueState>(road).m_SmoothedRequestedDelta : 0f;
                    Game.Net.LandValue roadLv = EntityManager.GetComponentData<Game.Net.LandValue>(road);
                    float vanillaRoadLv = roadLv.m_LandValue;
                    float desiredDelta = ComputeDesiredDeltaFromField(field, vanillaRoadLv, mode);

                    if (desiredDelta == 0f && math.abs(prevRequested) < 0.01f)
                    {
                        if (hasState)
                        {
                            ecb.RemoveComponent<RoadLandValueState>(road);
                        }
                        continue;
                    }

                    float nextRequested = math.lerp(prevRequested, desiredDelta, transitionRate);
                    if (desiredDelta == 0f && math.abs(nextRequested) < 0.01f)
                    {
                        nextRequested = 0f;
                    }

                    float finalRoadLv = math.max(0f, vanillaRoadLv + nextRequested);
                    float actualDelta = finalRoadLv - vanillaRoadLv;

                    roadLv.m_LandValue = finalRoadLv;
                    EntityManager.SetComponentData(road, roadLv);

                    if (nextRequested == 0f && actualDelta == 0f)
                    {
                        if (hasState)
                        {
                            ecb.RemoveComponent<RoadLandValueState>(road);
                        }
                    }
                    else
                    {
                        var newState = new RoadLandValueState
                        {
                            m_SmoothedRequestedDelta = nextRequested,
                            m_ActualAppliedDelta = actualDelta
                        };
                        if (hasState)
                        {
                            EntityManager.SetComponentData(road, newState);
                        }
                        else
                        {
                            ecb.AddComponent(road, newState);
                        }
                    }
                }
                roadEntities.Dispose();
                ecb.Playback(EntityManager);
                ecb.Dispose();
            }
            else if (!m_RoadStateQuery.IsEmptyIgnoreFilter)
            {
                var ecb = new EntityCommandBuffer(Allocator.Temp);
                var roadEntities = m_RoadStateQuery.ToEntityArray(Allocator.Temp);
                for (int r = 0; r < roadEntities.Length; r++)
                {
                    Entity road = roadEntities[r];
                    var state = EntityManager.GetComponentData<RoadLandValueState>(road);
                    float nextRequested = math.lerp(state.m_SmoothedRequestedDelta, 0f, transitionRate);
                    if (math.abs(nextRequested) < 0.01f)
                    {
                        ecb.RemoveComponent<RoadLandValueState>(road);
                        continue;
                    }

                    Game.Net.LandValue roadLv = EntityManager.GetComponentData<Game.Net.LandValue>(road);
                    float vanillaRoadLv = roadLv.m_LandValue;
                    float finalRoadLv = math.max(0f, vanillaRoadLv + nextRequested);
                    float actualDelta = finalRoadLv - vanillaRoadLv;

                    roadLv.m_LandValue = finalRoadLv;
                    EntityManager.SetComponentData(road, roadLv);

                    state.m_SmoothedRequestedDelta = nextRequested;
                    state.m_ActualAppliedDelta = actualDelta;
                    EntityManager.SetComponentData(road, state);
                }
                roadEntities.Dispose();
                ecb.Playback(EntityManager);
                ecb.Dispose();
            }

            SyncStateToSaveEntity(mode, hasAnyActivePolicy);

            tileSignatures.Dispose();
            tileCounts.Dispose();
            tileOffsets.Dispose();
            tileCandidates.Dispose();
            polygons.Dispose();
            vertices.Dispose();
        }

        private void ResetRoadCache()
        {
            m_RoadFieldCache.Clear();
            m_CachedRoadKeys.Clear();
            m_SweepCursor = 0;
        }

        // Bound the work even after a large demolition. The key list has exactly one entry per
        // cached road. Touch only a slice per pass, and recycle slots faster under pressure.
        private void SweepRoadCache(NativeArray<int> tileCounts)
        {
            int budget = math.min(m_CachedRoadKeys.Length,
                m_CachedRoadKeys.Length >= kMaxRoadCacheEntries * 3 / 4 ? 4096 : math.min(512, 1 + m_CachedRoadKeys.Length / 64));
            for (int i = 0; i < budget && m_CachedRoadKeys.Length > 0; i++)
            {
                if (m_SweepCursor >= m_CachedRoadKeys.Length) m_SweepCursor = 0;
                Entity key = m_CachedRoadKeys[m_SweepCursor];
                if (EntityManager.HasComponent<Curve>(key) && EntityManager.HasComponent<Game.Net.LandValue>(key) &&
                    !EntityManager.HasComponent<Deleted>(key) && !EntityManager.HasComponent<Temp>(key))
                {
                    Curve curve = EntityManager.GetComponentData<Curve>(key);
                    float3 mid = MathUtils.Position(curve.m_Bezier, 0.5f);
                    if (tileCounts[GetTileIndex(new float2(mid.x, mid.z))] != 0)
                    {
                        m_SweepCursor++;
                        continue;
                    }
                }
                m_RoadFieldCache.Remove(key);
                m_CachedRoadKeys.RemoveAtSwapBack(m_SweepCursor);
            }
        }

        private static int GetTileIndex(float2 p)
        {
            int x = math.clamp((int)math.floor((p.x + kHalfMap) * kInvTileSize), 0, kTileDim - 1);
            int y = math.clamp((int)math.floor((p.y + kHalfMap) * kInvTileSize), 0, kTileDim - 1);
            return y * kTileDim + x;
        }

        private static void BuildSpatialTileIndex(
            NativeList<DistrictPolygonSnapshot> polygons,
            int tileDim,
            float halfMap,
            float invTileSize,
            NativeArray<int> tileCounts,
            NativeArray<int> tileOffsets,
            NativeList<int> tileCandidates)
        {
            int totalTiles = tileDim * tileDim;

            // Pass 1: count candidate districts per tile
            for (int d = 0; d < polygons.Length; d++)
            {
                DistrictPolygonSnapshot poly = polygons[d];
                int minX = math.clamp((int)math.floor((poly.BoundsMin.x + halfMap) * invTileSize), 0, tileDim - 1);
                int maxX = math.clamp((int)math.floor((poly.BoundsMax.x + halfMap) * invTileSize), 0, tileDim - 1);
                int minY = math.clamp((int)math.floor((poly.BoundsMin.y + halfMap) * invTileSize), 0, tileDim - 1);
                int maxY = math.clamp((int)math.floor((poly.BoundsMax.y + halfMap) * invTileSize), 0, tileDim - 1);

                for (int y = minY; y <= maxY; y++)
                {
                    int row = y * tileDim;
                    for (int x = minX; x <= maxX; x++)
                    {
                        tileCounts[row + x]++;
                    }
                }
            }

            // Prefix sum to compute CSR offsets
            int running = 0;
            for (int t = 0; t < totalTiles; t++)
            {
                tileOffsets[t] = running;
                running += tileCounts[t];
            }

            tileCandidates.ResizeUninitialized(running);
            var writeCursors = new NativeArray<int>(tileOffsets, Allocator.Temp);

            // Pass 2: populate flat candidate array
            for (int d = 0; d < polygons.Length; d++)
            {
                DistrictPolygonSnapshot poly = polygons[d];
                int minX = math.clamp((int)math.floor((poly.BoundsMin.x + halfMap) * invTileSize), 0, tileDim - 1);
                int maxX = math.clamp((int)math.floor((poly.BoundsMax.x + halfMap) * invTileSize), 0, tileDim - 1);
                int minY = math.clamp((int)math.floor((poly.BoundsMin.y + halfMap) * invTileSize), 0, tileDim - 1);
                int maxY = math.clamp((int)math.floor((poly.BoundsMax.y + halfMap) * invTileSize), 0, tileDim - 1);

                for (int y = minY; y <= maxY; y++)
                {
                    int row = y * tileDim;
                    for (int x = minX; x <= maxX; x++)
                    {
                        int t = row + x;
                        int pos = writeCursors[t];
                        tileCandidates[pos] = d;
                        writeCursors[t] = pos + 1;
                    }
                }
            }

            writeCursors.Dispose();
        }

        private static float EvaluateDesiredDeltaTiled(
            float2 p,
            float vanillaValue,
            LandValueMode mode,
            NativeList<DistrictPolygonSnapshot> polygons,
            NativeArray<float2> vertexArray,
            float cutoff,
            int tileDim,
            float halfMap,
            float invTileSize,
            NativeArray<int> tileCounts,
            NativeArray<int> tileOffsets,
            NativeArray<int> tileCandidates)
        {
            int tx = math.clamp((int)math.floor((p.x + halfMap) * invTileSize), 0, tileDim - 1);
            int ty = math.clamp((int)math.floor((p.y + halfMap) * invTileSize), 0, tileDim - 1);
            int tileIdx = ty * tileDim + tx;
            int count = tileCounts[tileIdx];
            if (count == 0)
            {
                return 0f;
            }
            return EvaluateDesiredDeltaFromCandidates(
                p, vanillaValue, mode, polygons, vertexArray, cutoff,
                tileOffsets[tileIdx], count, tileCandidates);
        }

        private static bool Matches(CachedRoadField field, float2 point, ulong signature)
        {
            // The cutoff is discontinuous. Even a sub-centimetre move may cross it.
            return signature != 0 && field.TileSignature == signature && math.all(field.MidPoint == point);
        }

        private static ulong Mix(ulong h, ulong value) => unchecked((h ^ value) * 1099511628211UL);

        // Only ordered candidates can change the raw field in a tile. Hash each polygon once,
        // using the exact float bits. VertexStart is a storage offset, not part of the geometry.
        private static void BuildTileSignatures(
            LandValueMode mode, float cutoff, NativeList<DistrictPolygonSnapshot> polygons,
            NativeArray<float2> vertices, NativeArray<int> counts, NativeArray<int> offsets,
            NativeArray<int> candidates, NativeArray<ulong> signatures)
        {
            var hashes = new NativeArray<ulong>(polygons.Length, Allocator.Temp);
            ulong seed = Mix(Mix(14695981039346656037UL, (byte)mode), math.asuint(cutoff));
            for (int d = 0; d < polygons.Length; d++)
            {
                DistrictPolygonSnapshot poly = polygons[d];
                ulong h = Mix(seed, (uint)poly.VertexCount);
                h = Mix(Mix(h, math.asuint(poly.LandValue)), math.asuint(poly.SigmaMeters));
                h = Mix(Mix(h, math.asuint(poly.BoundsMin.x)), math.asuint(poly.BoundsMin.y));
                h = Mix(Mix(h, math.asuint(poly.BoundsMax.x)), math.asuint(poly.BoundsMax.y));
                for (int v = 0; v < poly.VertexCount; v++)
                {
                    float2 point = vertices[poly.VertexStart + v];
                    h = Mix(Mix(h, math.asuint(point.x)), math.asuint(point.y));
                }
                hashes[d] = h;
            }

            for (int t = 0; t < counts.Length; t++)
            {
                int count = counts[t];
                if (count == 0) continue;
                ulong h = Mix(14695981039346656037UL, (uint)count);
                for (int c = 0; c < count; c++)
                    h = Mix(h, hashes[candidates[offsets[t] + c]]);
                signatures[t] = h == 0 ? 1UL : h;
            }
            hashes.Dispose();
        }

        private static CachedRoadField EvaluateRawFieldFromCandidates(
            float2 p,
            LandValueMode mode,
            NativeList<DistrictPolygonSnapshot> polygons,
            NativeArray<float2> vertexArray,
            float cutoff,
            int startOffset,
            int candidateCount,
            NativeArray<int> tileCandidates)
        {
            var result = new CachedRoadField { MidPoint = p };

            for (int c = 0; c < candidateCount; c++)
            {
                DistrictPolygonSnapshot poly = polygons[tileCandidates[startOffset + c]];
                if (p.x < poly.BoundsMin.x || p.x > poly.BoundsMax.x ||
                    p.y < poly.BoundsMin.y || p.y > poly.BoundsMax.y)
                {
                    continue;
                }

                float distSq = PolygonGaussianMath.DistanceSqToPolygon(p, vertexArray, poly.VertexStart, poly.VertexCount);
                float w = PolygonGaussianMath.EvaluateGaussianWeight(distSq, poly.SigmaMeters, cutoff);
                if (w <= 0.0005f)
                {
                    continue;
                }

                if (mode == LandValueMode.Offset)
                {
                    result.OffsetSum += w * poly.LandValue;
                }
                else
                {
                    result.TargetWeightedSum += w * poly.LandValue;
                    result.TargetWeightSum += w;
                    if (w > result.MaxTargetWeight)
                    {
                        result.MaxTargetWeight = w;
                    }
                }
            }

            return result;
        }

        private static float ComputeDesiredDeltaFromField(CachedRoadField field, float vanillaValue, LandValueMode mode)
        {
            if (mode == LandValueMode.Offset)
            {
                return field.OffsetSum;
            }

            if (field.TargetWeightSum <= 1e-5f)
            {
                return 0f;
            }

            float avgTarget = field.TargetWeightedSum / field.TargetWeightSum;
            float blended = math.lerp(vanillaValue, avgTarget, math.saturate(field.MaxTargetWeight));
            return blended - vanillaValue;
        }

        private static float EvaluateDesiredDeltaFromCandidates(
            float2 p,
            float vanillaValue,
            LandValueMode mode,
            NativeList<DistrictPolygonSnapshot> polygons,
            NativeArray<float2> vertexArray,
            float cutoff,
            int startOffset,
            int candidateCount,
            NativeArray<int> tileCandidates)
        {
            CachedRoadField field = EvaluateRawFieldFromCandidates(
                p, mode, polygons, vertexArray, cutoff, startOffset, candidateCount, tileCandidates);
            return ComputeDesiredDeltaFromField(field, vanillaValue, mode);
        }
    }
}
