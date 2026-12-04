using UnityEngine;

namespace VRTasks
{
    /// <summary>LineRenderer-based guide primitives. All positions are world space.</summary>
    public abstract class GuideBase
    {
        protected readonly GameObject m_Go;
        protected GuideBase(string name, Transform parent)
        {
            m_Go = new GameObject(name);
            m_Go.transform.SetParent(parent, false);
        }

        public bool Visible
        {
            get => m_Go.activeSelf;
            set { if (m_Go.activeSelf != value) m_Go.SetActive(value); }
        }

        public void Destroy() => Object.Destroy(m_Go);

        protected static LineRenderer NewLine(Transform parent, string name, Material mat)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var lr = go.AddComponent<LineRenderer>();
            lr.sharedMaterial = mat;
            lr.useWorldSpace = true;
            lr.numCapVertices = 4;
            lr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            lr.receiveShadows = false;
            lr.positionCount = 2;
            return lr;
        }

        protected static void SetColor(LineRenderer lr, Color c)
        {
            lr.startColor = c;
            lr.endColor = c;
        }
    }

    public class GuideLine : GuideBase
    {
        readonly LineRenderer m_Line;
        public GuideLine(string name, Transform parent, Material mat) : base(name, parent)
        {
            m_Line = NewLine(m_Go.transform, "Line", mat);
        }

        public void Set(Vector3 a, Vector3 b, Color c, float width = 0.004f)
        {
            m_Line.SetPosition(0, a);
            m_Line.SetPosition(1, b);
            m_Line.widthMultiplier = width;
            SetColor(m_Line, c);
        }
    }

    public class GuideArrow : GuideBase
    {
        readonly LineRenderer m_Shaft, m_Head;
        LineRenderer m_OutShaft, m_OutHead;
        Color m_OutColor;
        float m_OutWidth;

        public GuideArrow(string name, Transform parent, Material mat) : base(name, parent)
        {
            m_Shaft = NewLine(m_Go.transform, "Shaft", mat);
            m_Head = NewLine(m_Go.transform, "Head", mat);
            m_Head.numCapVertices = 0;
            m_Head.widthCurve = new AnimationCurve(new Keyframe(0, 1), new Keyframe(1, 0));
        }

        /// <summary>
        /// Dark border around the arrow (a wider copy drawn just before it), so it stands out on light or
        /// busy backgrounds. thickness is the border width on each side, in meters.
        /// </summary>
        public void EnableOutline(Material guideMat, Color color, float thickness = 0.0015f)
        {
            m_OutColor = color;
            m_OutWidth = thickness;
            if (m_OutShaft) return;
            var mat = new Material(guideMat) { renderQueue = guideMat.renderQueue - 1 };
            m_OutShaft = NewLine(m_Go.transform, "ShaftOutline", mat);
            m_OutHead = NewLine(m_Go.transform, "HeadOutline", mat);
            m_OutHead.numCapVertices = 0;
            m_OutHead.widthCurve = m_Head.widthCurve;
        }

        public void Set(Vector3 from, Vector3 to, Color c, float width = 0.005f)
        {
            Vector3 d = to - from;
            float len = d.magnitude;
            if (len < 1e-4f) { Visible = false; return; }
            Vector3 dir = d / len;
            float headLen = Mathf.Min(width * 4f, len * 0.6f);
            Vector3 headStart = to - dir * headLen;
            m_Shaft.SetPosition(0, from);
            m_Shaft.SetPosition(1, headStart);
            m_Shaft.widthMultiplier = width;
            m_Head.SetPosition(0, headStart);
            m_Head.SetPosition(1, to);
            m_Head.widthMultiplier = width * 3f;
            SetColor(m_Shaft, c);
            SetColor(m_Head, c);

            if (!m_OutShaft) return;
            float o = m_OutWidth;
            m_OutShaft.SetPosition(0, from - dir * o);
            m_OutShaft.SetPosition(1, headStart);
            m_OutShaft.widthMultiplier = width + 2f * o;
            // The head is a triangle (width 3w -> 0 over headLen); grow it so the border is ~o on every side.
            float slope = 1.5f * width / headLen;
            float tipExtra = o * Mathf.Sqrt(1f + slope * slope) / slope;
            m_OutHead.SetPosition(0, headStart - dir * o);
            m_OutHead.SetPosition(1, to + dir * tipExtra);
            m_OutHead.widthMultiplier = width * 3f * (headLen + o + tipExtra) / headLen; // similar, larger triangle
            SetColor(m_OutShaft, m_OutColor);
            SetColor(m_OutHead, m_OutColor);
        }
    }

    /// <summary>Circular arc around an axis with an arrow head at the end (rotation guide).</summary>
    public class GuideArc : GuideBase
    {
        const int Segments = 48;
        readonly LineRenderer m_Arc, m_Head;
        public GuideArc(string name, Transform parent, Material mat) : base(name, parent)
        {
            m_Arc = NewLine(m_Go.transform, "Arc", mat);
            m_Arc.positionCount = Segments + 1;
            m_Head = NewLine(m_Go.transform, "Head", mat);
            m_Head.numCapVertices = 0;
            m_Head.widthCurve = new AnimationCurve(new Keyframe(0, 1), new Keyframe(1, 0));
        }

        /// <param name="degrees">Signed sweep about axis (right-hand rule). Clamped to +-350.</param>
        public void Set(Vector3 center, Vector3 axis, Vector3 startDir, float radius, float degrees, Color c, float width = 0.004f)
        {
            degrees = Mathf.Clamp(degrees, -350f, 350f);
            axis = axis.normalized;
            startDir = Vector3.ProjectOnPlane(startDir, axis).normalized;
            if (Mathf.Abs(degrees) < 1f || startDir == Vector3.zero) { Visible = false; return; }

            for (int i = 0; i <= Segments; i++)
            {
                float a = degrees * i / Segments;
                m_Arc.SetPosition(i, center + Quaternion.AngleAxis(a, axis) * startDir * radius);
            }
            m_Arc.widthMultiplier = width;
            SetColor(m_Arc, c);

            Vector3 end = center + Quaternion.AngleAxis(degrees, axis) * startDir * radius;
            Vector3 tangent = Vector3.Cross(axis, end - center).normalized * Mathf.Sign(degrees);
            float headLen = width * 4f;
            m_Head.SetPosition(0, end - tangent * headLen * 0.3f);
            m_Head.SetPosition(1, end + tangent * headLen);
            m_Head.widthMultiplier = width * 3f;
            SetColor(m_Head, c);
        }
    }

    /// <summary>Closed circle around an axis.</summary>
    public class GuideRing : GuideBase
    {
        const int Segments = 48;
        readonly LineRenderer m_Ring;
        public GuideRing(string name, Transform parent, Material mat) : base(name, parent)
        {
            m_Ring = NewLine(m_Go.transform, "Ring", mat);
            m_Ring.positionCount = Segments;
            m_Ring.loop = true;
            m_Ring.numCapVertices = 0;
        }

        public void Set(Vector3 center, Vector3 axis, float radius, Color c, float width = 0.003f)
        {
            axis = axis.normalized;
            Vector3 u = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            for (int i = 0; i < Segments; i++)
                m_Ring.SetPosition(i, center + Quaternion.AngleAxis(360f * i / Segments, axis) * u * radius);
            m_Ring.widthMultiplier = width;
            SetColor(m_Ring, c);
        }
    }

    /// <summary>Linear gauge: background, fill, and threshold tick.</summary>
    public class GuideGauge : GuideBase
    {
        readonly LineRenderer m_Bg, m_Fill, m_Tick;
        public GuideGauge(string name, Transform parent, Material mat) : base(name, parent)
        {
            m_Bg = NewLine(m_Go.transform, "Bg", mat);
            m_Fill = NewLine(m_Go.transform, "Fill", mat);
            m_Tick = NewLine(m_Go.transform, "Tick", mat);
            m_Bg.numCapVertices = m_Fill.numCapVertices = m_Tick.numCapVertices = 0;
        }

        /// <param name="value01">Fill amount relative to full length.</param>
        /// <param name="threshold01">Position of the threshold tick.</param>
        public void Set(Vector3 start, Vector3 end, Vector3 tickNormal, float value01, float threshold01, Color fill, float width = 0.012f)
        {
            value01 = Mathf.Clamp01(value01);
            m_Bg.SetPosition(0, start);
            m_Bg.SetPosition(1, end);
            m_Bg.widthMultiplier = width;
            SetColor(m_Bg, new Color(1f, 1f, 1f, 0.25f));

            m_Fill.SetPosition(0, start);
            m_Fill.SetPosition(1, Vector3.Lerp(start, end, Mathf.Max(value01, 0.001f)));
            m_Fill.widthMultiplier = width * 0.8f;
            SetColor(m_Fill, fill);

            Vector3 t = Vector3.Lerp(start, end, threshold01);
            Vector3 n = tickNormal.normalized * width * 1.2f;
            m_Tick.SetPosition(0, t - n);
            m_Tick.SetPosition(1, t + n);
            m_Tick.widthMultiplier = width * 0.25f;
            SetColor(m_Tick, Color.white);
        }
    }

    /// <summary>
    /// Translucent copy of an object's meshes shown at a target pose (V3 precision alignment).
    /// The material should be a private instance (its color is changed per frame).
    /// </summary>
    public class GuideGhost : GuideBase
    {
        readonly Material m_Mat;
        public readonly System.Collections.Generic.List<Mesh> Meshes = new System.Collections.Generic.List<Mesh>();

        public GuideGhost(string name, Transform parent, Material mat, Transform source) : base(name, parent)
        {
            m_Mat = mat;
            foreach (var mf in source.GetComponentsInChildren<MeshFilter>())
            {
                if (!mf.sharedMesh) continue;
                var mesh = Object.Instantiate(mf.sharedMesh);
                var cols = new Color[mesh.vertexCount];
                for (int i = 0; i < cols.Length; i++) cols[i] = Color.white;
                mesh.colors = cols;
                Meshes.Add(mesh);

                Matrix4x4 rel = source.worldToLocalMatrix * mf.transform.localToWorldMatrix;
                var go = new GameObject(mf.name);
                go.transform.SetParent(m_Go.transform, false);
                go.transform.localPosition = rel.GetColumn(3);
                go.transform.localRotation = rel.rotation;
                go.transform.localScale = rel.lossyScale;
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = m_Mat;
                r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                r.receiveShadows = false;
            }
        }

        public void Set(Vector3 position, Quaternion rotation, Color c)
        {
            m_Go.transform.SetPositionAndRotation(position, rotation);
            m_Mat.color = c;
        }
    }

    /// <summary>World-space text that faces the main camera.</summary>
    public class GuideLabel : GuideBase
    {
        static readonly Vector2[] k_OutlineDirs =
        {
            new Vector2(1, 0), new Vector2(-1, 0), new Vector2(0, 1), new Vector2(0, -1),
            new Vector2(0.71f, 0.71f), new Vector2(-0.71f, 0.71f), new Vector2(0.71f, -0.71f), new Vector2(-0.71f, -0.71f)
        };

        readonly TextMesh m_Text;
        readonly MeshRenderer m_TextRenderer;
        TextMesh[] m_Outline;
        float m_OutlineFrac;

        public GuideLabel(string name, Transform parent, float charSize = 0.004f) : base(name, parent)
        {
            m_Text = m_Go.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            m_Text.font = font;
            // Own copy of the font material drawn on top of everything (hands included), like the line guides.
            m_TextRenderer = m_Go.GetComponent<MeshRenderer>();
            m_TextRenderer.sharedMaterial = NewFontMaterial(font, 3150);
            m_Text.fontSize = 64;
            m_Text.characterSize = charSize;
            m_Text.anchor = TextAnchor.MiddleCenter;
            m_Text.alignment = TextAlignment.Center;
        }

        static Material NewFontMaterial(Font font, int queue)
        {
            var mat = new Material(font.material);
            mat.SetFloat("unity_GUIZTestMode", (float)UnityEngine.Rendering.CompareFunction.Always);
            mat.renderQueue = queue;
            return mat;
        }

        public void Set(Vector3 pos, string text, Color c)
        {
            m_Go.transform.position = pos;
            var cam = Camera.main;
            // Parallel to the view plane and upright (no roll), so the text reads straight, not skewed.
            if (cam)
            {
                Vector3 f = cam.transform.forward;
                Vector3 up = Vector3.ProjectOnPlane(Vector3.up, f);
                m_Go.transform.rotation = Quaternion.LookRotation(f, up.sqrMagnitude > 1e-4f ? up : cam.transform.up);
            }
            if (m_Text.text != text) m_Text.text = text;
            m_Text.color = c;
            UpdateOutline();
        }

        /// <summary>
        /// Bold text with a dark border around each letter (8 offset copies drawn just before it), so the
        /// label reads on any background, e.g. the light wooden desk, without hiding what is behind it.
        /// thickness is the border width as a fraction of the text height.
        /// </summary>
        public void EnableOutline(Color color, float thickness = 0.06f)
        {
            m_Text.fontStyle = FontStyle.Bold;
            m_OutlineFrac = thickness;
            if (m_Outline == null)
            {
                var mat = NewFontMaterial(m_Text.font, 3149);
                m_Outline = new TextMesh[k_OutlineDirs.Length];
                for (int i = 0; i < m_Outline.Length; i++)
                {
                    var go = new GameObject("Outline" + i);
                    go.transform.SetParent(m_Go.transform, false);
                    var t = go.AddComponent<TextMesh>();
                    t.font = m_Text.font;
                    t.fontSize = m_Text.fontSize;
                    t.characterSize = m_Text.characterSize;
                    t.anchor = m_Text.anchor;
                    t.alignment = m_Text.alignment;
                    go.GetComponent<MeshRenderer>().sharedMaterial = mat;
                    m_Outline[i] = t;
                }
            }
            foreach (var t in m_Outline) { t.fontStyle = FontStyle.Bold; t.color = color; }
            UpdateOutline();
        }

        void UpdateOutline()
        {
            if (m_Outline == null) return;
            // Single line: bounds height is the text height in local units.
            float o = Mathf.Abs(m_TextRenderer.localBounds.size.y) * m_OutlineFrac;
            for (int i = 0; i < m_Outline.Length; i++)
            {
                var t = m_Outline[i];
                if (t.text != m_Text.text) t.text = m_Text.text;
                t.transform.localPosition = new Vector3(k_OutlineDirs[i].x * o, k_OutlineDirs[i].y * o, 0.0005f);
            }
        }
    }
}
