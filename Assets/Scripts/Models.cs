using System.Collections.Generic;
using UnityEngine;

/// <summary>Collects boxes, rounded boxes, hulls and wheels into one mesh with a submesh per material.</summary>
public class ModelBuilder
{
    readonly List<Vector3> verts = new(), normals = new();
    readonly List<int>[] tris;

    public ModelBuilder(int submeshes)
    {
        tris = new List<int>[submeshes];
        for (int i = 0; i < submeshes; i++) tris[i] = new List<int>();
    }

    public void Box(int sub, Vector3 c, Vector3 size, Quaternion? rotation = null, Vector3 pivot = default) =>
        Shapes.Box(verts, normals, tris[sub], c, size, rotation, pivot);

    /// <summary>A box with rounded edges; see Shapes.RoundedBox.</summary>
    public void Round(int sub, Vector3 c, Vector3 size, float radius, int segments = 1, Quaternion? rotation = null,
        Vector3 pivot = default, float topScaleX = 1f, float topScaleZ = 1f, float topShiftZ = 0f) =>
        Shapes.RoundedBox(verts, normals, tris[sub], c, size, radius, segments, rotation, pivot, topScaleX, topScaleZ, topShiftZ);

    public void Hull(int sub, IReadOnlyList<Shapes.HullSection> sections, int from, int to, bool capFrom, bool capTo) =>
        Shapes.Hull(verts, normals, tris[sub], sections, from, to, capFrom, capTo);

    /// <summary>A strip lying along the top of a hull, between two of its sections (the taxi's stripe).</summary>
    public void TopStrip(int sub, IReadOnlyList<Shapes.HullSection> s, int from, int to, float halfWidth, float lift)
    {
        int b = verts.Count;
        for (int i = from; i <= to; i++)
        {
            var s0 = s[Mathf.Max(0, i - 1)];
            var s1 = s[Mathf.Min(s.Count - 1, i + 1)];
            float slope = (s1.top - s0.top) / Mathf.Max(1e-4f, s1.z - s0.z);
            Vector3 n = new Vector3(0f, 1f, -slope).normalized;
            verts.Add(new Vector3(-halfWidth, s[i].top + lift, s[i].z));
            verts.Add(new Vector3(halfWidth, s[i].top + lift, s[i].z));
            normals.Add(n);
            normals.Add(n);
        }
        var t = tris[sub];
        for (int i = 0; i < to - from; i++)
        {
            int a = b + 2 * i;
            t.Add(a); t.Add(a + 2); t.Add(a + 1);
            t.Add(a + 1); t.Add(a + 2); t.Add(a + 3);
        }
    }

    /// <summary>The dark inside of a wheel arch: half a tube across the car, facing down onto the wheels.</summary>
    public void ArchLiner(int sub, float axleZ, float archY, float radius, float halfWidth, float floorY, int steps = 8)
    {
        float foot = Mathf.Asin(Mathf.Clamp((floorY - archY) / radius, -1f, 1f));
        int b = verts.Count;
        for (int i = 0; i <= steps; i++)
        {
            float a = foot + (Mathf.PI - 2f * foot) * i / steps;
            var dir = new Vector3(0f, Mathf.Sin(a), Mathf.Cos(a));
            Vector3 p = new Vector3(0f, archY, axleZ) + dir * radius;
            verts.Add(p + Vector3.left * halfWidth);
            verts.Add(p + Vector3.right * halfWidth);
            normals.Add(-dir);
            normals.Add(-dir);
        }
        var t = tris[sub];
        for (int i = 0; i < steps; i++)
        {
            int a = b + 2 * i;
            t.Add(a); t.Add(a + 2); t.Add(a + 1);
            t.Add(a + 1); t.Add(a + 2); t.Add(a + 3);
        }
    }

