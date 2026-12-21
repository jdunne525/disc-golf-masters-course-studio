using System.Collections.Generic;
using System.Numerics;

namespace DgmCustomCourses;

// Pure geometry: no Unity or IL2CPP calls, so the sweep can be checked in
// isolation and never invokes the game's native foliage classifier.
internal static class ImportedFoliageGeometry
{
    internal static bool TryEnterEllipsoid(Vector3 from, Vector3 to, Vector3 center, Vector3 radii, out float entry)
    {
        entry = 0f;
        if (radii.X <= 0 || radii.Y <= 0 || radii.Z <= 0) return false;
        var start = (from - center) / radii;
        var delta = (to - from) / radii;
        var c = Vector3.Dot(start, start) - 1f;
        if (c <= 0f) return false; // Do not repeatedly slow a disc already inside.
        var a = Vector3.Dot(delta, delta);
        if (a < 1e-10f) return false;
        var b = Vector3.Dot(start, delta);
        var discriminant = b * b - a * c;
        if (discriminant < 0f) return false;
        var t = (-b - MathF.Sqrt(discriminant)) / a;
        if (t < 0f || t > 1f) return false;
        entry = t;
        return true;
    }

    // True when the point sits inside the ellipsoid. The game's sweep re-tests the disc against
    // the foliage every physics step while it is inside, so the imported approximation needs the
    // same "still inside" test to keep applying the drag instead of slowing once at entry.
    internal static bool ContainsEllipsoid(Vector3 point, Vector3 center, Vector3 radii)
    {
        if (radii.X <= 0 || radii.Y <= 0 || radii.Z <= 0) return false;
        var local = (point - center) / radii;
        return Vector3.Dot(local, local) <= 1f;
    }

    // Moller-Trumbore against a segment: the parameter t in [0,1] along from->to where the
    // segment crosses the triangle, or false when it misses or runs edge-on through the card.
    // Leaf cards are thin quads, so an edge-on graze is deliberately not a hit: the disc passes
    // between the visible leaves rather than through one.
    internal static bool SegmentTriangle(Vector3 from, Vector3 to, Vector3 a, Vector3 b, Vector3 c, out float t)
    {
        t = 0f;
        var direction = to - from;
        var edge1 = b - a;
        var edge2 = c - a;
        var h = Vector3.Cross(direction, edge2);
        var determinant = Vector3.Dot(edge1, h);
        if (MathF.Abs(determinant) < 1e-9f) return false;
        var inverse = 1f / determinant;
        var s = from - a;
        var u = Vector3.Dot(s, h) * inverse;
        if (u < 0f || u > 1f) return false;
        var q = Vector3.Cross(s, edge1);
        var v = Vector3.Dot(direction, q) * inverse;
        if (v < 0f || u + v > 1f) return false;
        var distance = Vector3.Dot(edge2, q) * inverse;
        if (distance < 0f || distance > 1f) return false;
        t = distance;
        return true;
    }
}

// A static bounding-volume hierarchy over one shared leaf-card mesh in the renderer's own local
// space, so a whole map's crowns cost one hierarchy per distinct prototype mesh instead of one
// per drawn tree. Pure numerics: the Unity-facing builder transforms the disc segment into the
// mesh's local space and queries this, and Tools/FoliageGeometryChecks exercises it offline.
internal sealed class CanopyBvh
{
    private const int MaxLeafTriangles = 4;

    private readonly float[] _vertices;
    private readonly int[] _triangles;

    // Node storage: bounds, left/right child indices (-1 for a leaf), and the triangle range.
    private readonly List<float[]> _nodeBoundsMin = new();
    private readonly List<float[]> _nodeBoundsMax = new();
    private readonly List<int> _nodeLeft = new();
    private readonly List<int> _nodeRight = new();
    private readonly List<int> _nodeTriangleStart = new();
    private readonly List<int> _nodeTriangleCount = new();
    private readonly int _root;

    internal CanopyBvh(float[] vertices, int[] triangles)
    {
        _vertices = vertices;
        _triangles = triangles;
        _root = triangles.Length >= 3 ? Build(0, triangles.Length / 3) : -1;
    }

    internal int TriangleCount => _triangles.Length / 3;
    internal bool HasGeometry => _root >= 0;

    private int Build(int triangleStart, int triangleCount)
    {
        var node = _nodeBoundsMin.Count;
        _nodeBoundsMin.Add(new float[3]);
        _nodeBoundsMax.Add(new float[3]);
        _nodeLeft.Add(-1);
        _nodeRight.Add(-1);
        _nodeTriangleStart.Add(triangleStart);
        _nodeTriangleCount.Add(triangleCount);

        var min = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
        var max = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);
        for (var i = triangleStart; i < triangleStart + triangleCount; i++)
            for (var k = 0; k < 3; k++)
            {
                var vertex = _triangles[i * 3 + k] * 3;
                if (vertex + 2 >= _vertices.Length) continue;
                min.X = MathF.Min(min.X, _vertices[vertex]);
                min.Y = MathF.Min(min.Y, _vertices[vertex + 1]);
                min.Z = MathF.Min(min.Z, _vertices[vertex + 2]);
                max.X = MathF.Max(max.X, _vertices[vertex]);
                max.Y = MathF.Max(max.Y, _vertices[vertex + 1]);
                max.Z = MathF.Max(max.Z, _vertices[vertex + 2]);
            }

        _nodeBoundsMin[node] = new[] { min.X, min.Y, min.Z };
        _nodeBoundsMax[node] = new[] { max.X, max.Y, max.Z };

        if (triangleCount <= MaxLeafTriangles) return node;

