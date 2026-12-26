using Unity.Collections;
using Unity.Mathematics;

namespace LandValueCustomize.Math
{
    /// <summary>
    /// Burst-friendly 2D (XZ plane) polygon distance and Gaussian (normal distribution) falloff math.
    /// </summary>
    public static class PolygonGaussianMath
    {
        /// <summary>
        /// Ray-casting point-in-polygon test in XZ coordinates.
        /// </summary>
        public static bool IsPointInPolygon(float2 p, NativeArray<float2> vertices, int start, int count)
        {
            if (count < 3)
            {
                return false;
            }

            bool inside = false;
            int j = start + count - 1;
            for (int i = start; i < start + count; i++)
            {
                float2 vi = vertices[i];
                float2 vj = vertices[j];

                bool intersect = ((vi.y > p.y) != (vj.y > p.y)) &&
                                 (p.x < (vj.x - vi.x) * (p.y - vi.y) / (vj.y - vi.y + 1e-7f) + vi.x);
                if (intersect)
                {
                    inside = !inside;
                }

                j = i;
            }

            return inside;
        }

        /// <summary>
        /// Computes squared distance from point p to segment [a, b] in 2D.
        /// </summary>
        public static float DistanceSqToSegment(float2 p, float2 a, float2 b)
        {
            float2 ab = b - a;
            float2 ap = p - a;
            float abLenSq = math.dot(ab, ab);
            if (abLenSq <= 1e-6f)
            {
                return math.dot(ap, ap);
            }

            float t = math.saturate(math.dot(ap, ab) / abLenSq);
            float2 proj = a + ab * t;
            float2 diff = p - proj;
            return math.dot(diff, diff);
        }

        /// <summary>
        /// Returns 0 if point is inside the closed polygon; otherwise returns the squared Euclidean
        /// distance to the closest edge of the polygon boundary.
        /// </summary>
        public static float DistanceSqToPolygon(float2 p, NativeArray<float2> vertices, int start, int count)
        {
            if (count < 3)
            {
                return float.MaxValue;
            }

            if (IsPointInPolygon(p, vertices, start, count))
            {
                return 0f;
            }

            float minDistSq = float.MaxValue;
            int prev = start + count - 1;
            for (int i = start; i < start + count; i++)
            {
                float dSq = DistanceSqToSegment(p, vertices[prev], vertices[i]);
                if (dSq < minDistSq)
                {
                    minDistSq = dSq;
                }
                prev = i;
            }

            return minDistSq;
        }

        /// <summary>
        /// Evaluates the normalized Gaussian (normal distribution) radial weight:
        /// w(d) = exp(-d^2 / (2 * sigma^2)), equal to 1.0 inside the polygon (d = 0)
        /// and smoothly fading outward like a normal distribution bell tail.
        /// </summary>
        public static float EvaluateGaussianWeight(float distSq, float sigma, float cutoffMultiplier)
        {
            if (distSq <= 0f)
            {
                return 1f;
            }

            float safeSigma = math.max(sigma, 1f);
            float maxDist = safeSigma * math.max(cutoffMultiplier, 1f);
            if (distSq >= maxDist * maxDist)
            {
                return 0f;
            }

            float denom = 2f * safeSigma * safeSigma;
            return math.exp(-distSq / denom);
        }
    }
}
