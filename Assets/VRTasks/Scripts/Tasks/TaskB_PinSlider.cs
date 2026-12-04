using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRTasks
{
    /// <summary>
    /// Task B. Pin Removal and Constrained Sliding.
    /// A locking pin must be pulled out along its own axis before the slider can move along its rail
    /// to the target. Separation direction and movement direction are visualized differently.
    /// </summary>
    public class TaskB_PinSlider : TaskBase
    {
        public enum RailAxis { Horizontal, Vertical }
        public enum PullDirection { TowardUser, Up, Left, Right }

        [Serializable]
        public class TrialConfig
        {
            public RailAxis railAxis = RailAxis.Horizontal;
            public PullDirection pullDirection = PullDirection.TowardUser;
            [Tooltip("Distance the pin must be pulled before it disengages (m).")]
            public float pullDistance = 0.03f;
            [Tooltip("Slider travel from start to target (m).")]
            public float targetDistance = 0.20f;
            [Tooltip("Success when |slider - target| <= tolerance on release (m).")]
            public float targetTolerance = 0.01f;
        }

        [Header("Task B")]
        public List<TrialConfig> trials = new List<TrialConfig>
        {
            new TrialConfig { railAxis = RailAxis.Horizontal, pullDirection = PullDirection.TowardUser, pullDistance = 0.03f, targetDistance = 0.20f },
            new TrialConfig { railAxis = RailAxis.Horizontal, pullDirection = PullDirection.Up,         pullDistance = 0.04f, targetDistance = 0.30f },
            new TrialConfig { railAxis = RailAxis.Vertical,   pullDirection = PullDirection.TowardUser, pullDistance = 0.03f, targetDistance = 0.18f },
            new TrialConfig { railAxis = RailAxis.Vertical,   pullDirection = PullDirection.Right,      pullDistance = 0.04f, targetDistance = 0.24f },
        };
        [Tooltip("Target = far end of the rail (end stop). Off: start + targetDistance.")]
        public bool targetAtRailEnd = true;
        [Tooltip("Hand-to-object distance under which the Grasp phase (and its visualization) starts (m).")]
        public float graspZone = 0.07f;
        [Tooltip("Perpendicular hand drag that counts as a wrong-direction separation attempt (m).")]
        public float wrongDirThreshold = 0.025f;

        protected override string TaskName => "TaskB_PinSlider";
        protected override int TrialCount => trials.Count;
        protected override string TrialHeader =>
            "railAxis,pullDirection,pullDistance,targetDistance,tolerance," +
            "separationTime,wrongDirAttempts,lockedSliderAttempts,sliderMoveTime,finalErrorMm,totalTime";

        // Geometry (positions in local space of `world`)
        TrialConfig m_Cfg;
        Transform m_Slider, m_Pin;
        Graspable m_GSlider, m_GPin;
        Vector3 m_RailOrigin, m_RailDir;
        float m_SMin, m_SMax, m_STarget, m_SStartPos;
        Vector3 m_PinAxis, m_PinBase;
        Quaternion m_PinRot, m_SliderRot;
        Vector3 m_PanelNormal; // toward participant

        // State
        bool m_PinEngaged;
        bool m_PinCleared; // pin freed and released
        bool m_FocusSlider;
        float m_PinPull;
        bool m_WrongActive;
        bool m_LockedAttemptActive;
        float m_ReleaseFlashUntil;

        // Metrics
        float m_TPinFirstGrab, m_TPinFreed, m_TSliderFirstGrab;
        int m_WrongDir, m_LockedAttempts;

        // Guides
        GuideArrow m_PullArrow, m_MoveArrow;
        GuideLine m_RangeLine, m_TargetZone;
        GuideLabel m_PullLabel;

        protected override string HudExtra =>
            $"\nwrong-dir {m_WrongDir}  locked {m_LockedAttempts}";

        protected override void BuildTrial(int index)
        {
            m_Cfg = trials[index];
            m_PinEngaged = true;
            m_PinCleared = false;
            m_FocusSlider = false;
            m_PinPull = 0f;
            m_WrongActive = m_LockedAttemptActive = false;
            m_TPinFirstGrab = m_TPinFreed = m_TSliderFirstGrab = -1f;
            m_WrongDir = m_LockedAttempts = 0;
            m_ReleaseFlashUntil = 0f;

            m_PanelNormal = Vector3.back;
            Material powder = Finish(new Color(0.86f, 0.87f, 0.88f), 0.35f);
            Material anodDark = Finish(new Color(0.16f, 0.17f, 0.19f), 0.55f, 0.7f);
            Material steel = Pal(mats ? mats.brushedSteel : null, new Color(0.7f, 0.7f, 0.72f));
            Material bright = Pal(mats ? mats.brightSteel : null, new Color(0.85f, 0.85f, 0.87f));

            // Base foot + upright panel (powder-coated) with mounting screws.
            MakeMesh("Base", world, MeshGen.RoundedBox(new Vector3(0.72f, 0.016f, 0.16f), 0.004f, 2, 0.2f), anodDark,
                new Vector3(0f, 0.008f, 0.13f), Quaternion.identity);
            MakeMesh("Panel", world, MeshGen.RoundedBox(new Vector3(0.7f, 0.4f, 0.02f), 0.006f, 3, 0.3f), powder,
                new Vector3(0f, 0.216f, 0.13f), Quaternion.identity);
            foreach (var (x, y) in new[] { (-0.33f, 0.04f), (0.33f, 0.04f), (-0.33f, 0.39f), (0.33f, 0.39f) })
                Screw(world, new Vector3(x, y, 0.12f), Vector3.back, 0.009f);

            const float sliderZ = 0.085f;
            Vector3 sliderSize = new Vector3(0.05f, 0.05f, 0.04f);
            float start;
            Vector3 railCenter, railSize;
            if (m_Cfg.railAxis == RailAxis.Horizontal)
            {
                m_RailOrigin = new Vector3(0f, 0.14f, sliderZ);
                m_RailDir = Vector3.right;
                m_SMin = -0.22f; m_SMax = 0.22f; start = -0.15f;
                railCenter = new Vector3(0f, 0.14f, 0.1125f);
                railSize = new Vector3(0.5f, 0.018f, 0.015f);
            }
            else
            {
                m_RailOrigin = new Vector3(0f, 0f, sliderZ);
                m_RailDir = Vector3.up;
                m_SMin = 0.06f; m_SMax = 0.36f; start = 0.08f;
                railCenter = new Vector3(0f, 0.21f, 0.1125f);
                railSize = new Vector3(0.018f, 0.34f, 0.015f);
            }
            MakeMesh("Rail", world, MeshGen.RoundedBox(railSize, 0.003f, 2, 0.12f), steel, railCenter, Quaternion.identity);
            float railHalf = Vector3.Dot(railSize, m_RailDir) * 0.5f;
            for (int sgn = -1; sgn <= 1; sgn += 2)
            {
                Vector3 end = railCenter + m_RailDir * sgn * (railHalf + 0.008f);
                MakeMesh("EndStop", world, MeshGen.RoundedBox(new Vector3(0.016f, 0.016f, 0.03f), 0.003f, 2, 0.1f), anodDark,
                    new Vector3(end.x, end.y, 0.105f), Quaternion.identity, false);
                Screw(world, railCenter + m_RailDir * sgn * (railHalf - 0.02f) + Vector3.back * 0.0075f, Vector3.back, 0.007f);
            }
            m_SStartPos = start;
            m_STarget = targetAtRailEnd ? m_SMax : Mathf.Clamp(start + m_Cfg.targetDistance, m_SMin, m_SMax);

            // Target plate on the panel behind the slider's goal position.
            Vector3 tgt = m_RailOrigin + m_RailDir * m_STarget;
            Vector3 plate = m_RailDir == Vector3.right ? new Vector3(0.05f + 2f * m_Cfg.targetTolerance, 0.09f, 0.004f)
                                                       : new Vector3(0.09f, 0.05f + 2f * m_Cfg.targetTolerance, 0.004f);
            var tMat = Finish(new Color(0.2f, 0.75f, 0.35f), 0.5f);
            tMat.EnableKeyword("_EMISSION");
            tMat.SetColor("_EmissionColor", new Color(0.05f, 0.25f, 0.1f));
            MakeMesh("Target", world, MeshGen.RoundedBox(plate, 0.0015f, 1, 0.1f), tMat,
                new Vector3(tgt.x, tgt.y, 0.118f), Quaternion.identity, false);

            // Slider carriage (anodized blue).
            m_SliderRot = Quaternion.identity;
            var slider = MakeMesh("Slider", world, MeshGen.RoundedBox(sliderSize, 0.006f, 3, 0.1f),
                Finish(new Color(0.12f, 0.32f, 0.72f), 0.68f, 0.75f), m_RailOrigin + m_RailDir * start, m_SliderRot);
            m_Slider = slider.transform;
            m_GSlider = slider.AddComponent<Graspable>();
            m_GSlider.physicsWhenReleased = false;
            m_GSlider.constraint = new SliderConstraint(this);
            m_GSlider.Grabbed += OnGrabbed;
            m_GSlider.Released += OnReleased;

            // Pin
            m_PinAxis = PinAxisLocal(m_Cfg.pullDirection);
            if (Mathf.Abs(Vector3.Dot(m_PinAxis, m_RailDir)) > 0.5f)
            {
                Debug.LogWarning("[TaskB] Pull direction parallel to rail; using TowardUser.");
                m_PinAxis = Vector3.back;
            }
            float half = Mathf.Abs(Vector3.Dot(m_PinAxis, sliderSize * 0.5f));
            const float exposed = 0.03f;
            float shaftLen = m_Cfg.pullDistance + exposed;
            m_PinBase = m_Slider.localPosition + m_PinAxis * (half + exposed);
            m_PinRot = Quaternion.FromToRotation(Vector3.up, m_PinAxis);

            var pin = new GameObject("Pin");
            m_Pin = pin.transform;
            m_Pin.SetParent(world, false);
            m_Pin.localPosition = m_PinBase;
            m_Pin.localRotation = m_PinRot;
            // Red knurled pull knob + bright steel shaft with chamfered tip.
            MakeMesh("Head", m_Pin, MeshGen.ChamferCylinder(0.016f, -0.007f, 0.008f, 0.0025f, 0.004f, 48, 0.05f,
                    (a, k) => k >= 2 && k <= 3 ? 1f + 0.035f * Mathf.Max(0f, Mathf.Cos(a * 18f)) : 1f),
                Finish(new Color(0.85f, 0.12f, 0.1f), 0.6f), Vector3.zero, Quaternion.identity);
            MakeMesh("Shaft", m_Pin, MeshGen.ChamferCylinder(0.006f, -shaftLen, -0.006f, 0.0025f, 0f, 32, 0.05f),
                bright, Vector3.zero, Quaternion.identity);
            var rb = pin.AddComponent<Rigidbody>();
            rb.mass = 0.03f;
            rb.isKinematic = true;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            m_GPin = pin.AddComponent<Graspable>();
            m_GPin.physicsWhenReleased = false; // stays in the slider until freed
            m_GPin.constraint = new PinConstraint(this);
            m_GPin.Grabbed += OnGrabbed;
            m_GPin.Released += OnReleased;

            m_GSlider.yieldTo = new[] { m_GPin };

            // Guides
            m_PullArrow = NewArrow("PullGuide");
            m_PullLabel = NewLabel("PullLabel");
            m_PullLabel.EnableOutline(new Color(0f, 0f, 0f, 0.9f));
            m_MoveArrow = NewArrow("MoveGuide");
            // Dark border so the arrows stand out on the light desk / panel.
            m_PullArrow.EnableOutline(guideMat, new Color(0f, 0f, 0f, 0.85f));
            m_MoveArrow.EnableOutline(guideMat, new Color(0f, 0f, 0f, 0.85f));
            m_RangeLine = NewLine("RangeGuide");
            m_TargetZone = NewLine("TargetZoneGuide");
            HideGuides();
        }

        static Vector3 PinAxisLocal(PullDirection d)
        {
            switch (d)
            {
                case PullDirection.Up: return Vector3.up;
                case PullDirection.Left: return Vector3.left;
                case PullDirection.Right: return Vector3.right;
                default: return Vector3.back;
            }
        }

        void HideGuides()
        {
            m_PullArrow.Visible = m_PullLabel.Visible = false;
            m_MoveArrow.Visible = m_RangeLine.Visible = m_TargetZone.Visible = false;
        }

        float SliderS => Vector3.Dot(m_Slider.localPosition - m_RailOrigin, m_RailDir);

        // ---------------------------------------------------------------- events

        void OnGrabbed(Graspable g, int hand)
        {
            if (g != m_GPin && g != m_GSlider) return;
            if (g == m_GPin)
            {
                if (m_TPinFirstGrab < 0f) m_TPinFirstGrab = Time.time;
                LogEvent("Grab", "pin hand=" + hand);
            }
            else
            {
                if (!m_PinEngaged && m_TSliderFirstGrab < 0f) m_TSliderFirstGrab = Time.time;
                LogEvent("Grab", "slider hand=" + hand + (m_PinEngaged ? " locked" : ""));
            }
        }

        void OnReleased(Graspable g, int hand)
        {
            if (trialDone || (g != m_GPin && g != m_GSlider)) return;
            m_ReleaseFlashUntil = Time.time + 0.3f;
            if (g == m_GPin)
            {
                LogEvent("Release", "pin engaged=" + m_PinEngaged);
                if (!m_PinEngaged)
                {
                    m_PinCleared = true;
                    m_GPin.physicsWhenReleased = true;
                    m_GPin.SetKinematic(false);
                    LogEvent("ReleaseLoad", "pin");
                }
                m_WrongActive = false;
            }
            else
            {
                m_LockedAttemptActive = false;
                float err = SliderS - m_STarget;
                LogEvent("Release", "slider errMm=" + F(err * 1000f, "F1"));
                if (!m_PinEngaged && Mathf.Abs(err) <= m_Cfg.targetTolerance)
                {
                    LogEvent("ReleaseLoad", "slider");
                    Succeed(err);
                }
            }
        }

        void Succeed(float err)
        {
            float sep = m_TPinFirstGrab >= 0f && m_TPinFreed >= 0f ? m_TPinFreed - m_TPinFirstGrab : -1f;
            float move = m_TSliderFirstGrab >= 0f ? Time.time - m_TSliderFirstGrab : -1f;
            HideGuides();
            CompleteTrial(new[]
            {
                m_Cfg.railAxis.ToString(), m_Cfg.pullDirection.ToString(), F(m_Cfg.pullDistance), F(m_STarget - m_SStartPos),
                F(m_Cfg.targetTolerance), F(sep, "F3"), m_WrongDir.ToString(), m_LockedAttempts.ToString(),
                F(move, "F3"), F(err * 1000f, "F2"), F(TrialTime, "F3")
            });
        }

        // ---------------------------------------------------------------- constraints

        class PinConstraint : IGraspConstraint
        {
            readonly TaskB_PinSlider t;
            public PinConstraint(TaskB_PinSlider task) { t = task; }

            public Pose Constrain(Graspable g, Pose desired)
            {
                if (!t.m_PinEngaged) return desired;

                Transform w = t.world;
                Vector3 local = w.InverseTransformPoint(desired.position);
                Vector3 rel = local - t.m_PinBase;
                float along = Vector3.Dot(rel, t.m_PinAxis);
                float perp = (rel - t.m_PinAxis * along).magnitude;

                bool wrong = perp > t.wrongDirThreshold || along < -0.015f;
                if (wrong && !t.m_WrongActive)
                {
                    t.m_WrongActive = true;
                    t.m_WrongDir++;
                    t.LogEvent("WrongDirectionAttempt", $"perpMm={F(perp * 1000f, "F1")} alongMm={F(along * 1000f, "F1")}");
                }
                else if (t.m_WrongActive && perp < t.wrongDirThreshold * 0.5f && along > -0.005f)
                    t.m_WrongActive = false;

                t.m_PinPull = Mathf.Clamp(along, 0f, t.m_Cfg.pullDistance);
                if (along >= t.m_Cfg.pullDistance)
                {
                    t.m_PinEngaged = false;
                    t.m_TPinFreed = Time.time;
                    t.LogEvent("PinDisengaged", "time=" + F(t.m_TPinFreed - t.m_TPinFirstGrab, "F3"));
                    var p = new Pose(w.TransformPoint(t.m_PinBase + t.m_PinAxis * t.m_Cfg.pullDistance), w.rotation * t.m_PinRot);
                    g.transform.SetPositionAndRotation(p.position, p.rotation);
                    g.RebaseOffset(); // no jump when the pin becomes free
                    return p;
                }
                return new Pose(w.TransformPoint(t.m_PinBase + t.m_PinAxis * t.m_PinPull), w.rotation * t.m_PinRot);
            }
        }

        class SliderConstraint : IGraspConstraint
        {
            readonly TaskB_PinSlider t;
            public SliderConstraint(TaskB_PinSlider task) { t = task; }

            public Pose Constrain(Graspable g, Pose desired)
            {
                Transform w = t.world;
                Vector3 local = w.InverseTransformPoint(desired.position);
                float s = Vector3.Dot(local - t.m_RailOrigin, t.m_RailDir);
                Quaternion rot = w.rotation * t.m_SliderRot;

                if (t.m_PinEngaged)
                {
                    if (!t.m_LockedAttemptActive && Mathf.Abs(s - t.SliderS) > 0.015f)
                    {
                        t.m_LockedAttemptActive = true;
                        t.m_LockedAttempts++;
                        t.LogEvent("LockedSliderAttempt");
                    }
                    return new Pose(g.transform.position, rot);
                }
                s = Mathf.Clamp(s, t.m_SMin, t.m_SMax);
                return new Pose(w.TransformPoint(t.m_RailOrigin + t.m_RailDir * s), rot);
            }
        }

        // ---------------------------------------------------------------- per frame

        protected override void TickTask()
        {
            // Target switches to the slider once the pin has been released and the fingers left it.
            if (m_PinCleared && !m_FocusSlider && m_GPin.contactMask[0] == 0 && m_GPin.contactMask[1] == 0)
                m_FocusSlider = true;
            Graspable focus = m_FocusSlider ? m_GSlider : m_GPin;
            string target = m_FocusSlider ? "slider" : "pin";

            int activeHand = Classify(focus, focus == m_GPin && m_PinEngaged, false, 0f, out Subtask sub);
            SetPhase(sub, target);
            Subtask viz = VizElement(sub);

            // V1 / V2 hand representation.
            ApplyHandViz(activeHand, sub, focus);

            // V3 guides
            HideGuides();
            if (!V3) return;
            Transform w = world;
            // ⑦ separation direction from Grasp completion: whenever the seated pin is held.
            if (focus == m_GPin && m_PinEngaged && m_GPin.IsGrabbed)
            {
                NoteViz("V3  Separation direction guide");
                Vector3 head = w.TransformPoint(m_PinBase + m_PinAxis * m_PinPull);
                Vector3 end = w.TransformPoint(m_PinBase + m_PinAxis * (m_Cfg.pullDistance + 0.03f));
                // Offset the arrow sideways, on the side away from the gripping hand, so the hand
                // does not cover it (it is also drawn on top of the hand).
                Vector3 axisW = w.TransformDirection(m_PinAxis);
                Vector3 palm = HandTracking.Instance.hands[m_GPin.GrabHand].PalmPose.position;
                Vector3 away = Vector3.ProjectOnPlane(head - palm, axisW);
                Vector3 basis = w.TransformDirection(Vector3.Cross(m_PinAxis, m_PanelNormal));
                if (basis.sqrMagnitude < 0.1f) basis = away.sqrMagnitude > 1e-6f ? away : w.right;
                else if (Vector3.Dot(basis, away) < 0f) basis = -basis;
                Vector3 side = basis.normalized * 0.06f;
                m_PullArrow.Visible = true;
                m_PullArrow.Set(head + side, end + side, new Color(1f, 0.55f, 0.08f, 1f), 0.007f);
                m_PullLabel.Visible = true;
                float remain = Mathf.Max(0f, m_Cfg.pullDistance - m_PinPull) * 1000f;
                m_PullLabel.Set(end + side * 1.5f, $"PULL {remain:F0} mm", new Color(1f, 0.55f, 0.08f));
            }
            // ③ movement range only for the constrained (rail) move; the freed pin gets none.
            else if (viz == Subtask.Move && focus == m_GSlider && m_GSlider.IsGrabbed)
            {
                NoteViz("V3  Movement direction / range guide");
                Vector3 off = m_PanelNormal * 0.035f;
                m_RangeLine.Visible = true;
                m_RangeLine.Set(w.TransformPoint(m_RailOrigin + m_RailDir * m_SMin + off),
                    w.TransformPoint(m_RailOrigin + m_RailDir * m_SMax + off), new Color(1f, 1f, 1f, 0.45f), 0.004f);
                m_TargetZone.Visible = true;
                m_TargetZone.Set(w.TransformPoint(m_RailOrigin + m_RailDir * (m_STarget - m_Cfg.targetTolerance) + off),
                    w.TransformPoint(m_RailOrigin + m_RailDir * (m_STarget + m_Cfg.targetTolerance) + off),
                    new Color(0.2f, 1f, 0.4f, 0.95f), 0.012f);
                float s = SliderS;
                if (Mathf.Abs(s - m_STarget) > m_Cfg.targetTolerance)
                {
                    m_MoveArrow.Visible = true;
                    m_MoveArrow.Set(w.TransformPoint(m_RailOrigin + m_RailDir * s + off * 1.4f),
                        w.TransformPoint(m_RailOrigin + m_RailDir * m_STarget + off * 1.4f), new Color(1f, 0.9f, 0.2f, 1f), 0.007f);
                }
            }
        }
    }
}
