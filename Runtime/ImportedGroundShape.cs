using Dgm;
using UnityEngine;

namespace DgmCustomCourses;

// The generated interop carries Dgm.IGroundShape as a class over Il2CppObjectBase (the game's
// heightfield shapes reach the solver through it); deriving from it with the pointer ctor is the
// shape every generated type offers, and the overrides below are what the solver calls.
//
// The grid is the imported map's ground height in world metres, sampled either straight off the
// ground mesh's vertex grid or by probing the ground collider; the game's disc ground solver
// bilinearly samples it the same way it samples a Terrain heightmap.
internal sealed class ImportedGroundShape : IGroundShape
{
    private ImportedGroundShape(System.IntPtr pointer) : base(pointer)
    {
    }

    private readonly float[] _heights;
    private readonly int _nx, _nz;
    private readonly float _originX, _originZ, _stepX, _stepZ;
    private readonly float _fallback;

    internal ImportedGroundShape(float[] heights, int nx, int nz, float originX, float originZ, float stepX, float stepZ, float fallback)
        : this(System.IntPtr.Zero)
    {
        _heights = heights;
        _nx = nx;
        _nz = nz;
        _originX = originX;
        _originZ = originZ;
        _stepX = stepX;
        _stepZ = stepZ;
        _fallback = fallback;
    }

    public override float Height(float x, float z)
    {
        if (_heights == null || _nx < 2 || _nz < 2)
            return _fallback;

        var fx = Mathf.Clamp((x - _originX) / _stepX, 0f, _nx - 1.001f);
        var fz = Mathf.Clamp((z - _originZ) / _stepZ, 0f, _nz - 1.001f);
        var ix = (int)fx;
        var iz = (int)fz;
        var tx = fx - ix;
        var tz = fz - iz;
        var i0 = iz * _nx + ix;
        var i1 = i0 + _nx;
        var h00 = _heights[i0];
        var h10 = _heights[i0 + 1];
        var h01 = _heights[Math.Min(i1, _heights.Length - 1)];
        var h11 = _heights[Math.Min(i1 + 1, _heights.Length - 1)];
        return Mathf.Lerp(Mathf.Lerp(h00, h10, tx), Mathf.Lerp(h01, h11, tx), tz);
    }

    public override Vector3 Normal(float x, float z)
    {
        if (_heights == null || _nx < 2 || _nz < 2)
            return Vector3.up;

        var d = Mathf.Max(_stepX, _stepZ);
        var hx = (Height(x + d, z) - Height(x - d, z)) / (2f * d);
        var hz = (Height(x, z + d) - Height(x, z - d)) / (2f * d);
        return new Vector3(-hx, 1f, -hz).normalized;
    }
}