    /// <summary>
    /// A tyre with rounded shoulders, its axle along X, with a domed hubcap and a cross of spokes (so you can
    /// see it turn) on the left side (hubSide -1), the right (+1) or both (0).
    /// </summary>
    public void Wheel(int tireSub, int hubSub, int spokeSub, Vector3 c, float radius, float width, int hubSide, int sides = 12)
    {
        float hw = width / 2f, bevel = Mathf.Min(width * 0.3f, radius * 0.22f);
        const float D = 0.70710678f;
        // Across the tyre: side wall, shoulder, tread, tread, shoulder, side wall.
        float[] x = { -hw, -hw + bevel * (1f - D), -hw + bevel, hw - bevel, hw - bevel * (1f - D), hw };
        float[] r = { radius - bevel, radius - bevel * (1f - D), radius, radius, radius - bevel * (1f - D), radius - bevel };
        float[] nx = { -1f, -D, 0f, 0f, D, 1f };
        float[] nr = { 0f, D, 1f, 1f, D, 0f };

        int b = verts.Count, row = sides + 1;
        for (int k = 0; k < 6; k++)
            for (int i = 0; i <= sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides;
                var radial = new Vector3(0f, Mathf.Sin(a), Mathf.Cos(a));
                verts.Add(c + Vector3.right * x[k] + radial * r[k]);
                normals.Add((Vector3.right * nx[k] + radial * nr[k]).normalized);
            }
        var t = tris[tireSub];
        for (int k = 0; k < 5; k++)
            for (int i = 0; i < sides; i++)
            {
                int p00 = b + k * row + i, p01 = p00 + 1, p10 = p00 + row, p11 = p10 + 1;
                t.Add(p00); t.Add(p10); t.Add(p11);
                t.Add(p00); t.Add(p11); t.Add(p01);
            }
        // Flat side walls, sharing the outermost rings.
        int left = verts.Count;
        verts.Add(c + Vector3.left * hw);
        normals.Add(Vector3.left);
        int right = verts.Count;
        verts.Add(c + Vector3.right * hw);
        normals.Add(Vector3.right);
        for (int i = 0; i < sides; i++)
        {
            t.Add(left); t.Add(b + i); t.Add(b + i + 1);
            t.Add(right); t.Add(b + 5 * row + i + 1); t.Add(b + 5 * row + i);
        }

        for (int side = -1; side <= 1; side += 2)
        {
            if (hubSide != 0 && hubSide != side) continue;
            float hubR = radius * 0.62f;
            int hc = verts.Count;
            verts.Add(c + Vector3.right * (side * (hw + 0.035f)));
            normals.Add(Vector3.right * side);
            for (int i = 0; i <= sides; i++)
            {
                float a = i * Mathf.PI * 2f / sides;
                var radial = new Vector3(0f, Mathf.Sin(a), Mathf.Cos(a));
                verts.Add(c + Vector3.right * (side * (hw + 0.006f)) + radial * hubR);
                normals.Add((Vector3.right * (side * 0.85f) + radial * 0.53f).normalized);
            }
            var h = tris[hubSub];
            for (int i = 0; i < sides; i++)
            {
                if (side < 0) { h.Add(hc); h.Add(hc + 1 + i); h.Add(hc + 2 + i); }
                else { h.Add(hc); h.Add(hc + 2 + i); h.Add(hc + 1 + i); }
            }
            Vector3 sc = c + Vector3.right * (side * (hw + 0.024f));
            Box(spokeSub, sc, new Vector3(0.03f, hubR * 1.55f, hubR * 0.26f));
            Box(spokeSub, sc, new Vector3(0.03f, hubR * 0.26f, hubR * 1.55f));
        }
    }

    /// <summary>Moves everything added so far.</summary>
    public void Move(Vector3 offset)
    {
        for (int i = 0; i < verts.Count; i++) verts[i] += offset;
    }

    /// <summary>Turns everything added so far around the origin.</summary>
    public void Turn(Quaternion q)
    {
        for (int i = 0; i < verts.Count; i++)
        {
            verts[i] = q * verts[i];
            normals[i] = q * normals[i];
        }
    }

    /// <summary>vertexColors: white on every vertex, for materials that multiply by vertex colour (the glow shader).</summary>
    public Mesh Build(string name, bool vertexColors = false)
    {
        var m = new Mesh { name = name };
        m.SetVertices(verts);
        m.SetNormals(normals);
        if (vertexColors)
        {
            var colors = new List<Color>(verts.Count);
            for (int i = 0; i < verts.Count; i++) colors.Add(Color.white);
            m.SetColors(colors);
        }
        m.subMeshCount = tris.Length;
        for (int i = 0; i < tris.Length; i++) m.SetTriangles(tris[i], i);
        m.RecalculateBounds();
        return m;
    }
}

/// <summary>
/// The cars, drawn in code. A body is a smooth hull: slices across the car from tail to nose, each with its own
/// roof line, width and floor, so the ends are rounded and the wheels sit in round arches. The cabin is a rounded
/// box that narrows towards the roof. Small parts are boxes with softened edges.
/// </summary>
public static class VehicleModels
{
    // Submeshes of a traffic car.
    public const int Paint = 0, Glass = 1, Trim = 2, Headlight = 3, Taillight = 4, Accent = 5;

    public class BodySpec
    {
        public float rear, front, halfWidth, floor;
        /// <summary>Height of the top of the body at points along it, tail to nose.</summary>
        public (float z, float y)[] top;
        public float[] axles;
        public float archRadius, archY;
        public float topRadius = 0.13f, bottomRadius = 0.05f;
        /// <summary>How far in from each end the body starts to round off, and by how much it narrows and flattens there.</summary>
        public float endLength = 0.24f, endNarrow = 0.12f, endSquash = 0.10f;
    }

