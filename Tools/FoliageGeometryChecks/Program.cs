using System.Numerics;
using DgmCustomCourses;

static void Check(bool value, string description)
{
    if (!value) throw new Exception(description);
}

var center = Vector3.Zero;
var radii = new Vector3(2, 1, 2);
Check(ImportedFoliageGeometry.TryEnterEllipsoid(new(-4, 0, 0), new(4, 0, 0), center, radii, out var entry), "A segment crossing a canopy should hit.");
Check(Math.Abs(entry - .25f) < .0001f, "The first entry point is incorrect.");
Check(!ImportedFoliageGeometry.TryEnterEllipsoid(new(-4, 1.1f, 0), new(4, 1.1f, 0), center, radii, out _), "A segment above the canopy should miss.");
Check(!ImportedFoliageGeometry.TryEnterEllipsoid(Vector3.Zero, Vector3.One, center, radii, out _), "A disc already inside should not be repeatedly slowed.");
Check(!ImportedFoliageGeometry.TryEnterEllipsoid(new(4, 0, 0), new(4, 0, 0), center, radii, out _), "A stationary disc should not hit.");
Check(!ImportedFoliageGeometry.TryEnterEllipsoid(new(4, 0, 0), new(5, 0, 0), center, radii, out _), "Movement away from a canopy should miss.");
Check(!ImportedFoliageGeometry.TryEnterEllipsoid(new(-4, 0, 0), new(4, 0, 0), center, new(0, 1, 1), out _), "Invalid radii should be rejected.");
Check(ImportedFoliageGeometry.ContainsEllipsoid(Vector3.Zero, center, radii), "The centre should be inside.");
Check(ImportedFoliageGeometry.ContainsEllipsoid(new(1.5f, 0, 0), center, radii), "A point within the radii should be inside.");
Check(!ImportedFoliageGeometry.ContainsEllipsoid(new(2.1f, 0, 0), center, radii), "A point beyond the radii should be outside.");
Check(!ImportedFoliageGeometry.ContainsEllipsoid(new(0, 1.1f, 0), center, radii), "A point above the canopy should be outside.");
Check(!ImportedFoliageGeometry.ContainsEllipsoid(new(4, 0, 0), center, new(0, 1, 1)), "Invalid radii should be rejected.");

// Segment vs. leaf-card triangle (Moller-Trumbore on a segment). The card lies in the z=0
// plane; a card seen exactly edge-on stays a deliberate miss.
var ta = new Vector3(0, 0, 0);
var tb = new Vector3(2, 0, 0);
var tc = new Vector3(1, 2, 0);
Check(ImportedFoliageGeometry.SegmentTriangle(new(1, 0.5f, -1), new(1, 0.5f, 1), ta, tb, tc, out var triT), "A segment through a card should hit.");
Check(Math.Abs(triT - 0.5f) < 0.0001f, "The triangle hit parameter is incorrect.");
Check(!ImportedFoliageGeometry.SegmentTriangle(new(1, 0.5f, 2), new(1, 0.5f, 4), ta, tb, tc, out _), "A segment past the card should miss.");
Check(!ImportedFoliageGeometry.SegmentTriangle(new(1, 0.5f, -4), new(1, 0.5f, -2), ta, tb, tc, out _), "A segment stopping short of the card should miss.");
Check(!ImportedFoliageGeometry.SegmentTriangle(new(5, 0.5f, -1), new(5, 0.5f, 1), ta, tb, tc, out _), "A segment beside the card should miss.");
Check(ImportedFoliageGeometry.SegmentTriangle(new(1, 0.5f, -1), new(1, 0.5f, 1), tc, tb, ta, out var flippedT) && Math.Abs(flippedT - 0.5f) < 0.0001f, "Winding should not matter.");
Check(!ImportedFoliageGeometry.SegmentTriangle(new(0, 0, -1), new(0, 0, 1), ta, tb, new(0, 0, 2), out _), "An edge-on card should not register a hit.");

