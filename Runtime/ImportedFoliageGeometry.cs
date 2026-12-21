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
// Node storage is flat arrays - a 1.5-million-triangle map's foliage indexes in flat memory,
// not in per-node objects.
internal sealed class CanopyBvh
{
    private const int MaxLeafTriangles = 4;
    private const int InitialNodeCapacity = 64;

    private readonly float[] _vertices;
    private readonly int[] _triangles;

    // Node arrays, indexed together: bounds (three floats each), children (-1 for a leaf),
    // and the triangle range a leaf covers.
    private float[] _nodeMin;
    private float[] _nodeMax;
    private int[] _nodeLeft;
    private int[] _nodeRight;
    private int[] _nodeTriangleStart;
    private int[] _nodeTriangleCount;
    private int _nodeCapacity;
    private int _nodes;
    private readonly int _root;

    internal CanopyBvh(float[] vertices, int[] triangles)
    {
        _vertices = vertices;
        _triangles = triangles;
        _nodeCapacity = InitialNodeCapacity;
        _nodeMin = new float[_nodeCapacity * 3];
        _nodeMax = new float[_nodeCapacity * 3];
        _nodeLeft = new int[_nodeCapacity];
        _nodeRight = new int[_nodeCapacity];
        _nodeTriangleStart = new int[_nodeCapacity];
        _nodeTriangleCount = new int[_nodeCapacity];
        _root = triangles.Length >= 3 ? Build(0, triangles.Length / 3) : -1;
    }

    internal int TriangleCount => _triangles.Length / 3;
    internal int NodeCount => _nodes;
    internal bool HasGeometry => _root >= 0;

    private int AllocateNode()
    {
        if (_nodes >= _nodeCapacity)
        {
            _nodeCapacity *= 2;
            Array.Resize(ref _nodeMin, _nodeCapacity * 3);
            Array.Resize(ref _nodeMax, _nodeCapacity * 3);
            Array.Resize(ref _nodeLeft, _nodeCapacity);
            Array.Resize(ref _nodeRight, _nodeCapacity);
            Array.Resize(ref _nodeTriangleStart, _nodeCapacity);
            Array.Resize(ref _nodeTriangleCount, _nodeCapacity);
        }
        var node = _nodes++;
        _nodeLeft[node] = -1;
        _nodeRight[node] = -1;
        return node;
    }

    private int Build(int triangleStart, int triangleCount)
    {
        var node = AllocateNode();
        _nodeTriangleStart[node] = triangleStart;
        _nodeTriangleCount[node] = triangleCount;

        var minX = float.PositiveInfinity; var minY = minX; var minZ = minX;
        var maxX = float.NegativeInfinity; var maxY = maxX; var maxZ = maxX;
        for (var i = triangleStart; i < triangleStart + triangleCount; i++)
            for (var k = 0; k < 3; k++)
            {
                var vertex = _triangles[i * 3 + k] * 3;
                if (vertex + 2 >= _vertices.Length) continue;
                var x = _vertices[vertex]; var y = _vertices[vertex + 1]; var z = _vertices[vertex + 2];
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (z < minZ) minZ = z;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
                if (z > maxZ) maxZ = z;
            }

        _nodeMin[node * 3] = minX; _nodeMin[node * 3 + 1] = minY; _nodeMin[node * 3 + 2] = minZ;
        _nodeMax[node * 3] = maxX; _nodeMax[node * 3 + 1] = maxY; _nodeMax[node * 3 + 2] = maxZ;

        if (triangleCount <= MaxLeafTriangles) return node;

        // Split on the widest axis at the centroid midpoint.
        var extentX = maxX - minX; var extentY = maxY - minY; var extentZ = maxZ - minZ;
        var axis = extentX >= extentY && extentX >= extentZ ? 0 : (extentY >= extentZ ? 1 : 2);
        var axisMin = axis == 0 ? minX : (axis == 1 ? minY : minZ);
        var axisMax = axis == 0 ? maxX : (axis == 1 ? maxY : maxZ);
        var midpoint = (axisMin + axisMax) * 0.5f;

        var leftCount = 0;
        for (var i = triangleStart; i < triangleStart + triangleCount; i++)
        {
            var centroid = TriangleCentroid(i, axis);
            if (float.IsNaN(centroid) || centroid < midpoint) leftCount++;
        }
        if (leftCount == 0 || leftCount == triangleCount) return node; // Degenerate; keep as a leaf.

        var write = triangleStart;
        for (var i = triangleStart; i < triangleStart + triangleCount; i++)
        {
            var centroid = TriangleCentroid(i, axis);
            if (!float.IsNaN(centroid) && centroid < midpoint)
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

    private float TriangleCentroid(int triangle, int axis)
    {
        var a = _triangles[triangle * 3] * 3;
        var b = _triangles[triangle * 3 + 1] * 3;
        var c = _triangles[triangle * 3 + 2] * 3;
        if (a + 2 >= _vertices.Length || b + 2 >= _vertices.Length || c + 2 >= _vertices.Length) return float.NaN;
        var sum = axis == 0
            ? _vertices[a] + _vertices[b] + _vertices[c]
            : (axis == 1 ? _vertices[a + 1] + _vertices[b + 1] + _vertices[c + 1] : _vertices[a + 2] + _vertices[b + 2] + _vertices[c + 2]);
        return sum / 3f;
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
        var minIndex = node * 3;
        var delta = to - from;
        for (var axis = 0; axis < 3; axis++)
        {
            var d = axis == 0 ? delta.X : (axis == 1 ? delta.Y : delta.Z);
            var s = axis == 0 ? from.X : (axis == 1 ? from.Y : from.Z);
            var min = _nodeMin[minIndex + axis];
            var max = _nodeMax[minIndex + axis];
            if (MathF.Abs(d) < 1e-12f)
            {
                if (s < min || s > max) return false;
                continue;
            }
            var inv = 1f / d;
            var t0 = (min - s) * inv;
            var t1 = (max - s) * inv;
            if (t0 > t1) (t0, t1) = (t1, t0);
            // Overlap with [0,1].
            if (t1 < 0f || t0 > 1f) return false;
        }
        return true;
    }

    private float NodeBoundsDistanceSquared(Vector3 from, Vector3 to, int node)
    {
        var minIndex = node * 3;
        var midpoint = to + (from - to) * 0.5f;
        var dx = MathF.Max(MathF.Max(_nodeMin[minIndex] - midpoint.X, midpoint.X - _nodeMax[minIndex]), 0f);
        var dy = MathF.Max(MathF.Max(_nodeMin[minIndex + 1] - midpoint.Y, midpoint.Y - _nodeMax[minIndex + 1]), 0f);
        var dz = MathF.Max(MathF.Max(_nodeMin[minIndex + 2] - midpoint.Z, midpoint.Z - _nodeMax[minIndex + 2]), 0f);
        return dx * dx + dy * dy + dz * dz;
    }
}