    static float Profile(float z, (float z, float y)[] keys)
    {
        if (z <= keys[0].z) return keys[0].y;
        for (int k = 0; k < keys.Length - 1; k++)
            if (z <= keys[k + 1].z)
                return Mathf.SmoothStep(keys[k].y, keys[k + 1].y, (z - keys[k].z) / (keys[k + 1].z - keys[k].z));
        return keys[keys.Length - 1].y;
    }

    /// <summary>The slices of a body, tail to nose: close together where it curves (the ends, the wheel arches).</summary>
    public static List<Shapes.HullSection> BodySections(BodySpec s)
    {
        var zs = new List<float>();
        float[] ease = { 0f, 0.1f, 0.3f, 0.6f, 1f };
        foreach (float f in ease)
        {
            zs.Add(s.rear + s.endLength * f);
            zs.Add(s.front - s.endLength * f);
        }
        foreach (var k in s.top) zs.Add(k.z);
        float foot = Mathf.Asin(Mathf.Clamp((s.floor - s.archY) / s.archRadius, -1f, 1f));
        const int archSteps = 6;
        foreach (float axle in s.axles)
            for (int i = 0; i <= archSteps; i++)
                zs.Add(axle + Mathf.Cos(foot + (Mathf.PI - 2f * foot) * i / archSteps) * s.archRadius);
        for (float z = s.rear; z < s.front; z += 0.6f) zs.Add(z);
        zs.Sort();

        var list = new List<Shapes.HullSection>();
        float last = float.NegativeInfinity;
        foreach (float sample in zs)
        {
            float z = Mathf.Clamp(sample, s.rear, s.front);
            if (z - s.rear < 0.008f) z = s.rear;
            if (s.front - z < 0.008f) z = s.front;
            if (z - last < 0.008f) continue;
            last = z;

            // 1 at the very end of the body, falling to 0 a little way in, along a quarter circle.
            float d = Mathf.Min(z - s.rear, s.front - z), e = 0f;
            if (d < s.endLength)
            {
                float u = 1f - d / s.endLength;
                e = 1f - Mathf.Sqrt(Mathf.Max(0f, 1f - u * u));
            }
            float top = Profile(z, s.top), bottom = s.floor, height = top - bottom;
            top -= e * s.endSquash * height * 0.6f;
            bottom += e * s.endSquash * height * 0.4f;
            foreach (float axle in s.axles)
            {
                float dz = z - axle;
                if (Mathf.Abs(dz) < s.archRadius)
                    bottom = Mathf.Max(bottom, s.archY + Mathf.Sqrt(s.archRadius * s.archRadius - dz * dz));
            }
            list.Add(new Shapes.HullSection
            {
                z = z, bottom = bottom, top = top, halfWidth = s.halfWidth * (1f - e * s.endNarrow),
                topRadius = s.topRadius, bottomRadius = s.bottomRadius,
            });
        }
        return list;
    }

    /// <summary>Dark arch insides, and a dark box between the wheels so you can't see through under the car.</summary>
    static void Underside(ModelBuilder b, BodySpec s, int sub, float boxHalfWidth)
    {
        foreach (float axle in s.axles)
            b.ArchLiner(sub, axle, s.archY, s.archRadius - 0.012f, s.halfWidth - 0.06f, s.floor + 0.02f, 6);
        float top = s.archY + s.archRadius - 0.016f;   // just under the liners, so no daylight shows over it
        b.Box(sub, new Vector3(0f, (s.floor + 0.01f + top) * 0.5f, (s.rear + s.front) * 0.5f),
            new Vector3(boxHalfWidth * 2f, top - s.floor - 0.01f, s.front - s.rear - 0.6f));
    }

    /// <summary>Glass that narrows towards a painted roof. Returns the height of the top of the roof.</summary>
    static float Cabin(ModelBuilder b, int glassSub, int roofSub, float baseY, float z, Vector3 size,
        float topScaleX, float topScaleZ, float topShiftZ, float roof = 0.1f)
    {
        b.Round(glassSub, new Vector3(0f, baseY + size.y * 0.5f, z), size, 0.12f, 2,
            topScaleX: topScaleX, topScaleZ: topScaleZ, topShiftZ: topShiftZ);
        float roofTop = baseY + size.y + roof - 0.03f;
        b.Round(roofSub, new Vector3(0f, roofTop - roof * 0.5f, z + topShiftZ),
            new Vector3(size.x * topScaleX + 0.06f, roof, size.z * topScaleZ + 0.08f), roof * 0.5f, 1);
        return roofTop;
    }