        // Split on the widest axis at the centroid midpoint.
        var extent = max - min;
        var axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : (extent.Y >= extent.Z ? 1 : 2);
        var midpoint = (Component(min, axis) + Component(max, axis)) * 0.5f;

        var leftCount = 0;
        for (var i = triangleStart; i < triangleStart + triangleCount; i++)
        {
            var centroid = TriangleCentroid(i);
            if (float.IsNaN(Component(centroid, axis)) || Component(centroid, axis) < midpoint) leftCount++;
        }
        if (leftCount == 0 || leftCount == triangleCount) return node; // Degenerate; keep as a leaf.

        var write = triangleStart;
        for (var i = triangleStart; i < triangleStart + triangleCount; i++)
        {
            var centroid = TriangleCentroid(i);
            if (!float.IsNaN(Component(centroid, axis)) && Component(centroid, axis) < midpoint)
            {
                if (write != i) SwapTriangles(i, write);
                write++;
            }
        }
        var split = write;

        var leftRoot = Build(triangleStart, split - triangleStart);
        var rightRoot = Build(split, triangleStart + triangleCount - split);
        _nodeLeft[node] = leftRoot;
        _nodeRight[node] = rightRoot;
        return node;
    }

    private static float Component(Vector3 value, int axis) =>
        axis == 0 ? value.X : (axis == 1 ? value.Y : value.Z);

    private Vector3 TriangleCentroid(int triangle)
    {
        var a = _triangles[triangle * 3] * 3;
        var b = _triangles[triangle * 3 + 1] * 3;
        var c = _triangles[triangle * 3 + 2] * 3;
        return new Vector3(
            (_vertices[a] + _vertices[b] + _vertices[c]) / 3f,
            (_vertices[a + 1] + _vertices[b + 1] + _vertices[c + 1]) / 3f,
            (_vertices[a + 2] + _vertices[b + 2] + _vertices[c + 2]) / 3f);
    }

    private void SwapTriangles(int i, int j)
    {
        for (var k = 0; k < 3; k++)
        {
            var index = i * 3 + k;
            var other = j * 3 + k;
            (_triangles[index], _triangles[other]) = (_triangles[other], _triangles[index]);
        }
    }

    // Nearest triangle crossing along the segment, in the hierarchy's own (local) space.
    // Returns the segment parameter t and the local hit point; false when nothing is crossed.
    internal bool TryNearestHit(Vector3 from, Vector3 to, out float t, out Vector3 point)
    {
        t = float.MaxValue;
        point = default;
        if (_root < 0) return false;

        // Depth-first, nearest-first with best-t pruning. The stack is bounded by tree depth.
        var stack = new Stack<int>();
        stack.Push(_root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!SegmentIntersectsNodeBounds(from, to, node)) continue;
            var left = _nodeLeft[node];
            if (left < 0)
            {
                var start = _nodeTriangleStart[node];
                var count = _nodeTriangleCount[node];
                for (var i = start; i < start + count; i++)
                {
                    var a = _triangles[i * 3] * 3;
                    var b = _triangles[i * 3 + 1] * 3;
                    var c = _triangles[i * 3 + 2] * 3;
                    if (a + 2 >= _vertices.Length || b + 2 >= _vertices.Length || c + 2 >= _vertices.Length) continue;
                    if (ImportedFoliageGeometry.SegmentTriangle(
                            from, to,
                            new Vector3(_vertices[a], _vertices[a + 1], _vertices[a + 2]),
                            new Vector3(_vertices[b], _vertices[b + 1], _vertices[b + 2]),
                            new Vector3(_vertices[c], _vertices[c + 1], _vertices[c + 2]),
                            out var hitT) && hitT < t)
                    {
                        t = hitT;
                        point = Vector3.Lerp(from, to, hitT);
                    }
                }
                continue;
            }

            // Visit the child whose bounds the segment reaches first (by segment midpoint
            // proximity) so the best-t prune bites early.
            var right = _nodeRight[node];
            if (right >= 0)
            {
                var leftDistance = NodeBoundsDistanceSquared(from, to, left);
                var rightDistance = NodeBoundsDistanceSquared(from, to, right);
                if (rightDistance < leftDistance) (left, right) = (right, left);
                stack.Push(right);
                stack.Push(left);
            }
            else
            {
                stack.Push(left);
            }
        }
        return t < float.MaxValue;
    }

    private bool SegmentIntersectsNodeBounds(Vector3 from, Vector3 to, int node)
    {
        var min = _nodeBoundsMin[node];
        var max = _nodeBoundsMax[node];
        var delta = to - from;
        var start = from;
        for (var axis = 0; axis < 3; axis++)
        {
            var d = Component(delta, axis);
            var s = Component(start, axis);
            if (MathF.Abs(d) < 1e-12f)
            {
                if (s < min[axis] || s > max[axis]) return false;
                continue;
            }
            var inv = 1f / d;
            var t0 = (min[axis] - s) * inv;
            var t1 = (max[axis] - s) * inv;
            if (t0 > t1) (t0, t1) = (t1, t0);
            // Overlap with [0,1].
            if (t1 < 0f || t0 > 1f) return false;
        }
        return true;
    }

    private float NodeBoundsDistanceSquared(Vector3 from, Vector3 to, int node)
    {
        var min = _nodeBoundsMin[node];
        var max = _nodeBoundsMax[node];
        var midpoint = to + (from - to) * 0.5f;
        var dx = MathF.Max(MathF.Max(min[0] - midpoint.X, midpoint.X - max[0]), 0f);
        var dy = MathF.Max(MathF.Max(min[1] - midpoint.Y, midpoint.Y - max[1]), 0f);
        var dz = MathF.Max(MathF.Max(min[2] - midpoint.Z, midpoint.Z - max[2]), 0f);
        return dx * dx + dy * dy + dz * dz;
    }
}