using System.Collections.Generic;
using UnityEngine;

/// <summary>Small helpers shared by the things built in code at runtime (people, traffic, the taxi).</summary>
public static class Shapes
{
    /// <summary>A copy of a URP Lit material in another colour, so no extra shader variants are needed in the build.</summary>
    public static Material Tinted(Material source, Color c, float smoothness, string name)
    {
        var m = new Material(source) { name = name };
        m.SetColor("_BaseColor", c);
        m.SetFloat("_Smoothness", smoothness);
        return m;
    }

    /// <summary>The vector with its height dropped.</summary>
    public static Vector3 Flat(Vector3 v) => new(v.x, 0f, v.z);

    /// <summary>Adds a box (24 vertices, flat normals), optionally rotated around a pivot.</summary>
    public static void Box(List<Vector3> verts, List<Vector3> normals, List<int> tris, Vector3 center, Vector3 size,
        Quaternion? rotation = null, Vector3 pivot = default)
    {
        Quaternion rot = rotation ?? Quaternion.identity;
        Vector3 h = size / 2f;
        for (int axis = 0; axis < 3; axis++)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                Vector3 n = Vector3.zero, u = Vector3.zero, v = Vector3.zero;
                n[axis] = sign;
                u[(axis + 1) % 3] = h[(axis + 1) % 3];
                v[(axis + 2) % 3] = h[(axis + 2) % 3];
                Vector3 f = center + n * h[axis];
                Vector3 p0 = f - u - v, p1 = f - u + v, p2 = f + u + v, p3 = f + u - v;

                int b = verts.Count;
                verts.Add(pivot + rot * (p0 - pivot));
                verts.Add(pivot + rot * (p1 - pivot));
                verts.Add(pivot + rot * (p2 - pivot));
                verts.Add(pivot + rot * (p3 - pivot));
                Vector3 rn = rot * n;
                for (int k = 0; k < 4; k++) normals.Add(rn);
                // Unity draws faces whose corners go clockwise seen from outside, i.e. Cross(b - a, c - a) points out.
                if (Vector3.Dot(Vector3.Cross(p1 - p0, p2 - p0), n) > 0f)
                    tris.AddRange(new[] { b, b + 1, b + 2, b, b + 2, b + 3 });
                else
                    tris.AddRange(new[] { b, b + 2, b + 1, b, b + 3, b + 2 });
            }
    }

    /// <summary>
    /// Adds a box with rounded edges and corners and smooth shading. A radius of half the box's size gives a
    /// capsule or a ball. Each edge is rounded in 2 x segments steps: 1 is a soft bevel (96 vertices), 2 is
    /// properly round (216). The top can be scaled and slid along Z, which turns the box into a car cabin.
    /// </summary>
    public static void RoundedBox(List<Vector3> verts, List<Vector3> normals, List<int> tris, Vector3 center, Vector3 size,
        float radius, int segments = 1, Quaternion? rotation = null, Vector3 pivot = default,
        float topScaleX = 1f, float topScaleZ = 1f, float topShiftZ = 0f)
    {
        Quaternion rot = rotation ?? Quaternion.identity;
        Vector3 h = size / 2f;
        float r = Mathf.Min(radius, Mathf.Min(h.x, Mathf.Min(h.y, h.z)));
        int s = Mathf.Max(1, segments);
        bool tapered = topScaleX != 1f || topScaleZ != 1f || topShiftZ != 0f;
        float dsx = (topScaleX - 1f) / size.y, dsz = (topScaleZ - 1f) / size.y, shear = topShiftZ / size.y;

        // Along each axis: where a grid line sits on the inner (unrounded) box, and how far it leans into the
        // rounded corner (-1 to 1, the tangent of up to 45 degrees, so the steps around an edge are even).
        var inner = new float[3][];
        var lean = new float[3][];
        var count = new int[3];
        for (int axis = 0; axis < 3; axis++)
        {
            inner[axis] = new float[2 * s + 2];
            lean[axis] = new float[2 * s + 2];
            float flat = h[axis] - r;
            int n = 0;
            for (int i = 0; i <= s; i++)
            {
                inner[axis][n] = -flat;
                lean[axis][n++] = -Mathf.Tan(Mathf.PI / 4f * (s - i) / s);
            }
            // A side with no flat part (a capsule's or ball's) needs its middle line only once.
            for (int i = flat > 1e-5f ? 0 : 1; i <= s; i++)
            {
                inner[axis][n] = flat;
                lean[axis][n++] = Mathf.Tan(Mathf.PI / 4f * i / s);
            }
            count[axis] = n;
        }

        for (int axis = 0; axis < 3; axis++)
            for (int sign = -1; sign <= 1; sign += 2)
            {
                int ua = (axis + 1) % 3, va = (axis + 2) % 3;
                int nu = count[ua], nv = count[va];
                int b = verts.Count;
                for (int iu = 0; iu < nu; iu++)
                    for (int iv = 0; iv < nv; iv++)
                    {
                        Vector3 d = Vector3.zero, p = Vector3.zero;
                        d[axis] = sign;
                        d[ua] = lean[ua][iu];
                        d[va] = lean[va][iv];
                        d.Normalize();
                        p[axis] = sign * (h[axis] - r);
                        p[ua] = inner[ua][iu];
                        p[va] = inner[va][iv];
                        p += d * r;
                        Vector3 n = d;
                        if (tapered)
                        {
                            float t = (p.y + h.y) / size.y;   // 0 at the bottom, 1 at the top
                            float sx = 1f + (topScaleX - 1f) * t, sz = 1f + (topScaleZ - 1f) * t;
                            // Normals turn with the leaning walls (the inverse transpose of the squeeze).
                            n = new Vector3(d.x / sx, d.y - d.x * p.x * dsx / sx - d.z * (p.z * dsz + shear) / sz, d.z / sz).normalized;
                            p = new Vector3(p.x * sx, p.y, p.z * sz + topShiftZ * t);
                        }
                        verts.Add(pivot + rot * (center + p - pivot));
                        normals.Add(rot * n);
                    }
                for (int iu = 0; iu < nu - 1; iu++)
                    for (int iv = 0; iv < nv - 1; iv++)
                    {
                        int a = b + iu * nv + iv, a1 = a + 1, c = a + nv + 1, e = a + nv;
                        if (sign < 0) { tris.Add(a); tris.Add(a1); tris.Add(c); tris.Add(a); tris.Add(c); tris.Add(e); }
                        else { tris.Add(a); tris.Add(c); tris.Add(a1); tris.Add(a); tris.Add(e); tris.Add(c); }
                    }
            }
    }

    /// <summary>One slice across a hull: a rectangle with rounded corners at a point along Z.</summary>
    public struct HullSection
    {
        public float z, bottom, top, halfWidth, topRadius, bottomRadius;
    }

    /// <summary>Points around one hull slice: top corners are rounded in topSegments steps, bottom ones in bottomSegments.</summary>
    public static int HullRingSize(int topSegments, int bottomSegments) => 2 * (topSegments + 1) + 2 * (bottomSegments + 1);

    static void HullPoint(HullSection s, int j, int ts, int bs, out Vector3 p, out Vector3 n)
    {
        float height = Mathf.Max(0.001f, s.top - s.bottom);
        float rt = Mathf.Min(s.topRadius, Mathf.Min(height * 0.6f, s.halfWidth));
        float rb = Mathf.Min(s.bottomRadius, Mathf.Min(height - rt, s.halfWidth));
        // Anticlockwise seen from behind: bottom right, top right, top left, bottom left.
        float angle, cx, cy, rad;
        if (j <= bs) { angle = -90f + 90f * j / bs; cx = s.halfWidth - rb; cy = s.bottom + rb; rad = rb; }
        else if ((j -= bs + 1) <= ts) { angle = 90f * j / ts; cx = s.halfWidth - rt; cy = s.top - rt; rad = rt; }
        else if ((j -= ts + 1) <= ts) { angle = 90f + 90f * j / ts; cx = -(s.halfWidth - rt); cy = s.top - rt; rad = rt; }
        else { j -= ts + 1; angle = 180f + 90f * j / bs; cx = -(s.halfWidth - rb); cy = s.bottom + rb; rad = rb; }
        float a = angle * Mathf.Deg2Rad;
        n = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
        p = new Vector3(cx + n.x * rad, cy + n.y * rad, s.z);
    }

    /// <summary>
    /// Adds a smooth hull that runs along Z through sections[from..to] (a car body: every slice sets its own
    /// floor, roof line and width). The slope along Z is taken from the neighbouring sections, also those
    /// outside from..to, so a hull built in pieces shades as one. Ends can be closed with a flat cap.
    /// </summary>
    public static void Hull(List<Vector3> verts, List<Vector3> normals, List<int> tris, IReadOnlyList<HullSection> sections,
        int from, int to, bool capFrom, bool capTo, int topSegments = 3, int bottomSegments = 1)
    {
        int ring = HullRingSize(topSegments, bottomSegments);
        int b = verts.Count;
        for (int i = from; i <= to; i++)
        {
            var before = sections[Mathf.Max(0, i - 1)];
            var after = sections[Mathf.Min(sections.Count - 1, i + 1)];
            for (int j = 0; j < ring; j++)
            {
                HullPoint(sections[i], j, topSegments, bottomSegments, out Vector3 p, out Vector3 n);
                HullPoint(before, j, topSegments, bottomSegments, out Vector3 p0, out _);
                HullPoint(after, j, topSegments, bottomSegments, out Vector3 p1, out _);
                Vector3 along = p1 - p0;
                float tilt = along.z > 1e-5f ? Mathf.Clamp(-Vector3.Dot(n, along) / along.z, -5f, 5f) : 0f;
                verts.Add(p);
                normals.Add((n + Vector3.forward * tilt).normalized);
            }
        }
        for (int i = 0; i < to - from; i++)
            for (int j = 0; j < ring; j++)
            {
                int a = b + i * ring + j, a1 = b + i * ring + (j + 1) % ring, c = a1 + ring, e = a + ring;
                tris.Add(a); tris.Add(a1); tris.Add(c);
                tris.Add(a); tris.Add(c); tris.Add(e);
            }
        if (capFrom) HullCap(verts, normals, tris, sections[from], topSegments, bottomSegments, Vector3.back);
        if (capTo) HullCap(verts, normals, tris, sections[to], topSegments, bottomSegments, Vector3.forward);
    }

    static void HullCap(List<Vector3> verts, List<Vector3> normals, List<int> tris, HullSection s, int ts, int bs, Vector3 facing)
    {
        int ring = HullRingSize(ts, bs);
        int c = verts.Count;
        verts.Add(new Vector3(0f, (s.top + s.bottom) * 0.5f, s.z));
        normals.Add(facing);
        for (int j = 0; j < ring; j++)
        {
            HullPoint(s, j, ts, bs, out Vector3 p, out _);
            verts.Add(p);
            normals.Add(facing);
        }
        for (int j = 0; j < ring; j++)
        {
            int a = c + 1 + j, a1 = c + 1 + (j + 1) % ring;
            if (facing.z > 0f) { tris.Add(c); tris.Add(a); tris.Add(a1); }
            else { tris.Add(c); tris.Add(a1); tris.Add(a); }
        }
    }
}