    /// <summary>A painted pillar on each side of the cabin, leaning in with the glass.</summary>
    static void Pillars(ModelBuilder b, int sub, float baseY, float z, Vector3 cabin, float topScaleX, float width)
    {
        float lean = Mathf.Atan2(cabin.x * 0.5f * (1f - topScaleX), cabin.y) * Mathf.Rad2Deg;
        for (int sx = -1; sx <= 1; sx += 2)
        {
            var c = new Vector3(sx * (cabin.x * 0.25f * (1f + topScaleX) + 0.004f), baseY + cabin.y * 0.5f, z);
            b.Box(sub, c, new Vector3(0.05f, cabin.y * 0.96f, width), Quaternion.AngleAxis(sx * lean, Vector3.forward), c);
        }
    }

    static BodySpec SedanBody() => new()
    {
        rear = -2.1f, front = 2.1f, halfWidth = 0.95f, floor = 0.425f,
        top = new[] { (-2.1f, 0.93f), (-1.3f, 0.975f), (0.9f, 0.975f), (2.1f, 0.89f) },
        axles = new[] { -1.35f, 1.35f }, archRadius = 0.47f, archY = 0.37f,
    };

    public static Mesh Sedan()
    {
        var b = new ModelBuilder(6);
        var spec = SedanBody();
        var body = BodySections(spec);
        b.Hull(Paint, body, 0, body.Count - 1, true, true);
        Underside(b, spec, Trim, 0.7f);

        var cabin = new Vector3(1.64f, 0.5f, 2.0f);
        Cabin(b, Glass, Paint, 0.975f, -0.2f, cabin, 0.84f, 0.74f, -0.08f);
        Pillars(b, Paint, 0.975f, -0.3f, cabin, 0.84f, 0.13f);

        b.Round(Trim, new Vector3(0f, 0.5f, 2.08f), new Vector3(1.9f, 0.24f, 0.24f), 0.09f);     // front bumper
        b.Round(Trim, new Vector3(0f, 0.5f, -2.08f), new Vector3(1.9f, 0.24f, 0.24f), 0.09f);    // rear bumper
        b.Box(Trim, new Vector3(0f, 0.74f, 2.105f), new Vector3(0.62f, 0.14f, 0.03f));           // grille
        b.Box(Accent, new Vector3(0f, 0.74f, 2.125f), new Vector3(0.58f, 0.03f, 0.02f));         // grille trim bar
        b.Box(Accent, new Vector3(0f, 0.68f, -2.105f), new Vector3(0.42f, 0.12f, 0.03f));        // rear plate
        for (int sx = -1; sx <= 1; sx += 2)
        {
            b.Box(Trim, new Vector3(0.99f * sx, 1.05f, 0.62f), new Vector3(0.16f, 0.1f, 0.12f));              // wing mirror
            b.Box(Trim, new Vector3(0.94f * sx, 0.49f, 0f), new Vector3(0.04f, 0.08f, 1.7f));                 // sill
            b.Box(Headlight, new Vector3(0.58f * sx, 0.76f, 2.11f), new Vector3(0.38f, 0.14f, 0.05f));
            b.Box(Taillight, new Vector3(0.6f * sx, 0.8f, -2.11f), new Vector3(0.34f, 0.12f, 0.05f));
            for (int sz = -1; sz <= 1; sz += 2)
                b.Wheel(Trim, Accent, Trim, new Vector3(0.86f * sx, 0.35f, 1.35f * sz), 0.35f, 0.26f, sx);
        }
        return b.Build("Traffic Sedan", true);
    }

