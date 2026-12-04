using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRTasks
{
    /// <summary>
    /// Task C. Manual Threaded Fastening (after MacHAND / Roeder / NIST assembly boards).
    /// A thumb nut is aligned with a bolt that points horizontally at the participant, so turning it is
    /// a pronation/supination about the forearm's long axis. Hand twist about the bolt axis drives the
    /// nut along the thread; at the seat the nut stops and further tightening twist accumulates as a
    /// virtual torque input until a threshold marks the joint as fastened.
    /// </summary>
    public class TaskC_ThreadedFastening : TaskBase
    {
        public enum TightenDirection { Clockwise, CounterClockwise }

        [Serializable]
        public class TrialConfig
        {
            [Tooltip("Thumb nut outer radius (m).")] public float nutRadius = 0.025f;
            [Tooltip("Radial alignment tolerance for thread engagement (m).")] public float alignTolerance = 0.005f;
            [Tooltip("Axis angle tolerance for thread engagement (deg).")] public float angleTolerance = 12f;
            [Tooltip("Tightening direction as seen by the participant.")] public TightenDirection direction = TightenDirection.Clockwise;
            [Tooltip("Turns from thread engagement to the seat.")] public float requiredTurns = 3f;
            [Tooltip("Virtual tightening input needed after seating (deg of extra twist).")] public float pressureThreshold = 60f;
        }

        [Header("Task C")]
        [Tooltip("Scales every trial's pressureThreshold (extra twist needed after seating).")]
        public float pressureMultiplier = 2f;
        float PressureThreshold => m_Cfg.pressureThreshold * pressureMultiplier;

        public List<TrialConfig> trials = new List<TrialConfig>
        {
            new TrialConfig { nutRadius = 0.028f, alignTolerance = 0.006f, angleTolerance = 15f, direction = TightenDirection.Clockwise, requiredTurns = 0.5f, pressureThreshold = 45f },
            new TrialConfig { nutRadius = 0.025f, alignTolerance = 0.005f, angleTolerance = 12f, direction = TightenDirection.Clockwise, requiredTurns = 0.75f, pressureThreshold = 60f },
            new TrialConfig { nutRadius = 0.025f, alignTolerance = 0.004f, angleTolerance = 10f, direction = TightenDirection.CounterClockwise, requiredTurns = 0.75f, pressureThreshold = 60f },
            new TrialConfig { nutRadius = 0.021f, alignTolerance = 0.003f, angleTolerance = 8f, direction = TightenDirection.Clockwise, requiredTurns = 1f, pressureThreshold = 90f },
        };
        public float boltRadius = 0.008f;
        public float boltLength = 0.06f;
        public float nutThickness = 0.018f;
        public float graspZone = 0.07f;
        public float positionZone = 0.07f;
        [Tooltip("Loosening twist within one grasp that counts as a wrong-direction rotation (deg).")]
        public float wrongDirThreshold = 20f;

        protected override string TaskName => "TaskC_ThreadedFastening";
        protected override int TrialCount => trials.Count;
        protected override string TrialHeader =>
            "nutRadius,alignTolerance,angleTolerance,direction,requiredTurns,pressureThreshold," +
            "alignTime,alignPosErrMm,alignAngErrDeg,turnTime,wrongDirRotations,pressureTime,forearmAxisDevDeg,fastened,totalTime";

        const float WasherThick = 0.003f;

        TrialConfig m_Cfg;
        Transform m_Nut;
        Graspable m_GNut;
        Vector3 m_P0;        // bolt base on the panel face (local)
        Vector3 m_A;         // bolt axis toward the participant (local)
        Quaternion m_N0;     // local rotation mapping nut +Y to bolt axis
        float m_SStart, m_SFinal, m_Pitch, m_Sign;

        enum NutState { Free, Threaded, Seated }
        NutState m_State;
        float m_S;           // nut back-face distance from the panel along the axis
        float m_Theta;       // nut twist about the axis (deg, accumulated)
        float m_Tighten;     // accumulated tightening since engagement (deg, signed by direction)
        float m_Pressure;    // virtual tightening input after seating (deg)
        bool m_Fastened;
        float m_PrevHandTwist;
        float m_LastGrabTime = -1f;
        float m_LoosenAcc;
        bool m_WrongActive;
        int m_WrongDir;

        float m_TAlignStart = -1f, m_TEngaged = -1f, m_TSeated = -1f, m_TFastened = -1f;
        float m_AlignPos, m_AlignAng;
        double m_ForearmDevSum; int m_ForearmDevN;
        float m_ReleaseFlashUntil;
        float m_PrevPressure;

        // live (local)
        Vector3 m_LiveCenter, m_LiveAxis;
        float m_LiveRadial, m_LiveAng, m_LiveTipDist;

        GuideLine m_BoltAxis, m_NutAxis, m_RadialLine;
        GuideRing m_TipRing;
        GuideArc m_TurnArc;
        GuideGauge m_PressureGauge;
        GuideLabel m_Label;
        GuideGhost m_NutGhost;

        protected override string HudExtra =>
            $"\nstate {m_State}  turns {Mathf.Max(0f, m_Tighten) / 360f:F2}/{m_Cfg.requiredTurns:F1}  wrong {m_WrongDir}  input {m_Pressure:F0}/{PressureThreshold:F0}";

        protected override void BuildTrial(int index)
        {
            m_Cfg = trials[index];
            m_State = NutState.Free;
            m_Theta = m_Tighten = m_Pressure = 0f;
            m_Fastened = false;
            m_LastGrabTime = -1f;
            m_LoosenAcc = 0f;
            m_WrongActive = false;
            m_WrongDir = 0;
            m_TAlignStart = m_TEngaged = m_TSeated = m_TFastened = -1f;
            m_ForearmDevSum = 0; m_ForearmDevN = 0;
            m_ReleaseFlashUntil = 0f;
            m_PrevPressure = 0f;
            m_Sign = m_Cfg.direction == TightenDirection.Clockwise ? 1f : -1f;

            Material powder = Finish(new Color(0.86f, 0.87f, 0.88f), 0.35f);
            Material anodDark = Finish(new Color(0.16f, 0.17f, 0.19f), 0.55f, 0.7f);
            Material bright = Pal(mats ? mats.brightSteel : null, new Color(0.85f, 0.85f, 0.87f));
            Material steel = Pal(mats ? mats.brushedSteel : null, new Color(0.7f, 0.7f, 0.72f));

            // Upright panel.
            MakeMesh("Base", world, MeshGen.RoundedBox(new Vector3(0.42f, 0.016f, 0.16f), 0.004f, 2, 0.2f), anodDark,
                new Vector3(0f, 0.008f, 0.13f), Quaternion.identity);
            MakeMesh("Panel", world, MeshGen.RoundedBox(new Vector3(0.4f, 0.3f, 0.02f), 0.006f, 3, 0.3f), powder,
                new Vector3(0f, 0.166f, 0.13f), Quaternion.identity);
            foreach (var (x, y) in new[] { (-0.18f, 0.04f), (0.18f, 0.04f), (-0.18f, 0.29f), (0.18f, 0.29f) })
                Screw(world, new Vector3(x, y, 0.12f), Vector3.back, 0.009f);

            // Bolt pointing at the participant.
            m_P0 = new Vector3(0f, 0.16f, 0.12f);
            m_A = Vector3.back;
            m_N0 = Quaternion.FromToRotation(Vector3.up, m_A);
            MakeMesh("Washer", world, MeshGen.Tube(0.018f, boltRadius + 0.0005f, 0f, WasherThick, 0.0006f, 64, 0.05f), steel,
                m_P0, m_N0, false);
            MakeMesh("Bolt", world, ThreadedShaft(boltRadius, boltLength, 0.0025f), bright, m_P0, m_N0, false);

            m_SFinal = WasherThick;
            m_SStart = boltLength - 0.006f;
            m_Pitch = (m_SStart - m_SFinal) / Mathf.Max(0.5f, m_Cfg.requiredTurns);

            // Tray and thumb nut lying flat.
            Vector3 tray = new Vector3(-0.17f, 0f, 0.0f);
            MakeMesh("Tray", world, MeshGen.RoundedBox(new Vector3(0.1f, 0.01f, 0.1f), 0.004f, 2, 0.2f), anodDark,
                tray + Vector3.up * 0.005f, Quaternion.identity).AddComponent<BoxCollider>();
            var nut = new GameObject("ThumbNut");
            m_Nut = nut.transform;
            m_Nut.SetParent(world, false);
            m_Nut.localPosition = tray + Vector3.up * (0.01f + nutThickness / 2);
            m_Nut.localRotation = Quaternion.identity;
            float rn = m_Cfg.nutRadius, h = nutThickness / 2;
            MakeMesh("Knurl", m_Nut, MeshGen.Tube(rn, boltRadius + 0.004f, -h, h, 0.002f, 120, 0.05f,
                    (a, k) => k == 4 || k == 5 ? 1f - 0.045f * (0.5f + 0.5f * Mathf.Cos(a * 30f)) : 1f),
                Finish(new Color(0.07f, 0.07f, 0.08f), 0.45f), Vector3.zero, Quaternion.identity);
            MakeMesh("Insert", m_Nut, MeshGen.Tube(boltRadius + 0.004f, boltRadius + 0.0003f, -h + 0.001f, h - 0.001f, 0.0008f, 48, 0.05f),
                Finish(new Color(0.78f, 0.62f, 0.3f), 0.7f, 1f), Vector3.zero, Quaternion.identity, false);
            var rb = nut.AddComponent<Rigidbody>();
            rb.mass = 0.04f;
            rb.isKinematic = true;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            m_GNut = nut.AddComponent<Graspable>();
            m_GNut.releaseMargin = 0.035f;
            m_GNut.constraint = new NutConstraint(this);
            m_GNut.Grabbed += OnGrabbed;
            m_GNut.Released += OnReleased;

            m_BoltAxis = NewLine("BoltAxis");
            m_NutAxis = NewLine("NutAxis");
            m_RadialLine = NewLine("RadialErr");
            m_TipRing = NewRing("TipRing");
            m_TurnArc = NewArc("TurnArc");
            m_PressureGauge = NewGauge("PressureGauge");
            m_Label = NewLabel("Label");
            m_NutGhost = NewGhost("NutTargetPose", m_Nut);
            HideGuides();
        }

        static Mesh ThreadedShaft(float r, float len, float visualPitch)
        {
            float rootR = r - 0.0009f;
            var prof = new List<Vector2> { new Vector2(0f, 0f), new Vector2(rootR, 0f) };
            float y = 0.002f;
            prof.Add(new Vector2(rootR, y));
            while (y + visualPitch < len - 0.003f)
            {
                prof.Add(new Vector2(r, y + visualPitch * 0.5f));
                prof.Add(new Vector2(rootR, y + visualPitch));
                y += visualPitch;
            }
            prof.Add(new Vector2(rootR, len - 0.0015f));
            prof.Add(new Vector2(rootR - 0.0015f, len));
            prof.Add(new Vector2(0f, len));
            return MeshGen.Lathe(prof, 40, 0.05f);
        }

        void HideGuides()
        {
            m_BoltAxis.Visible = m_NutAxis.Visible = m_RadialLine.Visible = m_TipRing.Visible = false;
            m_TurnArc.Visible = m_PressureGauge.Visible = m_Label.Visible = false;
            m_NutGhost.Visible = false;
        }

        // ---------------------------------------------------------------- events

        void OnGrabbed(Graspable g, int hand)
        {
            if (g != m_GNut) return;
            LogEvent("Grab", $"hand={hand} state={m_State}");
        }

        void OnReleased(Graspable g, int hand)
        {
            if (trialDone || g != m_GNut) return;
            m_ReleaseFlashUntil = Time.time + 0.3f;
            m_LoosenAcc = 0f;
            m_WrongActive = false;
            LogEvent("Release", $"state={m_State} turns={F(m_Tighten / 360f, "F2")} input={F(m_Pressure, "F0")}");
            if (m_Fastened)
            {
                LogEvent("ReleaseLoad", "fastened");
                HideGuides();
                float alignTime = m_TAlignStart >= 0f && m_TEngaged >= 0f ? m_TEngaged - m_TAlignStart : -1f;
                float turnTime = m_TEngaged >= 0f && m_TSeated >= 0f ? m_TSeated - m_TEngaged : -1f;
                float pressTime = m_TSeated >= 0f && m_TFastened >= 0f ? m_TFastened - m_TSeated : -1f;
                float dev = m_ForearmDevN > 0 ? (float)(m_ForearmDevSum / m_ForearmDevN) : -1f;
                CompleteTrial(new[]
                {
                    F(m_Cfg.nutRadius), F(m_Cfg.alignTolerance), F(m_Cfg.angleTolerance, "F1"), m_Cfg.direction.ToString(),
                    F(m_Cfg.requiredTurns, "F2"), F(PressureThreshold, "F0"), F(alignTime, "F3"), F(m_AlignPos * 1000f, "F2"),
                    F(m_AlignAng, "F2"), F(turnTime, "F3"), m_WrongDir.ToString(), F(pressTime, "F3"), F(dev, "F1"), "1", F(TrialTime, "F3")
                });
            }
        }

        // ---------------------------------------------------------------- constraint

        /// <summary>Twist angle (deg) of world rotation q about unit axis a.</summary>
        static float Twist(Quaternion q, Vector3 a)
        {
            float d = q.x * a.x + q.y * a.y + q.z * a.z;
            return 2f * Mathf.Atan2(d, q.w) * Mathf.Rad2Deg;
        }

        class NutConstraint : IGraspConstraint
        {
            readonly TaskC_ThreadedFastening t;
            public NutConstraint(TaskC_ThreadedFastening task) { t = task; }

            public Pose Constrain(Graspable g, Pose desired)
            {
                Transform w = t.world;
                Vector3 aW = w.TransformDirection(t.m_A);
                Quaternion n0W = w.rotation * t.m_N0;
                Vector3 c = w.InverseTransformPoint(desired.position);
                Vector3 axis = Quaternion.Inverse(w.rotation) * (desired.rotation * Vector3.up);
                Vector3 rel = c - t.m_P0;
                float along = Vector3.Dot(rel, t.m_A);
                t.m_LiveCenter = c;
                t.m_LiveAxis = axis;
                t.m_LiveRadial = (rel - t.m_A * along).magnitude;
                float ang = Vector3.Angle(axis, t.m_A);
                t.m_LiveAng = Mathf.Min(ang, 180f - ang);
                t.m_LiveTipDist = Vector3.Distance(c, t.m_P0 + t.m_A * (t.m_SStart + t.nutThickness / 2));

                float handTwist = Twist(desired.rotation * Quaternion.Inverse(n0W), aW);
                if (!Mathf.Approximately(g.GrabTime, t.m_LastGrabTime))
                {
                    t.m_LastGrabTime = g.GrabTime;
                    t.m_PrevHandTwist = handTwist;
                }
                float dTwist = Mathf.DeltaAngle(t.m_PrevHandTwist, handTwist);
                t.m_PrevHandTwist = handTwist;

                if (t.m_State == NutState.Free)
                {
                    float back = along - t.nutThickness / 2;
                    bool aligned = t.m_LiveRadial <= t.m_Cfg.alignTolerance && t.m_LiveAng <= t.m_Cfg.angleTolerance;
                    if (aligned && back <= t.m_SStart && along > t.m_SStart - 0.02f)
                    {
                        t.m_State = NutState.Threaded;
                        t.m_S = t.m_SStart;
                        t.m_Theta = Twist(desired.rotation * Quaternion.Inverse(n0W), aW);
                        t.m_Tighten = 0f;
                        t.m_TEngaged = Time.time;
                        t.m_AlignPos = t.m_LiveRadial;
                        t.m_AlignAng = t.m_LiveAng;
                        g.physicsWhenReleased = false;
                        t.LogEvent("ThreadEngaged", $"radialMm={F(t.m_LiveRadial * 1000f, "F1")} ang={F(t.m_LiveAng, "F1")}");
                        return t.NutPose();
                    }
                    // Keep the free nut above the desk / tray and out of the bolt.
                    float tilt = Vector3.Angle(axis, Vector3.up) * Mathf.Deg2Rad;
                    float lowest = c.y - (t.m_Cfg.nutRadius * Mathf.Sin(tilt) + t.nutThickness / 2 * Mathf.Abs(Mathf.Cos(tilt)));
                    float floorY = Mathf.Abs(c.x + 0.17f) < 0.06f && Mathf.Abs(c.z) < 0.06f ? 0.01f : 0f;
                    if (lowest < floorY) c.y += floorY - lowest;
                    return new Pose(w.TransformPoint(c), desired.rotation);
                }

                // Threaded or seated: rotation about the bolt axis only.
                float tightenDelta = dTwist * t.m_Sign;
                if (tightenDelta < 0f)
                {
                    t.m_LoosenAcc += -tightenDelta;
                    if (!t.m_WrongActive && t.m_LoosenAcc > t.wrongDirThreshold)
                    {
                        t.m_WrongActive = true;
                        t.m_WrongDir++;
                        t.LogEvent("WrongDirectionRotation", t.m_State.ToString());
                    }
                }
                else if (tightenDelta > 0f)
                {
                    t.m_LoosenAcc = Mathf.Max(0f, t.m_LoosenAcc - tightenDelta);
                    if (t.m_LoosenAcc < 1f) t.m_WrongActive = false;
                }

                // Forearm long axis vs bolt axis while turning (wrist forward points toward the fingers).
                var hs = HandTracking.Instance.hands[g.GrabHand];
                Vector3 forearm = hs.rot[HJ.Wrist] * Vector3.forward;
                t.m_ForearmDevSum += Vector3.Angle(forearm, -aW);
                t.m_ForearmDevN++;

                if (t.m_State == NutState.Threaded)
                {
                    // Pull the nut straight off the tip when it is not yet threaded in.
                    if (t.m_Tighten <= 0f && along > t.m_SStart + t.nutThickness / 2 + 0.03f)
                    {
                        t.m_State = NutState.Free;
                        g.physicsWhenReleased = true;
                        t.LogEvent("ThreadDisengaged");
                        return desired;
                    }
                    t.m_Tighten = Mathf.Max(t.m_Tighten + tightenDelta, -30f);
                    t.m_Theta += dTwist;
                    float s = t.m_SStart - Mathf.Max(0f, t.m_Tighten) / 360f * t.m_Pitch;
                    if (s <= t.m_SFinal)
                    {
                        s = t.m_SFinal;
                        t.m_State = NutState.Seated;
                        t.m_TSeated = Time.time;
                        t.m_Pressure = 0f;
                        t.LogEvent("Seated", $"turns={F(t.m_Tighten / 360f, "F2")}");
                    }
                    t.m_S = s;
                }
                else
                {
                    // Seated: nut no longer moves; tightening twist becomes virtual input.
                    if (!t.m_Fastened)
                    {
                        t.m_Pressure = Mathf.Max(0f, t.m_Pressure + tightenDelta);
                        if (t.m_Pressure >= t.PressureThreshold)
                        {
                            t.m_Fastened = true;
                            t.m_TFastened = Time.time;
                            t.LogEvent("Fastened", $"input={F(t.m_Pressure, "F0")}");
                        }
                    }
                }
                return t.NutPose();
            }
        }

        Pose NutPose()
        {
            Transform w = world;
            Vector3 c = m_P0 + m_A * (m_S + nutThickness / 2);
            Quaternion r = w.rotation * (Quaternion.AngleAxis(m_Theta, m_A) * m_N0);
            return new Pose(w.TransformPoint(c), r);
        }

        // ---------------------------------------------------------------- per frame

        protected override void TickTask()
        {
            float pressureRate = (m_Pressure - m_PrevPressure) / Mathf.Max(Time.deltaTime, 1e-4f);
            m_PrevPressure = m_Pressure;
            bool inZone = m_GNut.IsGrabbed && m_State == NutState.Free && m_LiveTipDist < positionZone;
            int activeHand = Classify(m_GNut, false, inZone, m_Fastened ? 0f : pressureRate, out Subtask sub);
            SetPhase(sub, sub == Subtask.Position ? "align" : "nut");
            Subtask viz = VizElement(sub);
            if (viz == Subtask.Position && m_TAlignStart < 0f) m_TAlignStart = Time.time;

            // V1 / V2, plus V4 finger tint (input / threshold) while tightening the seated nut.
            ApplyHandViz(activeHand, sub, m_GNut,
                m_State == NutState.Seated ? m_Pressure / Mathf.Max(PressureThreshold, 1e-4f) : -1f);

            HideGuides();
            // V3 alignment guide during Position.
            if (V3 && viz == Subtask.Position && m_GNut.IsGrabbed) DrawAlignGuides();
            // V3 rotation direction/range for the whole turning cycle, re-grips included (④).
            else if (V3 && m_State == NutState.Threaded) DrawTurnGuides();
            // V4 current input vs. threshold while seated, until the hand lets go after fastening (⑨).
            else if (V4 && m_State == NutState.Seated && (!m_Fastened || m_GNut.IsGrabbed || viz == Subtask.ReleaseLoad))
                DrawPressureGuides();
        }

        static readonly Color Ok = new Color(0.25f, 1f, 0.45f, 0.95f);
        static readonly Color Warn = new Color(1f, 0.82f, 0.2f, 0.95f);
        static readonly Color Bad = new Color(1f, 0.3f, 0.25f, 0.95f);
        static readonly Color Accent = new Color(1f, 0.55f, 0.15f, 0.95f);

        void DrawAlignGuides()
        {
            NoteViz("V3  Position / angle alignment guide");
            Transform w = world;
            Vector3 aW = w.TransformDirection(m_A);
            Vector3 tip = w.TransformPoint(m_P0 + m_A * boltLength);
            bool posOk = m_LiveRadial <= m_Cfg.alignTolerance;
            bool angOk = m_LiveAng <= m_Cfg.angleTolerance;

            // Only two elements: the target pose (translucent nut on the bolt tip, green when position and
            // angle are within tolerance) and a faint bolt-axis extension to slide the nut along.
            m_NutGhost.Visible = true;
            m_NutGhost.Set(w.TransformPoint(m_P0 + m_A * (m_SStart + nutThickness / 2)), w.rotation * m_N0,
                posOk && angOk ? new Color(0.3f, 0.9f, 0.5f, 0.6f) : new Color(0.55f, 0.85f, 1f, 0.6f));
            m_BoltAxis.Visible = true;
            m_BoltAxis.Set(tip, tip + aW * 0.10f, new Color(1f, 1f, 1f, 0.55f), 0.0016f);
        }

        void DrawTurnGuides()
        {
            NoteViz("V3  Rotation direction / range guide");
            Transform w = world;
            Vector3 aW = w.TransformDirection(m_A);
            Vector3 face = w.TransformPoint(m_P0 + m_A * (m_S + nutThickness + 0.002f));
            float remainingTurns = Mathf.Max(0f, (m_S - m_SFinal) / m_Pitch);
            // Rotation that tightens = +m_Sign about the axis toward the participant (Unity: positive appears clockwise from the tip).
            float sweep = Mathf.Clamp(remainingTurns, 0.15f, 0.97f) * 360f * m_Sign;
            Vector3 start = w.up;
            m_TurnArc.Visible = true;
            m_TurnArc.Set(face, aW, start, m_Cfg.nutRadius + 0.018f, sweep, m_WrongActive ? Bad : Ok, 0.004f);
            // Rotation axis (bolt axis through the nut), extended toward the participant.
            m_BoltAxis.Visible = true;
            m_BoltAxis.Set(w.TransformPoint(m_P0), face + aW * 0.07f, new Color(1f, 1f, 1f, 0.6f), 0.002f);
            m_Label.Visible = true;
            m_Label.Set(face + w.up * (m_Cfg.nutRadius + 0.045f),
                m_WrongActive ? "WRONG WAY"
                    : $"{(m_Sign > 0 ? "CW" : "CCW")}  {Mathf.Max(0f, m_Tighten):F0}° / {remainingTurns * 360f + Mathf.Max(0f, m_Tighten):F0}°",
                m_WrongActive ? Bad : Ok);
        }

        void DrawPressureGuides()
        {
            NoteViz("V4  Input / threshold");
            Transform w = world;
            Vector3 face = w.TransformPoint(m_P0 + m_A * (m_S + nutThickness + 0.002f));
            Vector3 right = w.right;
            float r = m_Cfg.nutRadius;
            float full = PressureThreshold * 1.25f;
            Color c = m_Fastened ? Ok : Warn;
            m_PressureGauge.Visible = true;
            m_PressureGauge.Set(face + right * (r + 0.02f) + w.up * -0.03f, face + right * (r + 0.02f) + w.up * 0.05f, right,
                m_Pressure / full, 1f / 1.25f, c, 0.009f);
            m_Label.Visible = true;
            // Text in a calm, non-fluorescent green once fastened (the gauge keeps its colors).
            m_Label.Set(face + right * (r + 0.02f) + w.up * 0.065f, m_Fastened ? "FASTENED - RELEASE" : "TIGHTEN",
                m_Fastened ? new Color(0.42f, 0.72f, 0.5f) : c);
        }
    }
}