// A two-card prototype hierarchy: the nearest crossing along a long segment wins, and the
// hierarchy prunes to the same answer brute force gives. Both cards are vertical quads in
// x=0 and x=8 planes, crossed by a segment flying along +x.
var verts = new float[]
{
    // Card near the origin (x=0, y 0..1, z -0.5..0.5) as two triangles.
    0, 0, -0.5f, 0, 1, -0.5f, 0, 1, 0.5f,
    0, 0, -0.5f, 0, 1, 0.5f, 0, 0, 0.5f,
    // Card far along +x (x=8, y 0..1, z -0.5..0.5).
    8, 0, -0.5f, 8, 1, -0.5f, 8, 1, 0.5f,
    8, 0, -0.5f, 8, 1, 0.5f, 8, 0, 0.5f,
};
var tris = new int[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 };
var bvh = new CanopyBvh(verts, tris);
Check(bvh.TriangleCount == 4 && bvh.HasGeometry, "The two-card hierarchy should hold four triangles.");
Check(bvh.TryNearestHit(new(-2, 0.5f, 0), new(12, 0.5f, 0), out var hitT, out var hitPoint), "A segment through both cards should hit.");
Check(hitT < 0.2f, $"The near card should win the prune (t={hitT:0.###}).");
Check(hitPoint.X >= 0f && hitPoint.X <= 1f, "The hit point should sit on the near card.");
Check(!bvh.TryNearestHit(new(20, 0.5f, 0), new(30, 0.5f, 0), out _, out _), "A segment beyond both cards should miss.");
Check(!bvh.TryNearestHit(new(4, 5, 0), new(4, 9, 0), out _, out _), "A segment above both cards should miss.");
var emptyBvh = new CanopyBvh(verts, Array.Empty<int>());
Check(!emptyBvh.HasGeometry && !emptyBvh.TryNearestHit(Vector3.Zero, Vector3.One, out _, out _), "An empty hierarchy should never hit.");

// Brute-force cross-check on a scattered card cloud: the hierarchy must agree with a plain
// per-triangle scan on the nearest hit along many random segments.
var random = new Random(20261222);
var cloudVertices = new List<float>();
var cloudTriangles = new List<int>();
for (var card = 0; card < 300; card++)
{
    var cx = (float)(random.NextDouble() * 40 - 20);
    var cy = (float)(random.NextDouble() * 12);
    var cz = (float)(random.NextDouble() * 40 - 20);
    var s = 0.3f + (float)random.NextDouble() * 0.7f;
    var baseIndex = cloudVertices.Count / 3;
    cloudVertices.AddRange(new[] { cx, cy, cz, cx + s, cy, cz, cx, cy + s, cz });
    cloudTriangles.AddRange(new[] { baseIndex, baseIndex + 1, baseIndex + 2 });
}
var cloud = new CanopyBvh(cloudVertices.ToArray(), cloudTriangles.ToArray());
Check(cloud.TriangleCount == 300, "The cloud hierarchy should hold every card.");
for (var trial = 0; trial < 200; trial++)
{
    var from = new Vector3((float)(random.NextDouble() * 60 - 30), (float)(random.NextDouble() * 16 - 2), (float)(random.NextDouble() * 60 - 30));
    var to = from + new Vector3((float)(random.NextDouble() * 2 - 1), (float)(random.NextDouble() * 2 - 1), (float)(random.NextDouble() * 2 - 1)) * 6f;
    var expectedT = float.MaxValue;
    for (var i = 0; i < 300; i++)
    {
        var a = CloudVertex(cloudVertices, i * 3);
        var b = CloudVertex(cloudVertices, i * 3 + 1);
        var c = CloudVertex(cloudVertices, i * 3 + 2);
        if (ImportedFoliageGeometry.SegmentTriangle(from, to, a, b, c, out var t) && t < expectedT) expectedT = t;
    }
    var hit = cloud.TryNearestHit(from, to, out var gotT, out _);
    if (expectedT == float.MaxValue)
        Check(!hit, $"The hierarchy missed a clear segment (trial {trial}).");
    else
        Check(hit && Math.Abs(gotT - expectedT) < 0.001f, $"The hierarchy disagreed with brute force on trial {trial}: {gotT:0.###} vs {expectedT:0.###}.");
}

Console.WriteLine("Foliage sweep geometry checks passed.");

static Vector3 CloudVertex(List<float> vertices, int vertex)
{
    Check(vertex + 2 < vertices.Count, "Cloud vertex index out of range.");
    return new Vector3(vertices[vertex * 3], vertices[vertex * 3 + 1], vertices[vertex * 3 + 2]);
}