    public static Mesh Suv()
    {
        var b = new ModelBuilder(6);
        var spec = new BodySpec
        {
            rear = -2.21f, front = 2.21f, halfWidth = 0.97f, floor = 0.47f,
            top = new[] { (-2.21f, 1.07f), (-1.6f, 1.09f), (1.0f, 1.09f), (2.21f, 1.0f) },
            axles = new[] { -1.44f, 1.44f }, archRadius = 0.5f, archY = 0.41f, topRadius = 0.14f,
        };
        var body = BodySections(spec);
        b.Hull(Paint, body, 0, body.Count - 1, true, true);
        Underside(b, spec, Trim, 0.71f);

        var cabin = new Vector3(1.74f, 0.62f, 2.66f);
        float roofTop = Cabin(b, Glass, Paint, 1.09f, -0.35f, cabin, 0.9f, 0.86f, -0.06f);
        Pillars(b, Paint, 1.09f, 0.05f, cabin, 0.9f, 0.13f);
        Pillars(b, Paint, 1.09f, -0.85f, cabin, 0.9f, 0.13f);

        b.Round(Trim, new Vector3(0f, 0.55f, 2.17f), new Vector3(1.96f, 0.28f, 0.26f), 0.1f);    // front bumper
        b.Round(Trim, new Vector3(0f, 0.55f, -2.17f), new Vector3(1.96f, 0.28f, 0.26f), 0.1f);   // rear bumper
        b.Box(Trim, new Vector3(0f, 0.84f, 2.215f), new Vector3(0.8f, 0.2f, 0.03f));             // grille
        b.Box(Accent, new Vector3(0f, 0.8f, 2.235f), new Vector3(0.74f, 0.035f, 0.02f));
        b.Box(Accent, new Vector3(0f, 0.88f, 2.235f), new Vector3(0.74f, 0.035f, 0.02f));
        b.Box(Accent, new Vector3(0f, 0.78f, -2.215f), new Vector3(0.46f, 0.14f, 0.03f));        // tailgate plate
        for (int sx = -1; sx <= 1; sx += 2)
        {
            b.Box(Trim, new Vector3(0.68f * sx, roofTop + 0.03f, -0.41f), new Vector3(0.06f, 0.07f, 1.9f));            // roof rail
            b.Box(Trim, new Vector3(1.02f * sx, 1.16f, 0.85f), new Vector3(0.17f, 0.12f, 0.12f));                     // mirror
            b.Box(Trim, new Vector3(0.975f * sx, 0.57f, 0f), new Vector3(0.04f, 0.14f, 1.84f));                       // cladding
            b.Box(Accent, new Vector3(0.975f * sx, 0.8f, 0f), new Vector3(0.02f, 0.05f, 1.84f));                      // side stripe
            b.Box(Headlight, new Vector3(0.62f * sx, 0.84f, 2.22f), new Vector3(0.34f, 0.17f, 0.05f));
            b.Box(Taillight, new Vector3(0.66f * sx, 0.88f, -2.22f), new Vector3(0.26f, 0.24f, 0.05f));
            for (int sz = -1; sz <= 1; sz += 2)
                b.Wheel(Trim, Accent, Trim, new Vector3(0.88f * sx, 0.39f, 1.44f * sz), 0.39f, 0.28f, sx);
        }
        return b.Build("Traffic SUV", true);
    }

