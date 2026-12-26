using Colossal.Mathematics;
using Game;
using Game.Areas;
using Game.Policies;
using Game.Rendering;
using Game.UI.InGame;
using LandValueCustomize.Components;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LandValueCustomize.Systems
{
    /// <summary>
    /// Renders an in-world accent-colored Gaussian radiation range overlay (core border + rounded 1σ / 2σ / cutoff rings)
    /// whenever a District with the Land Value policy active is selected.
    /// Caches expanded contour segments across frames to avoid per-frame allocations,
    /// rounds convex corners to true radial distance, deduplicates 2σ vs cutoff rings,
    /// and colors accurately by net rise/fall even in Target mode.
    /// </summary>
    public partial class LandValueOverlaySystem : GameSystemBase
    {
        private struct CachedSegment
        {
            public Line3.Segment Segment;
            public Color Color;
            public float Width;
            public bool Dashed;
        }

        private OverlayRenderSystem m_OverlayRenderSystem;
        private SelectedInfoUISystem m_SelectedInfoUISystem;
        private LandValuePolicySystem m_PolicySystem;
        private LandValueCustomizeSystem m_CustomizeSystem;

        private NativeList<CachedSegment> m_CachedSegments;
        private Entity m_CachedEntity;
        private int m_CachedNodeCount;
        private uint m_CachedGeometryHash;
        private float m_CachedLandValue;
        private float m_CachedSigma;
        private float m_CachedCutoff;
        private int m_CachedMode;
        private int m_CachedColorSign;
        private int m_CachedColorIntensityBucket;

        protected override void OnCreate()
        {
            base.OnCreate();
            m_OverlayRenderSystem = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
            m_SelectedInfoUISystem = World.GetOrCreateSystemManaged<SelectedInfoUISystem>();
            m_PolicySystem = World.GetOrCreateSystemManaged<LandValuePolicySystem>();
            m_CustomizeSystem = World.GetOrCreateSystemManaged<LandValueCustomizeSystem>();
            m_CachedSegments = new NativeList<CachedSegment>(256, Allocator.Persistent);
        }

        protected override void OnDestroy()
        {
            if (m_CachedSegments.IsCreated)
            {
                m_CachedSegments.Dispose();
            }
            base.OnDestroy();
        }

        protected override void OnUpdate()
        {
            var settings = Mod.Settings;
            if (settings != null && (!settings.GlobalEnabled || !settings.ShowRangeHighlight))
            {
                return;
            }

            if (m_SelectedInfoUISystem == null || m_PolicySystem == null || m_OverlayRenderSystem == null)
            {
                return;
            }

            Entity selected = m_SelectedInfoUISystem.selectedEntity;
            if (selected == Entity.Null ||
                !EntityManager.HasComponent<District>(selected) ||
                !EntityManager.HasBuffer<Policy>(selected) ||
                !EntityManager.HasBuffer<Game.Areas.Node>(selected))
            {
                m_CachedEntity = Entity.Null;
                return;
            }

            var policies = EntityManager.GetBuffer<Policy>(selected);
            if (!m_PolicySystem.TryGetDistrictPolicyValues(policies, out float landValue, out float sigma))
            {
                m_CachedEntity = Entity.Null;
                return;
            }

            var nodes = EntityManager.GetBuffer<Game.Areas.Node>(selected);
            int count = nodes.Length;
            if (count < 3)
            {
                return;
            }

            LandValueMode mode = settings != null ? settings.ValueMode : LandValueMode.Offset;
            float cutoff = settings != null ? math.clamp(settings.GaussianCutoffSigma, 1.5f, 4.0f) : 3.0f;

            // Determine visual direction sign (+1 rise, -1 fall, 0 neutral) accurately in both Offset and Target modes
            int colorSign;
            float colorIntensity;
            if (mode == LandValueMode.Offset)
            {
                if (math.abs(landValue) < 0.5f)
                {
                    colorSign = 0;
                    colorIntensity = 0f;
                }
                else if (landValue > 0f)
                {
                    colorSign = 1;
                    colorIntensity = math.saturate(landValue / 600f);
                }
                else
                {
                    colorSign = -1;
                    colorIntensity = math.saturate(-landValue / 400f);
                }
            }
            else
            {
                float netDelta = 0f;
                if (m_CustomizeSystem != null && EntityManager.HasComponent<Geometry>(selected))
                {
                    float3 center = EntityManager.GetComponentData<Geometry>(selected).m_CenterPosition;
                    netDelta = m_CustomizeSystem.GetActualCellDelta(center);
                }

                if (math.abs(netDelta) < 1.0f)
                {
                    colorSign = 0;
                    colorIntensity = 0f;
                }
                else if (netDelta > 0f)
                {
                    colorSign = 1;
                    colorIntensity = math.saturate(netDelta / 600f);
                }
                else
                {
                    colorSign = -1;
                    colorIntensity = math.saturate(-netDelta / 400f);
                }
            }

            // Hash ALL vertices so moving any vertex (not just nodes[0]) immediately invalidates the cache
            uint geomHash = 2166136261u;
            for (int i = 0; i < count; i++)
            {
                float3 pos = nodes[i].m_Position;
                geomHash = (geomHash ^ math.asuint(pos.x)) * 16777619u;
                geomHash = (geomHash ^ math.asuint(pos.z)) * 16777619u;
            }
            int intensityBucket = (int)math.round(colorIntensity * 100f);

            bool cacheValid =
                selected == m_CachedEntity &&
                count == m_CachedNodeCount &&
                geomHash == m_CachedGeometryHash &&
                math.abs(landValue - m_CachedLandValue) < 0.01f &&
                math.abs(sigma - m_CachedSigma) < 0.01f &&
                math.abs(cutoff - m_CachedCutoff) < 0.01f &&
                (int)mode == m_CachedMode &&
                colorSign == m_CachedColorSign &&
                intensityBucket == m_CachedColorIntensityBucket;

            if (!cacheValid)
            {
                RebuildCache(nodes, sigma, cutoff, colorSign, colorIntensity);
                m_CachedEntity = selected;
                m_CachedNodeCount = count;
                m_CachedGeometryHash = geomHash;
                m_CachedLandValue = landValue;
                m_CachedSigma = sigma;
                m_CachedCutoff = cutoff;
                m_CachedMode = (int)mode;
                m_CachedColorSign = colorSign;
                m_CachedColorIntensityBucket = intensityBucket;
            }

            if (m_CachedSegments.Length == 0)
            {
                return;
            }

            OverlayRenderSystem.Buffer buffer = m_OverlayRenderSystem.GetBuffer(out JobHandle deps);
            deps.Complete();

            for (int i = 0; i < m_CachedSegments.Length; i++)
            {
                CachedSegment item = m_CachedSegments[i];
                Color outline = new Color(item.Color.r, item.Color.g, item.Color.b, math.min(1f, item.Color.a * 1.15f));
                if (item.Dashed)
                {
                    buffer.DrawDashedLine(
                        outline,
                        item.Color,
                        0f,
                        OverlayRenderSystem.StyleFlags.Projected,
                        item.Segment,
                        item.Width,
                        item.Width * 3.5f,
                        item.Width * 2.5f);
                }
                else
                {
                    buffer.DrawLine(
                        outline,
                        item.Color,
                        0f,
                        OverlayRenderSystem.StyleFlags.Projected,
                        item.Segment,
                        item.Width,
                        new float2(1f, 1f));
                }
            }

            m_OverlayRenderSystem.AddBufferWriter(Dependency);
        }

        private void RebuildCache(
            DynamicBuffer<Game.Areas.Node> nodes,
            float sigma,
            float cutoff,
            int colorSign,
            float colorIntensity)
        {
            m_CachedSegments.Clear();

            int count = nodes.Length;
            float signedArea2 = 0f;
            for (int i = 0; i < count; i++)
            {
                float3 a = nodes[i].m_Position;
                float3 b = nodes[(i + 1) % count].m_Position;
                signedArea2 += (a.x * b.z - b.x * a.z);
            }
            float normalSign = signedArea2 >= 0f ? 1f : -1f;

            Color baseColor;
            if (colorSign > 0)
            {
                baseColor = Color.Lerp(new Color(0.30f, 0.90f, 0.55f, 1f), new Color(1.00f, 0.68f, 0.14f, 1f), colorIntensity);
            }
            else if (colorSign < 0)
            {
                baseColor = Color.Lerp(new Color(0.32f, 0.78f, 1.00f, 1f), new Color(0.20f, 0.45f, 1.00f, 1f), colorIntensity);
            }
            else
            {
                // Neutral soft silver-teal when net delta is ~0
                baseColor = new Color(0.75f, 0.88f, 0.92f, 1f);
            }

            // Core polygon border (d = 0, w = 100%)
            AppendRoundedOffsetPolygon(nodes, normalSign, 0f, WithAlpha(baseColor, 0.92f), 5.5f, false);

            // 1σ ring (w ≈ 60.7%)
            AppendRoundedOffsetPolygon(nodes, normalSign, sigma * 1.0f, WithAlpha(baseColor, 0.68f), 4.5f, false);

            // 2σ ring (w ≈ 13.5%) — only draw separately if cutoff is meaningfully larger than 2σ
            if (cutoff > 2.15f)
            {
                AppendRoundedOffsetPolygon(nodes, normalSign, sigma * 2.0f, WithAlpha(baseColor, 0.42f), 3.2f, true);
            }

            // Outer cutoff ring (e.g. 3σ — fade-out boundary)
            AppendRoundedOffsetPolygon(nodes, normalSign, sigma * cutoff, WithAlpha(baseColor, 0.24f), 2.4f, true);
        }

        private static Color WithAlpha(Color c, float alpha)
        {
            return new Color(c.r, c.g, c.b, alpha);
        }

        /// <summary>
        /// Builds an outward-offset polygon contour using rounded circular arcs at convex corners
        /// so right-angle corners remain at true radial distance R instead of 1.414*R miter spikes.
        /// </summary>
        private void AppendRoundedOffsetPolygon(
            DynamicBuffer<Game.Areas.Node> nodes,
            float normalSign,
            float expandDist,
            Color color,
            float width,
            bool dashed)
        {
            int count = nodes.Length;
            if (expandDist <= 0.01f)
            {
                for (int i = 0; i < count; i++)
                {
                    m_CachedSegments.Add(new CachedSegment
                    {
                        Segment = new Line3.Segment(nodes[i].m_Position, nodes[(i + 1) % count].m_Position),
                        Color = color,
                        Width = width,
                        Dashed = dashed
                    });
                }
                return;
            }

            var ringPoints = new NativeList<float3>(count * 4, Allocator.Temp);

            for (int i = 0; i < count; i++)
            {
                float3 prev = nodes[(i - 1 + count) % count].m_Position;
                float3 curr = nodes[i].m_Position;
                float3 next = nodes[(i + 1) % count].m_Position;

                float2 e1 = math.normalizesafe(new float2(curr.x - prev.x, curr.z - prev.z));
                float2 e2 = math.normalizesafe(new float2(next.x - curr.x, next.z - curr.z));

                float2 n1 = new float2(e1.y * normalSign, -e1.x * normalSign);
                float2 n2 = new float2(e2.y * normalSign, -e2.x * normalSign);

                float dot = math.clamp(math.dot(n1, n2), -1f, 1f);
                // Cross product sign determines whether this corner is convex (outward) or reflex (inward)
                float turn = (e1.x * e2.y - e1.y * e2.x) * normalSign;

                if (turn > 0.05f && dot < 0.96f)
                {
                    // Convex corner: insert rounded arc points at exact distance expandDist from curr
                    float angle = math.acos(dot);
                    int steps = math.clamp((int)math.ceil(angle / 0.55f), 2, 5);
                    for (int s = 0; s <= steps; s++)
                    {
                        float t = (float)s / steps;
                        float2 dir = math.normalizesafe(math.lerp(n1, n2, t), n1);
                        ringPoints.Add(new float3(curr.x + dir.x * expandDist, curr.y, curr.z + dir.y * expandDist));
                    }
                }
                else
                {
                    // Reflex or nearly straight corner: clamped miter
                    float2 miter = math.normalizesafe(n1 + n2, n1);
                    float denom = math.max(math.dot(miter, n1), 0.5f);
                    float offsetLen = math.min(expandDist / denom, expandDist * 1.5f);
                    ringPoints.Add(new float3(curr.x + miter.x * offsetLen, curr.y, curr.z + miter.y * offsetLen));
                }
            }

            for (int i = 0; i < ringPoints.Length; i++)
            {
                float3 a = ringPoints[i];
                float3 b = ringPoints[(i + 1) % ringPoints.Length];
                if (math.lengthsq(b - a) > 0.25f)
                {
                    m_CachedSegments.Add(new CachedSegment
                    {
                        Segment = new Line3.Segment(a, b),
                        Color = color,
                        Width = width,
                        Dashed = dashed
                    });
                }
            }

            ringPoints.Dispose();
        }
    }
}
