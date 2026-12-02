using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRTasks
{
    /// <summary>
    /// Procedural meshes with bevels and chamfers so task parts read as machined parts.
    /// UVs are in meters / uvTile so tiled PBR materials keep a consistent texel scale.
    /// </summary>
    public static class MeshGen
    {
        class Builder
        {
            public readonly List<Vector3> v = new List<Vector3>();
            public readonly List<Vector3> n = new List<Vector3>();
            public readonly List<Vector2> uv = new List<Vector2>();
            public readonly List<int> t = new List<int>();

            public int Add(Vector3 p, Vector3 normal, Vector2 tex)
            {
                v.Add(p); n.Add(normal); uv.Add(tex);
                return v.Count - 1;
            }

            /// <summary>Adds triangle a,b,c facing `outward` (fixes winding automatically).</summary>
            public void Tri(int a, int b, int c, Vector3 outward)
            {
                Vector3 cr = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
                if (Vector3.Dot(cr, outward) >= 0f) { t.Add(a); t.Add(b); t.Add(c); }
                else { t.Add(a); t.Add(c); t.Add(b); }
            }

            public Mesh Build(string name)
            {
                var m = new Mesh { name = name };
                if (v.Count > 65000) m.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                m.SetVertices(v);
                m.SetNormals(n);
                m.SetUVs(0, uv);
                m.SetTriangles(t, 0);
                m.RecalculateBounds();
                m.RecalculateTangents();
                return m;
            }
        }

        // ------------------------------------------------------------------ rounded box

        /// <summary>Box centered at origin with rounded edges of the given radius.</summary>
        public static Mesh RoundedBox(Vector3 size, float radius, int segments = 3, float uvTile = 0.25f)
        {
            var b = new Builder();
            Vector3 h = size * 0.5f;
            radius = Mathf.Clamp(radius, 0f, Mathf.Min(h.x, Mathf.Min(h.y, h.z)) * 0.999f);
            segments = Mathf.Max(1, segments);
            Vector3 inner = h - Vector3.one * radius;

            // face normal, U axis, V axis (U x V = N)
            var faces = new[]
            {
                (Vector3.right, Vector3.up, Vector3.forward),
                (Vector3.left, Vector3.forward, Vector3.up),
                (Vector3.up, Vector3.forward, Vector3.right),
                (Vector3.down, Vector3.right, Vector3.forward),
                (Vector3.forward, Vector3.right, Vector3.up),
                (Vector3.back, Vector3.up, Vector3.right),
            };

            foreach (var (N, U, V) in faces)
            {
                float hu = Vector3.Dot(h, Abs(U)), hv = Vector3.Dot(h, Abs(V)), hn = Vector3.Dot(h, Abs(N));
                float[] cu = Coords(hu, radius, segments), cv = Coords(hv, radius, segments);
                int nu = cu.Length, nv = cv.Length;
                int start = b.v.Count;
                for (int j = 0; j < nv; j++)
                for (int i = 0; i < nu; i++)
                {
                    Vector3 p = U * cu[i] + V * cv[j] + N * hn;
                    Vector3 c = new Vector3(Mathf.Clamp(p.x, -inner.x, inner.x), Mathf.Clamp(p.y, -inner.y, inner.y), Mathf.Clamp(p.z, -inner.z, inner.z));
                    Vector3 d = p - c;
                    Vector3 nn = d.sqrMagnitude > 1e-12f ? d.normalized : N;
                    if (radius > 0f) p = c + nn * radius;
                    b.Add(p, radius > 0f ? nn : N, new Vector2(cu[i] / uvTile, cv[j] / uvTile));
                }
                for (int j = 0; j < nv - 1; j++)
                for (int i = 0; i < nu - 1; i++)
                {
                    int a = start + j * nu + i, a1 = a + 1, a2 = a + nu, a3 = a2 + 1;
                    b.Tri(a, a1, a2, N);
                    b.Tri(a1, a3, a2, N);
                }
            }
            return b.Build("RoundedBox");
        }

        static Vector3 Abs(Vector3 a) => new Vector3(Mathf.Abs(a.x), Mathf.Abs(a.y), Mathf.Abs(a.z));

        static float[] Coords(float h, float r, int seg)
        {
            if (r <= 0f) return new[] { -h, h };
            var c = new float[seg * 2 + 2];
            for (int k = 0; k <= seg; k++) c[k] = -h + r * k / seg;
            for (int k = 0; k <= seg; k++) c[seg + 1 + k] = h - r * (seg - k) / seg;
            return c;
        }

        // ------------------------------------------------------------------ lathe

        /// <summary>
        /// Revolves a profile (x = radius, y = height) around +Y. Order the profile from the bottom
        /// center outward and up to the top center. Each profile edge gets its own normals (crisp chamfers).
        /// radiusMul(angleRad, profileIndex) can modulate radius (e.g. knurling); return 1 for none.
        /// </summary>
        public static Mesh Lathe(IList<Vector2> profile, int segments = 48, float uvTile = 0.1f,
            Func<float, int, float> radiusMul = null, bool smooth = false)
        {
            var b = new Builder();
            float vAcc = 0f;
            for (int k = 0; k < profile.Count - 1; k++)
            {
                Vector2 p0 = profile[k], p1 = profile[k + 1];
                Vector2 d = p1 - p0;
                float len = d.magnitude;
                if (len < 1e-6f) continue;
                Vector2 n2 = new Vector2(d.y, -d.x) / len; // outward in (r, y)

                int start = b.v.Count;
                for (int i = 0; i <= segments; i++)
                {
                    float a = i * Mathf.PI * 2f / segments;
                    float ca = Mathf.Cos(a), sa = Mathf.Sin(a);
                    float m0 = radiusMul != null ? radiusMul(a, k) : 1f;
                    float m1 = radiusMul != null ? radiusMul(a, k + 1) : 1f;
                    Vector3 n3 = new Vector3(n2.x * ca, n2.y, n2.x * sa).normalized;
                    float circU = a * Mathf.Max(p0.x, p1.x) / uvTile;
                    b.Add(new Vector3(p0.x * m0 * ca, p0.y, p0.x * m0 * sa), n3, new Vector2(circU, vAcc / uvTile));
                    b.Add(new Vector3(p1.x * m1 * ca, p1.y, p1.x * m1 * sa), n3, new Vector2(circU, (vAcc + len) / uvTile));
                }
                for (int i = 0; i < segments; i++)
                {
                    int a0 = start + i * 2, a1 = a0 + 1, b0 = a0 + 2, b1 = a0 + 3;
                    float mid = (i + 0.5f) * Mathf.PI * 2f / segments;
                    Vector3 outward = new Vector3(n2.x * Mathf.Cos(mid), n2.y, n2.x * Mathf.Sin(mid));
                    if (p0.x > 1e-6f || p1.x > 1e-6f)
                    {
                        if (p0.x > 1e-6f) b.Tri(a0, b0, a1, outward);
                        if (p1.x > 1e-6f) b.Tri(a1, b0, b1, outward);
                    }
                }
                vAcc += len;
            }
            var mesh = b.Build("Lathe");
            if (smooth) mesh.RecalculateNormals();
            return mesh;
        }

        /// <summary>Closed cylinder along +Y from y0 to y1 with chamfered rims.</summary>
        public static Mesh ChamferCylinder(float radius, float y0, float y1, float chamferBottom, float chamferTop,
            int segments = 48, float uvTile = 0.1f, Func<float, int, float> radiusMul = null)
        {
            var prof = new List<Vector2> { new Vector2(0f, y0) };
            if (chamferBottom > 0f) { prof.Add(new Vector2(radius - chamferBottom, y0)); prof.Add(new Vector2(radius, y0 + chamferBottom)); }
            else prof.Add(new Vector2(radius, y0));
            if (chamferTop > 0f) { prof.Add(new Vector2(radius, y1 - chamferTop)); prof.Add(new Vector2(radius - chamferTop, y1)); }
            else prof.Add(new Vector2(radius, y1));
            prof.Add(new Vector2(0f, y1));
            return Lathe(prof, segments, uvTile, radiusMul);
        }

        // ------------------------------------------------------------------ keyed hole board

        public struct HoleSpec
        {
            public float radius;     // round bore radius
            public float notchWidth; // keyway width (0 = plain round hole)
            public float notchDepth; // keyway extent beyond the bore radius
            public float angleDeg;   // keyway direction = Quaternion.Euler(0, angleDeg, 0) * Vector3.right
            public float depth;      // bore depth below the top face
        }

        /// <summary>
        /// Board on a cols x rows grid of square cells, top face at y = 0, bottom at -thickness,
        /// centered on the origin in XZ. Cells with a hole get a keyed bore with a closed floor.
        /// </summary>
        public static Mesh KeyedBoard(int cols, int rows, float cell, float thickness, Func<int, int, HoleSpec?> holeAt,
            float uvTile = 0.2f, int circleSegments = 96)
        {
            var b = new Builder();
            float w = cols * cell, d = rows * cell;
            for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                Vector3 center = new Vector3(-w / 2 + (c + 0.5f) * cell, 0f, -d / 2 + (r + 0.5f) * cell);
                var hs = holeAt(c, r);
                if (hs == null) { Quad(b, center, cell * 0.5f, uvTile); continue; }
                HoleCell(b, center, cell * 0.5f, hs.Value, uvTile, circleSegments);
            }

            // Outer walls and bottom.
            float hw = w / 2, hd = d / 2, y0 = -thickness;
            WallQuad(b, new Vector3(-hw, y0, -hd), new Vector3(hw, y0, -hd), thickness, Vector3.back, uvTile);
            WallQuad(b, new Vector3(hw, y0, hd), new Vector3(-hw, y0, hd), thickness, Vector3.forward, uvTile);
            WallQuad(b, new Vector3(-hw, y0, hd), new Vector3(-hw, y0, -hd), thickness, Vector3.left, uvTile);
            WallQuad(b, new Vector3(hw, y0, -hd), new Vector3(hw, y0, hd), thickness, Vector3.right, uvTile);
            int a0 = b.Add(new Vector3(-hw, y0, -hd), Vector3.down, new Vector2(-hw, -hd) / uvTile);
            int a1 = b.Add(new Vector3(hw, y0, -hd), Vector3.down, new Vector2(hw, -hd) / uvTile);
            int a2 = b.Add(new Vector3(hw, y0, hd), Vector3.down, new Vector2(hw, hd) / uvTile);
            int a3 = b.Add(new Vector3(-hw, y0, hd), Vector3.down, new Vector2(-hw, hd) / uvTile);
            b.Tri(a0, a1, a2, Vector3.down);
            b.Tri(a0, a2, a3, Vector3.down);
            return b.Build("KeyedBoard");
        }

        static void Quad(Builder b, Vector3 c, float h, float uvTile)
        {
            Vector3[] p = { c + new Vector3(-h, 0, -h), c + new Vector3(h, 0, -h), c + new Vector3(h, 0, h), c + new Vector3(-h, 0, h) };
            int[] i = new int[4];
            for (int k = 0; k < 4; k++) i[k] = b.Add(p[k], Vector3.up, new Vector2(p[k].x, p[k].z) / uvTile);
            b.Tri(i[0], i[1], i[2], Vector3.up);
            b.Tri(i[0], i[2], i[3], Vector3.up);
        }

        static void WallQuad(Builder b, Vector3 p0, Vector3 p1, float h, Vector3 n, float uvTile)
        {
            float len = Vector3.Distance(p0, p1);
            int a = b.Add(p0, n, new Vector2(0, 0));
            int c = b.Add(p1, n, new Vector2(len / uvTile, 0));
            int e = b.Add(p1 + Vector3.up * h, n, new Vector2(len / uvTile, h / uvTile));
            int f = b.Add(p0 + Vector3.up * h, n, new Vector2(0, h / uvTile));
            b.Tri(a, c, e, n);
            b.Tri(a, e, f, n);
        }

        /// <summary>Distance from the bore center to the keyed outline along azimuth theta (radians, XZ plane).</summary>
        public static float HoleRadiusAt(float theta, HoleSpec h)
        {
            if (h.notchWidth <= 0f || h.notchDepth <= 0f) return h.radius;
            Vector3 nd = Quaternion.Euler(0f, h.angleDeg, 0f) * Vector3.right;
            float phi = Mathf.Atan2(nd.z, nd.x);
            float a = Mathf.DeltaAngle(phi * Mathf.Rad2Deg, theta * Mathf.Rad2Deg) * Mathf.Deg2Rad;
            float ca = Mathf.Cos(a), sa = Mathf.Abs(Mathf.Sin(a));
            if (ca <= 0f) return h.radius;
            float far = h.radius + h.notchDepth;
            float tEnd = far / ca;
            float tSide = sa > 1e-6f ? (h.notchWidth * 0.5f) / sa : float.PositiveInfinity;
            return Mathf.Max(h.radius, Mathf.Min(tEnd, tSide));
        }

        static void HoleCell(Builder b, Vector3 c, float half, HoleSpec h, float uvTile, int segs)
        {
            // Sample angles: uniform + exact notch / square corners so sharp features stay sharp.
            var angles = new List<float>();
            for (int i = 0; i < segs; i++) angles.Add(i * Mathf.PI * 2f / segs);
            for (int k = 0; k < 4; k++) angles.Add(Mathf.PI * 0.25f + k * Mathf.PI * 0.5f);
            if (h.notchWidth > 0f && h.notchDepth > 0f)
            {
                Vector3 nd = Quaternion.Euler(0f, h.angleDeg, 0f) * Vector3.right;
                float phi = Mathf.Atan2(nd.z, nd.x);
                float hw = h.notchWidth * 0.5f;
                float xIn = Mathf.Sqrt(Mathf.Max(0f, h.radius * h.radius - hw * hw));
                float far = h.radius + h.notchDepth;
                foreach (float s in new[] { -1f, 1f })
                {
                    float aIn = Mathf.Atan2(s * hw, xIn), aOut = Mathf.Atan2(s * hw, far);
                    angles.Add(phi + aIn + s * 1e-4f);
                    angles.Add(phi + aIn - s * 1e-4f);
                    angles.Add(phi + aOut);
                }
            }
            for (int i = 0; i < angles.Count; i++) angles[i] = Mathf.Repeat(angles[i], Mathf.PI * 2f);
            angles.Sort();

            int n = angles.Count;
            var inner = new Vector3[n];
            var outer = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                float t = angles[i];
                float ct = Mathf.Cos(t), st = Mathf.Sin(t);
                float rr = HoleRadiusAt(t, h);
                inner[i] = c + new Vector3(ct * rr, 0f, st * rr);
                float sq = half / Mathf.Max(Mathf.Abs(ct), Mathf.Abs(st));
                outer[i] = c + new Vector3(ct * sq, 0f, st * sq);
            }

            // Top face ring.
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                int a0 = b.Add(inner[i], Vector3.up, new Vector2(inner[i].x, inner[i].z) / uvTile);
                int a1 = b.Add(inner[j], Vector3.up, new Vector2(inner[j].x, inner[j].z) / uvTile);
                int a2 = b.Add(outer[i], Vector3.up, new Vector2(outer[i].x, outer[i].z) / uvTile);
                int a3 = b.Add(outer[j], Vector3.up, new Vector2(outer[j].x, outer[j].z) / uvTile);
                b.Tri(a0, a2, a3, Vector3.up);
                b.Tri(a0, a3, a1, Vector3.up);
            }

            // Bore wall (flat normals per edge, facing the bore axis) and floor.
            Vector3 down = Vector3.down * h.depth;
            float u = 0f;
            int floorCenter = b.Add(c + down, Vector3.up, new Vector2(c.x, c.z) / uvTile);
            for (int i = 0; i < n; i++)
            {
                int j = (i + 1) % n;
                Vector3 e = inner[j] - inner[i];
                if (e.sqrMagnitude < 1e-12f) continue;
                Vector3 nrm = Vector3.Cross(Vector3.up, e).normalized;
                Vector3 mid = (inner[i] + inner[j]) * 0.5f;
                if (Vector3.Dot(nrm, c - mid) < 0f) nrm = -nrm;
                float len = e.magnitude;
                int w0 = b.Add(inner[i], nrm, new Vector2(u / uvTile, 0f));
                int w1 = b.Add(inner[j], nrm, new Vector2((u + len) / uvTile, 0f));
                int w2 = b.Add(inner[j] + down, nrm, new Vector2((u + len) / uvTile, -h.depth / uvTile));
                int w3 = b.Add(inner[i] + down, nrm, new Vector2(u / uvTile, -h.depth / uvTile));
                b.Tri(w0, w1, w2, nrm);
                b.Tri(w0, w2, w3, nrm);
                u += len;

                int f0 = b.Add(inner[i] + down, Vector3.up, new Vector2(inner[i].x, inner[i].z) / uvTile);
                int f1 = b.Add(inner[j] + down, Vector3.up, new Vector2(inner[j].x, inner[j].z) / uvTile);
                b.Tri(floorCenter, f0, f1, Vector3.up);
            }
        }

        /// <summary>Tube (annulus extruded along +Y) with optional inner/outer chamfer at the top.</summary>
        public static Mesh Tube(float rOuter, float rInner, float y0, float y1, float chamfer, int segments = 48, float uvTile = 0.1f,
            Func<float, int, float> radiusMul = null)
        {
            var prof = new List<Vector2>
            {
                new Vector2(rInner, y1 - chamfer),
                new Vector2(rInner, y0 + chamfer),
                new Vector2(rInner + chamfer, y0),
                new Vector2(rOuter - chamfer, y0),
                new Vector2(rOuter, y0 + chamfer),
                new Vector2(rOuter, y1 - chamfer),
                new Vector2(rOuter - chamfer, y1),
                new Vector2(rInner + chamfer, y1),
                new Vector2(rInner, y1 - chamfer),
            };
            return Lathe(prof, segments, uvTile, radiusMul);
        }
    }
}