    public static Mesh Van()
    {
        var b = new ModelBuilder(6);
        var spec = new BodySpec
        {
            rear = -2.46f, front = 2.46f, halfWidth = 1.0f, floor = 0.42f,
            top = new[] { (-2.46f, 1.1f), (1.5f, 1.1f), (1.8f, 1.05f), (2.46f, 0.97f) },
            axles = new[] { -1.56f, 1.56f }, archRadius = 0.49f, archY = 0.4f,
            endNarrow = 0.08f, endSquash = 0.04f,
        };
        var body = BodySections(spec);
        b.Hull(Paint, body, 0, body.Count - 1, true, true);
        Underside(b, spec, Trim, 0.72f);

        // The tall box: cab and cargo space in one, a little narrower at the roof. It starts inside the lower
        // body, so the two meet in a shallow crease instead of a gap.
        const float boxBottom = 0.85f, boxTop = 2.24f, boxZ = -0.45f, boxLength = 3.92f, boxHalf = 0.98f, roofScale = 0.96f;
        float boxFront = boxZ + boxLength * 0.5f, boxRear = boxZ - boxLength * 0.5f;
        float SideX(float y) => boxHalf * (1f + (roofScale - 1f) * (y - boxBottom) / (boxTop - boxBottom));
        b.Round(Paint, new Vector3(0f, (boxBottom + boxTop) * 0.5f, boxZ), new Vector3(boxHalf * 2f, boxTop - boxBottom, boxLength),
            0.16f, 2, topScaleX: roofScale);
        b.Round(Paint, new Vector3(0f, boxTop + 0.01f, boxZ), new Vector3(1.6f, 0.08f, 3.6f), 0.04f);          // roof crown

        b.Round(Glass, new Vector3(0f, 1.62f, boxFront + 0.015f), new Vector3(1.58f, 0.66f, 0.06f), 0.03f);    // windscreen
        b.Round(Trim, new Vector3(0f, 1.99f, boxFront + 0.06f), new Vector3(1.66f, 0.06f, 0.16f), 0.03f);      // sun visor

        b.Box(Trim, new Vector3(0f, 0.8f, 2.465f), new Vector3(0.94f, 0.28f, 0.03f));                          // grille
        for (int slat = -1; slat <= 1; slat++)
            b.Box(Accent, new Vector3(0f, 0.8f + slat * 0.08f, 2.485f), new Vector3(0.86f, 0.035f, 0.02f));

        // Roof rack: an AC box, crossbars and side rails.
        b.Round(Trim, new Vector3(0f, 2.36f, -1.2f), new Vector3(0.72f, 0.14f, 0.78f), 0.04f);
        b.Box(Accent, new Vector3(0f, 2.36f, -1.2f), new Vector3(0.62f, 0.06f, 0.8f));
        for (int rz = 0; rz < 3; rz++)
            b.Box(Trim, new Vector3(0f, 2.34f, 0.75f - rz * 0.72f), new Vector3(1.58f, 0.04f, 0.06f));

        // Rear doors: the seam between them, a high brake light, the plate.
        b.Box(Trim, new Vector3(0f, 1.52f, boxRear - 0.005f), new Vector3(0.04f, 1.2f, 0.03f));
        b.Box(Taillight, new Vector3(0f, 2.12f, boxRear - 0.005f), new Vector3(0.44f, 0.07f, 0.04f));
        b.Box(Accent, new Vector3(0f, 0.8f, -2.465f), new Vector3(0.46f, 0.14f, 0.03f));

        b.Round(Trim, new Vector3(0f, 0.5f, 2.42f), new Vector3(2.0f, 0.26f, 0.26f), 0.1f);      // front bumper
        b.Round(Trim, new Vector3(0f, 0.5f, -2.42f), new Vector3(2.0f, 0.26f, 0.28f), 0.1f);     // rear step bumper

        for (int sx = -1; sx <= 1; sx += 2)
        {
            b.Box(Trim, new Vector3(0.78f * sx, 2.34f, 0.05f), new Vector3(0.05f, 0.06f, 1.75f));                    // rack rail

            // Cab window, and a tall mirror on an arm.
            b.Round(Glass, new Vector3(SideX(1.66f) * sx, 1.66f, 0.98f), new Vector3(0.05f, 0.52f, 0.7f), 0.025f);
            b.Box(Trim, new Vector3(1.1f * sx, 1.52f, 1.38f), new Vector3(0.1f, 0.26f, 0.1f));
            b.Box(Trim, new Vector3(1.03f * sx, 1.52f, 1.38f), new Vector3(0.14f, 0.04f, 0.04f));

            // Livery: a broad stripe with a pinstripe above it, raised ribs along the cargo space, a rub rail.
            b.Box(Accent, new Vector3(SideX(1.24f) * sx, 1.24f, -0.75f), new Vector3(0.03f, 0.2f, 2.9f));
            b.Box(Accent, new Vector3(SideX(1.44f) * sx, 1.44f, -0.75f), new Vector3(0.03f, 0.05f, 2.9f));
            b.Box(Trim, new Vector3(1.005f * sx, 0.62f, -0.05f), new Vector3(0.04f, 0.1f, 2.1f));
            for (int rib = 0; rib < 4; rib++)
                b.Box(Paint, new Vector3(SideX(1.8f) * sx, 1.8f, 0.25f - rib * 0.78f), new Vector3(0.04f, 0.46f, 0.08f));

            // Rear door window and handle, tail light, headlight.
            b.Round(Glass, new Vector3(0.42f * sx, 1.76f, boxRear), new Vector3(0.56f, 0.42f, 0.04f), 0.02f);
            b.Box(Trim, new Vector3(0.14f * sx, 1.24f, boxRear - 0.01f), new Vector3(0.05f, 0.18f, 0.05f));
            b.Box(Headlight, new Vector3(0.68f * sx, 0.8f, 2.47f), new Vector3(0.34f, 0.18f, 0.05f));
            b.Box(Taillight, new Vector3(0.72f * sx, 0.88f, -2.47f), new Vector3(0.18f, 0.3f, 0.05f));

            for (int sz = -1; sz <= 1; sz += 2)
                b.Wheel(Trim, Accent, Trim, new Vector3(0.9f * sx, 0.38f, 1.56f * sz), 0.38f, 0.28f, sx);
        }
        return b.Build("Traffic Van", true);
    }

    // ------------------------------------------------------------------ The player's taxi

    public enum TaxiMat { Paint, Sign, Stripe, Glass, Trim, Tire, Rim, Headlight, Taillight }

    /// <summary>One object of the taxi: its mesh (around its own position), where it sits and what it is made of.</summary>
    public struct Part
    {
        public string name, parent;   // parent: null for the body, or the name of a group
        public Mesh mesh;
        public Vector3 position;
        public TaxiMat[] materials;
    }

    public static readonly Vector3 TaxiLightBar = new(0f, 1.545f, -0.28f);

