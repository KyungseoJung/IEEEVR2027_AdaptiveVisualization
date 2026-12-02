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
        public GuideArrow(string name, Transform parent, Material mat) : base(name, parent)
        {
            m_Shaft = NewLine(m_Go.transform, "Shaft", mat);
            m_Head = NewLine(m_Go.transform, "Head", mat);
            m_Head.numCapVertices = 0;
            m_Head.widthCurve = new AnimationCurve(new Keyframe(0, 1), new Keyframe(1, 0));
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

    /// <summary>World-space text that faces the main camera.</summary>
    public class GuideLabel : GuideBase
    {
        readonly TextMesh m_Text;
        public GuideLabel(string name, Transform parent, float charSize = 0.004f) : base(name, parent)
        {
            m_Text = m_Go.AddComponent<TextMesh>();
            var font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            m_Text.font = font;
            m_Go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
            m_Text.fontSize = 64;
            m_Text.characterSize = charSize;
            m_Text.anchor = TextAnchor.MiddleCenter;
            m_Text.alignment = TextAlignment.Center;
        }

        public void Set(Vector3 pos, string text, Color c)
        {
            m_Go.transform.position = pos;
            var cam = Camera.main;
            if (cam) m_Go.transform.rotation = Quaternion.LookRotation(pos - cam.transform.position, Vector3.up);
            if (m_Text.text != text) m_Text.text = text;
            m_Text.color = c;
        }
    }
}