    /// <summary>
    /// The taxi in parts, because damage bends them one by one: nose, tail, bumpers, cabin and light bar move, and
    /// lights go dark. The body is the sedan's hull cut in three at the wheel arches.
    /// </summary>
    public static List<Part> Taxi()
    {
        var parts = new List<Part>();
        void Add(string name, ModelBuilder b, Vector3 position, string parent, params TaxiMat[] materials)
        {
            b.Move(-position);
            parts.Add(new Part { name = name, parent = parent, mesh = b.Build("Taxi " + name), position = position, materials = materials });
        }

        var spec = SedanBody();
        var body = BodySections(spec);
        int Nearest(float z)
        {
            int best = 0;
            for (int i = 1; i < body.Count; i++)
                if (Mathf.Abs(body[i].z - z) < Mathf.Abs(body[best].z - z)) best = i;
            return best;
        }
        int tailEnd = Nearest(-1.35f - spec.archRadius), noseStart = Nearest(1.35f + spec.archRadius);

        // Submeshes of the three body pieces: 0 paint, 1 the black stripe along the top, 2 trim.
        var tail = new ModelBuilder(3);
        tail.Hull(0, body, 0, tailEnd, true, true);
        tail.TopStrip(1, body, 0, tailEnd, 0.2f, 0.006f);
        Add("RearTail", tail, new Vector3(0f, 0.615f, -1.96f), null, TaxiMat.Paint, TaxiMat.Stripe, TaxiMat.Trim);

        var mid = new ModelBuilder(3);
        mid.Hull(0, body, tailEnd, noseStart, true, true);
        mid.TopStrip(1, body, tailEnd, noseStart, 0.2f, 0.006f);
        Add("MidBody", mid, Vector3.zero, null, TaxiMat.Paint, TaxiMat.Stripe, TaxiMat.Trim);

        var nose = new ModelBuilder(3);
        nose.Hull(0, body, noseStart, body.Count - 1, true, true);
        nose.TopStrip(1, body, noseStart, body.Count - 1, 0.2f, 0.006f);
        nose.Box(2, new Vector3(0f, 0.74f, 2.105f), new Vector3(0.62f, 0.14f, 0.03f));   // grille
        Add("FrontNose", nose, new Vector3(0f, 0.615f, 1.96f), null, TaxiMat.Paint, TaxiMat.Stripe, TaxiMat.Trim);

        // Dark arch insides, and an underbody narrow enough for the front wheels to steer past.
        var under = new ModelBuilder(1);
        Underside(under, spec, 0, 0.51f);
        Add("Underbody", under, Vector3.zero, null, TaxiMat.Trim);

        var cabinSize = new Vector3(1.64f, 0.5f, 2.0f);
        var cabinAt = new Vector3(0f, 1.225f, -0.2f);
        var cabin = new ModelBuilder(1);
        cabin.Round(0, cabinAt, cabinSize, 0.12f, 2, topScaleX: 0.84f, topScaleZ: 0.74f, topShiftZ: -0.08f);
        Add("Cabin", cabin, cabinAt, null, TaxiMat.Glass);

        var roof = new ModelBuilder(2);
        var roofSize = new Vector3(cabinSize.x * 0.84f + 0.06f, 0.1f, cabinSize.z * 0.74f + 0.08f);
        roof.Round(0, new Vector3(0f, TaxiLightBar.y - 0.05f, -0.28f), roofSize, 0.05f);
        roof.Box(1, new Vector3(0f, TaxiLightBar.y + 0.003f, -0.28f), new Vector3(0.4f, 0.01f, roofSize.z - 0.1f));
        Add("Roof", roof, Vector3.zero, null, TaxiMat.Paint, TaxiMat.Stripe);

        var mirrors = new ModelBuilder(1);
        for (int sx = -1; sx <= 1; sx += 2)
            mirrors.Round(0, new Vector3(0.99f * sx, 1.05f, 0.62f), new Vector3(0.16f, 0.1f, 0.12f), 0.04f);
        Add("Mirrors", mirrors, Vector3.zero, null, TaxiMat.Trim);

        foreach (int sz in new[] { 1, -1 })
        {
            var bumper = new ModelBuilder(1);
            var at = new Vector3(0f, 0.5f, 2.08f * sz);
            bumper.Round(0, at, new Vector3(1.92f, 0.25f, 0.24f), 0.09f);
            Add(sz > 0 ? "FrontBumper" : "RearBumper", bumper, at, null, TaxiMat.Trim);
        }
        for (int i = 0; i < 2; i++)
        {
            int sx = i == 0 ? -1 : 1;
            var head = new ModelBuilder(1);
            var headAt = new Vector3(0.58f * sx, 0.76f, 2.11f);
            head.Round(0, headAt, new Vector3(0.38f, 0.14f, 0.05f), 0.025f);
            Add("Headlight", head, headAt, null, TaxiMat.Headlight);

            var tailLight = new ModelBuilder(1);
            var tailAt = new Vector3(0.6f * sx, 0.8f, -2.11f);
            tailLight.Round(0, tailAt, new Vector3(0.34f, 0.12f, 0.05f), 0.025f);
            Add("Taillight", tailLight, tailAt, null, TaxiMat.Taillight);
        }

        // Roof light bar: a base, the lit sign, and dark end caps with blocks for lettering on both faces
        // (like the shop signs). Positions are relative to the bar.
        var signBase = new ModelBuilder(1);
        signBase.Round(0, new Vector3(0f, 0.02f, 0f), new Vector3(0.96f, 0.04f, 0.32f), 0.02f);
        Add("Sign Base", signBase, Vector3.zero, "LightBar", TaxiMat.Stripe);
        var signBox = new ModelBuilder(1);
        signBox.Round(0, new Vector3(0f, 0.145f, 0f), new Vector3(0.8f, 0.21f, 0.24f), 0.05f);
        Add("Taxi Sign", signBox, Vector3.zero, "LightBar", TaxiMat.Sign);
        var blocks = new ModelBuilder(1);
        blocks.Round(0, new Vector3(-0.42f, 0.145f, 0f), new Vector3(0.07f, 0.22f, 0.26f), 0.035f);
        blocks.Round(0, new Vector3(0.42f, 0.145f, 0f), new Vector3(0.07f, 0.22f, 0.26f), 0.035f);
        float[] xs = { -0.24f, -0.08f, 0.08f, 0.24f };
        float[] ws = { 0.10f, 0.11f, 0.10f, 0.09f };
        for (int face = -1; face <= 1; face += 2)
            for (int i = 0; i < xs.Length; i++)
                blocks.Box(0, new Vector3(xs[i], 0.145f, face * 0.118f), new Vector3(ws[i], 0.105f, 0.018f));
        Add("LightBarBlocks", blocks, Vector3.zero, "LightBar", TaxiMat.Stripe);
        return parts;
    }

    /// <summary>
    /// The taxi's wheel: tyre (submesh 0) and silver hubcaps with dark spokes on both faces (1). Its axle is
    /// along Y, like Unity's cylinder, because CarController turns wheel meshes onto their side.
    /// </summary>
    public static Mesh TaxiWheel(float radius, float width)
    {
        var b = new ModelBuilder(2);
        b.Wheel(0, 1, 0, Vector3.zero, radius, width, 0, 14);
        b.Turn(Quaternion.Euler(0f, 0f, -90f));
        return b.Build("Taxi Wheel");
    }
}

/// <summary>The people on the sidewalks: still the blocky figures, with every edge rounded off.</summary>
public static class PeopleModels
{
    /// <summary>Torso, arms, head and eyes facing +Z, feet at the origin. A fare has the right arm raised to hail a taxi. Submeshes: 0 clothes, 1 skin, 2 eyes.</summary>
    public static Mesh Body(bool hailing)
    {
        var b = new ModelBuilder(3);
        b.Round(0, new Vector3(0f, 0.94f, 0f), new Vector3(0.48f, 0.72f, 0.27f), 0.11f);          // torso
        b.Round(0, new Vector3(-0.315f, 0.935f, 0f), new Vector3(0.13f, 0.61f, 0.14f), 0.065f);   // left arm
        var shoulder = new Vector3(0.315f, 1.24f, 0f);
        var raise = hailing ? Quaternion.AngleAxis(150f, Vector3.forward) : Quaternion.identity;
        b.Round(0, new Vector3(0.315f, 0.935f, 0f), new Vector3(0.13f, 0.61f, 0.14f), 0.065f, 1, raise, shoulder);
        b.Round(1, new Vector3(0f, 1.49f, 0f), new Vector3(0.38f, 0.38f, 0.38f), 0.15f, 2);       // head
        b.Box(2, new Vector3(-0.085f, 1.52f, 0.182f), new Vector3(0.06f, 0.07f, 0.02f));
        b.Box(2, new Vector3(0.085f, 1.52f, 0.182f), new Vector3(0.06f, 0.07f, 0.02f));
        return b.Build(hailing ? "Fare Body" : "Walker Body");
    }

    /// <summary>One leg, hanging down from its hip at the origin so it can swing.</summary>
    public static Mesh Leg(float hipHeight)
    {
        var b = new ModelBuilder(1);
        b.Round(0, new Vector3(0f, -hipHeight / 2f, 0f), new Vector3(0.17f, hipHeight, 0.18f), 0.08f);
        return b.Build("Leg");
    }
}
