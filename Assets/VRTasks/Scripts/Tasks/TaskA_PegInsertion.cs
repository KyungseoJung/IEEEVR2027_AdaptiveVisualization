using System;
using System.Collections.Generic;
using UnityEngine;

namespace VRTasks
{
    /// <summary>
    /// Task A. Keyed Peg Insertion (after the Grooved Pegboard Test).
    /// A peg with a side key is pinched from the holder, its key rotated to match the target
    /// hole's keyway, and set a little way into the hole; letting go then completes the trial
    /// and the peg slides to the bottom. No pushing.
    /// </summary>
    public class TaskA_PegInsertion : TaskBase
    {
        [Serializable]
        public class TrialConfig
        {
            [Tooltip("Peg body radius (m).")] public float pegRadius = 0.009f;
            [Tooltip("Lateral alignment tolerance for entry; also the modeled radial clearance (m).")]
            public float positionTolerance = 0.004f;
            [Tooltip("Key angle tolerance for entry (deg).")] public float keyTolerance = 12f;
            [Tooltip("Axis tilt tolerance for entry (deg).")] public float tiltTolerance = 12f;
            [Tooltip("Initial key angle difference between the peg in the holder and the target keyway (deg).")]
            public float initialAngleDiff = 20f;
            [Tooltip("Target hole index on the 3x3 board (0..8, row-major from the participant side).")]
            [Range(0, 8)] public int targetHole = 4;
        }

        [Header("Task A")]
        public List<TrialConfig> trials = new List<TrialConfig>
        {
            new TrialConfig { pegRadius = 0.011f, positionTolerance = 0.005f, keyTolerance = 15f, initialAngleDiff = 20f,  targetHole = 4 },
            new TrialConfig { pegRadius = 0.011f, positionTolerance = 0.004f, keyTolerance = 12f, initialAngleDiff = -25f, targetHole = 2 },
            new TrialConfig { pegRadius = 0.008f, positionTolerance = 0.003f, keyTolerance = 10f, initialAngleDiff = 30f,  targetHole = 6 },
            new TrialConfig { pegRadius = 0.008f, positionTolerance = 0.0025f, keyTolerance = 8f, initialAngleDiff = -20f, targetHole = 8 },
        };
        [Tooltip("Keyway direction of each hole (deg), row-major.")]
        public float[] holeKeyAngles = { 0f, 90f, 180f, 270f, 45f, 135f, 225f, 315f, 30f };
        [Tooltip("Caps every trial's initial key-angle difference (deg) so the peg starts close to the hole's keyway.")]
        public float maxInitialAngleDiff = 30f;
        float InitialAngle => Mathf.Clamp(Mathf.DeltaAngle(0f, m_Cfg.initialAngleDiff), -maxInitialAngleDiff, maxInitialAngleDiff);
        public float pegLength = 0.055f;
        public float insertDepth = 0.035f;
        [Range(0.5f, 1f)] public float successDepthRatio = 0.95f;
        [Tooltip("Insertion depth after which releasing the aligned peg completes the trial (m). No pushing needed.")]
        public float minInsertDepth = 0.004f;
        public float graspZone = 0.07f;
        [Tooltip("Within this horizontal distance of the target the Position phase starts (m).")]
        public float positionZone = 0.06f;

        protected override string TaskName => "TaskA_PegInsertion";
        protected override int TrialCount => trials.Count;
        protected override string TrialHeader =>
            "pegRadius,positionTolerance,keyTolerance,tiltTolerance,initialAngleDiff,targetHole," +
            "totalTime,positionPhaseTime,entryPosErrMm,entryTiltDeg,entryKeyErrDeg,insertionFailures,finalDepthMm,success";

        const int Cols = 3, Rows = 3;
        const float Cell = 0.06f, BoardThick = 0.04f;
        const float KeyWidth = 0.004f, KeyDepth = 0.0035f;

        TrialConfig m_Cfg;
        Transform m_Peg;
        Graspable m_GPeg;
        Vector3 m_BoardCenter;  // local, top face center
        float m_BoardTopY;
        Vector3 m_HoleTop;      // local
        float m_HoleAngle;
        Vector3 m_SlotTop;      // holder slot center at holder top (local)
        float m_HolderTopY, m_SlotDepth, m_SlotRadius;
        Vector3 m_HolderHalf;   // local half-extent of the holder footprint
        Vector3 m_HolderCenter;

        bool m_Engaged;
        float m_Depth;
        bool m_FailActive;
        int m_Failures;
        bool m_EntryRecorded;
        float m_EntryPos, m_EntryTilt, m_EntryKey;
        float m_PositionTime;
        float m_ReleaseFlashUntil;

        // live alignment (local space), updated by the constraint
        float m_LivePos, m_LiveTilt, m_LiveKey;
        Vector3 m_LiveBottom, m_LiveAxis, m_LiveKeyDir;

        GuideRing m_HoleRing;
        GuideLine m_PosLine, m_HoleAxis, m_PegAxis;
        GuideArrow m_HoleKey, m_PegKey;
        GuideArc m_KeyArc;
        GuideGauge m_DepthGauge;
        GuideLabel m_Label;
        GuideGhost m_PegGhost;

        protected override string HudExtra => $"\nfailures {m_Failures}  depth {m_Depth * 1000f:F0}/{insertDepth * 1000f:F0} mm";

        protected override void BuildTrial(int index)
        {
            m_Cfg = trials[index];
            m_Engaged = false;
            m_Depth = 0f;
            m_FailActive = false;
            m_Failures = 0;
            m_EntryRecorded = false;
            m_PositionTime = 0f;
            m_ReleaseFlashUntil = 0f;

            Material bright = Pal(mats ? mats.brightSteel : null, new Color(0.85f, 0.85f, 0.87f));
            Material wood = Pal(mats ? mats.boardWood : null, new Color(0.8f, 0.65f, 0.45f));
            Material anodDark = Finish(new Color(0.16f, 0.17f, 0.19f), 0.55f, 0.7f);

            float r = m_Cfg.pegRadius;
            float clearance = m_Cfg.positionTolerance;
            int target = Mathf.Clamp(m_Cfg.targetHole, 0, Cols * Rows - 1);

            // Pegboard on an anodized base.
            m_BoardCenter = new Vector3(0.07f, 0.006f + BoardThick, 0.11f);
            m_BoardTopY = m_BoardCenter.y;
            MakeMesh("BoardBase", world, MeshGen.RoundedBox(new Vector3(Cols * Cell + 0.03f, 0.006f, Rows * Cell + 0.03f), 0.003f, 2, 0.2f),
                anodDark, new Vector3(m_BoardCenter.x, 0.003f, m_BoardCenter.z), Quaternion.identity, false);
            var board = MakeMesh("Pegboard", world, MeshGen.KeyedBoard(Cols, Rows, Cell, BoardThick, (c, row) =>
                new MeshGen.HoleSpec
                {
                    radius = r + clearance,
                    notchWidth = KeyWidth + clearance,
                    notchDepth = KeyDepth + clearance * 0.5f,
                    angleDeg = holeKeyAngles[(row * Cols + c) % holeKeyAngles.Length],
                    depth = insertDepth + 0.002f
                }, 0.25f), wood, m_BoardCenter, Quaternion.identity, false);
            var bc = board.AddComponent<BoxCollider>();
            bc.center = new Vector3(0f, -BoardThick / 2, 0f);
            bc.size = new Vector3(Cols * Cell, BoardThick, Rows * Cell);
            foreach (var (x, z) in new[] { (-1, -1), (1, -1), (-1, 1), (1, 1) })
                Screw(world, new Vector3(m_BoardCenter.x + x * (Cols * Cell / 2 + 0.008f), 0.006f, m_BoardCenter.z + z * (Rows * Cell / 2 + 0.008f)), Vector3.up, 0.007f);

            int tc = target % Cols, tr = target / Cols;
            m_HoleTop = m_BoardCenter + new Vector3(-Cols * Cell / 2 + (tc + 0.5f) * Cell, 0f, -Rows * Cell / 2 + (tr + 0.5f) * Cell);
            m_HoleAngle = holeKeyAngles[target % holeKeyAngles.Length];

            // Target marker: thin accent ring inlaid around the target hole (always visible, both conditions).
            var ringMat = Finish(new Color(0.2f, 0.5f, 0.95f), 0.6f);
            ringMat.EnableKeyword("_EMISSION");
            ringMat.SetColor("_EmissionColor", new Color(0.05f, 0.15f, 0.4f));
            MakeMesh("TargetRing", world, MeshGen.Tube(r + clearance + KeyDepth + 0.009f, r + clearance + KeyDepth + 0.006f, 0f, 0.0008f, 0f, 64),
                ringMat, m_HoleTop, Quaternion.identity, false);

            // Holder (storage) with three round slots.
            m_SlotRadius = r + KeyDepth + 0.003f;
            m_SlotDepth = 0.02f;
            m_HolderTopY = 0.03f;
            m_HolderCenter = new Vector3(-0.17f, m_HolderTopY, 0.02f);
            m_HolderHalf = new Vector3(0.09f, 0f, 0.03f);
            var holder = MakeMesh("Holder", world, MeshGen.KeyedBoard(3, 1, 0.06f, m_HolderTopY, (c, row) =>
                new MeshGen.HoleSpec { radius = m_SlotRadius, depth = m_SlotDepth }, 0.2f), anodDark, m_HolderCenter, Quaternion.identity, false);
            var hc = holder.AddComponent<BoxCollider>();
            hc.center = new Vector3(0f, -m_HolderTopY / 2, 0f);
            hc.size = new Vector3(0.18f, m_HolderTopY, 0.06f);
            m_SlotTop = m_HolderCenter; // middle slot

            // Peg: chamfered steel body with a side key along its lower part. Root = bottom center.
            var peg = new GameObject("Peg");
            m_Peg = peg.transform;
            m_Peg.SetParent(world, false);
            m_Peg.localPosition = m_SlotTop + Vector3.down * m_SlotDepth;
            m_Peg.localRotation = Quaternion.Euler(0f, m_HoleAngle + InitialAngle, 0f);
            MakeMesh("Body", m_Peg, MeshGen.ChamferCylinder(r, 0f, pegLength, 0.0015f, 0.0025f, 48, 0.05f), bright, Vector3.zero, Quaternion.identity);
            float keyLen = insertDepth;
            MakeMesh("Key", m_Peg, MeshGen.RoundedBox(new Vector3(KeyDepth + 0.001f, keyLen, KeyWidth), 0.0008f, 1, 0.05f), bright,
                new Vector3(r + KeyDepth / 2 - 0.0005f, 0.002f + keyLen / 2, 0f), Quaternion.identity);
            var rb = peg.AddComponent<Rigidbody>();
            rb.mass = 0.05f;
            rb.isKinematic = true;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            m_GPeg = peg.AddComponent<Graspable>();
            // Pinch grip: needs thumb vs. finger on opposite sides (a brush does not pick it up),
            // the peg hangs from the pinch point rather than the palm, and it drops as soon as the
            // fingers open a little.
            m_GPeg.requireOpposition = true;
            m_GPeg.anchorToPinch = true;
            m_GPeg.apertureRelease = 0.012f;
            m_GPeg.contactMargin = 0.008f;
            m_GPeg.releaseMargin = 0.016f;
            m_GPeg.constraint = new PegConstraint(this);
            m_GPeg.Grabbed += OnGrabbed;
            m_GPeg.Released += OnReleased;

            m_HoleRing = NewRing("HoleRing");
            m_PosLine = NewLine("PositionLine");
            m_HoleAxis = NewLine("HoleAxis");
            m_PegAxis = NewLine("PegAxis");
            m_HoleKey = NewArrow("HoleKey");
            m_PegKey = NewArrow("PegKey");
            m_KeyArc = NewArc("KeyArc");
            m_DepthGauge = NewGauge("DepthGauge");
            m_Label = NewLabel("AlignLabel");
            m_PegGhost = NewGhost("PegTargetPose", m_Peg);
            HideGuides();
        }

        void HideGuides()
        {
            m_HoleRing.Visible = m_PosLine.Visible = m_HoleAxis.Visible = m_PegAxis.Visible = false;
            m_HoleKey.Visible = m_PegKey.Visible = m_KeyArc.Visible = m_DepthGauge.Visible = m_Label.Visible = false;
            m_PegGhost.Visible = false;
        }

        // ---------------------------------------------------------------- events

        void OnGrabbed(Graspable g, int hand)
        {
            if (g != m_GPeg) return;
            LogEvent("Grab", $"hand={hand} engaged={m_Engaged}");
        }

        void OnReleased(Graspable g, int hand)
        {
            if (trialDone || g != m_GPeg) return;
            m_ReleaseFlashUntil = Time.time + 0.3f;
            LogEvent("Release", $"engaged={m_Engaged} depthMm={F(m_Depth * 1000f, "F1")}");
            // No pushing: once the aligned peg has entered the hole a little, letting go completes the
            // trial and the peg slides down to the bottom by itself.
            if (m_Engaged && m_Depth >= minInsertDepth)
            {
                LogEvent("ReleaseLoad", "inserted");
                HideGuides();
                float releasedDepth = m_Depth;
                CompleteTrial(new[]
                {
                    F(m_Cfg.pegRadius), F(m_Cfg.positionTolerance), F(m_Cfg.keyTolerance, "F1"), F(m_Cfg.tiltTolerance, "F1"),
                    F(InitialAngle, "F0"), m_Cfg.targetHole.ToString(), F(TrialTime, "F3"), F(m_PositionTime, "F3"),
                    F(m_EntryPos * 1000f, "F2"), F(m_EntryTilt, "F2"), F(m_EntryKey, "F2"), m_Failures.ToString(),
                    F(releasedDepth * 1000f, "F2"), "1"
                });
                StartCoroutine(SettlePeg(releasedDepth));
            }
            else if (m_Engaged)
            {
                // Released at the hole mouth before it went in: it falls out of the hole guidance.
                m_Engaged = false;
                m_Depth = 0f;
                m_GPeg.physicsWhenReleased = true;
                m_GPeg.SetKinematic(false);
            }
        }

        System.Collections.IEnumerator SettlePeg(float from)
        {
            Transform peg = m_Peg;
            Quaternion rot = world.rotation * Quaternion.Euler(0f, m_HoleAngle, 0f);
            for (float t = 0f; t < 1f && peg; t += Time.deltaTime / 0.25f)
            {
                float d = Mathf.Lerp(from, insertDepth, t * t);
                peg.SetPositionAndRotation(world.TransformPoint(m_HoleTop + Vector3.down * d), rot);
                yield return null;
            }
            if (peg) peg.SetPositionAndRotation(world.TransformPoint(m_HoleTop + Vector3.down * insertDepth), rot);
        }

        // ---------------------------------------------------------------- constraint

        class PegConstraint : IGraspConstraint
        {
            readonly TaskA_PegInsertion t;
            public PegConstraint(TaskA_PegInsertion task) { t = task; }

            public Pose Constrain(Graspable g, Pose desired)
            {
                Transform w = t.world;
                Quaternion wInv = Quaternion.Inverse(w.rotation);
                Vector3 bottom = w.InverseTransformPoint(desired.position);
                Quaternion rotL = wInv * desired.rotation;
                Vector3 axis = rotL * Vector3.up;
                Vector3 keyDir = Vector3.ProjectOnPlane(rotL * Vector3.right, Vector3.up).normalized;
                Vector3 holeKey = Quaternion.Euler(0f, t.m_HoleAngle, 0f) * Vector3.right;
                Vector3 flat = bottom - t.m_HoleTop; flat.y = 0f;

                t.m_LiveBottom = bottom;
                t.m_LiveAxis = axis;
                t.m_LiveKeyDir = keyDir;
                t.m_LivePos = flat.magnitude;
                t.m_LiveTilt = Vector3.Angle(axis, Vector3.up);
                t.m_LiveKey = Vector3.SignedAngle(keyDir, holeKey, Vector3.up);

                float r = t.m_Cfg.pegRadius;
                float lowest = bottom.y - r * Mathf.Sin(t.m_LiveTilt * Mathf.Deg2Rad);
                Quaternion holeRot = w.rotation * Quaternion.Euler(0f, t.m_HoleAngle, 0f);

                if (t.m_Engaged)
                {
                    if (bottom.y > t.m_BoardTopY + 0.006f)
                    {
                        t.m_Engaged = false;
                        t.m_Depth = 0f;
                        g.physicsWhenReleased = true;
                        t.LogEvent("Disengaged");
                        return desired;
                    }
                    t.m_Depth = Mathf.Clamp(t.m_BoardTopY - bottom.y, 0f, t.insertDepth);
                    return new Pose(w.TransformPoint(t.m_HoleTop + Vector3.down * t.m_Depth), holeRot);
                }

                bool inEntry = t.m_LivePos < r + t.m_Cfg.positionTolerance + 0.008f;
                if (inEntry && lowest < t.m_BoardTopY + 0.001f)
                {
                    bool aligned = t.m_LivePos <= t.m_Cfg.positionTolerance &&
                                   t.m_LiveTilt <= t.m_Cfg.tiltTolerance &&
                                   Mathf.Abs(t.m_LiveKey) <= t.m_Cfg.keyTolerance;
                    if (aligned)
                    {
                        t.m_Engaged = true;
                        t.m_FailActive = false;
                        g.physicsWhenReleased = false;
                        if (!t.m_EntryRecorded)
                        {
                            t.m_EntryRecorded = true;
                            t.m_EntryPos = t.m_LivePos;
                            t.m_EntryTilt = t.m_LiveTilt;
                            t.m_EntryKey = Mathf.Abs(t.m_LiveKey);
                        }
                        t.LogEvent("Engaged", $"posMm={F(t.m_LivePos * 1000f, "F1")} tilt={F(t.m_LiveTilt, "F1")} key={F(t.m_LiveKey, "F1")}");
                        t.m_Depth = Mathf.Clamp(t.m_BoardTopY - bottom.y, 0f, t.insertDepth);
                        return new Pose(w.TransformPoint(t.m_HoleTop + Vector3.down * t.m_Depth), holeRot);
                    }
                    if (!t.m_FailActive && lowest < t.m_BoardTopY - 0.004f)
                    {
                        t.m_FailActive = true;
                        t.m_Failures++;
                        t.LogEvent("InsertionFailure", $"posMm={F(t.m_LivePos * 1000f, "F1")} tilt={F(t.m_LiveTilt, "F1")} key={F(t.m_LiveKey, "F1")}");
                    }
                }
                if (t.m_FailActive && (lowest > t.m_BoardTopY + 0.01f || !inEntry)) t.m_FailActive = false;

                // Solid surfaces: board top, holder top (except the slot), desk.
                float floorY = 0f;
                if (Mathf.Abs(bottom.x - t.m_BoardCenter.x) < Cols * Cell / 2 + r &&
                    Mathf.Abs(bottom.z - t.m_BoardCenter.z) < Rows * Cell / 2 + r)
                    floorY = t.m_BoardTopY;
                else if (Mathf.Abs(bottom.x - t.m_HolderCenter.x) < t.m_HolderHalf.x + r &&
                         Mathf.Abs(bottom.z - t.m_HolderCenter.z) < t.m_HolderHalf.z + r)
                {
                    Vector3 s = bottom - t.m_SlotTop; s.y = 0f;
                    floorY = s.magnitude < t.m_SlotRadius ? t.m_HolderTopY - t.m_SlotDepth : t.m_HolderTopY;
                }
                if (lowest < floorY)
                {
                    bottom.y += floorY - lowest;
                    return new Pose(w.TransformPoint(bottom), desired.rotation);
                }
                return desired;
            }
        }

        // ---------------------------------------------------------------- per frame

        protected override void TickTask()
        {
            bool near = m_GPeg.IsGrabbed &&
                        (m_Engaged || (m_LivePos < positionZone && m_LiveBottom.y < m_BoardTopY + positionZone));
            int activeHand = Classify(m_GPeg, false, near, 0f, out Subtask sub);
            SetPhase(sub, sub == Subtask.Position ? (m_Engaged ? "insert" : "align") : "peg");
            Subtask viz = VizElement(sub);
            if (viz == Subtask.Position) m_PositionTime += Time.deltaTime;

            // V1 / V2.
            ApplyHandViz(activeHand, sub, m_GPeg);

            // V3: alignment guide during Position only (the free peg Move is unconstrained: no guide).
            HideGuides();
            if (!V3 || viz != Subtask.Position || !m_GPeg.IsGrabbed) return;
            DrawPositionGuides();
        }

        void DrawPositionGuides()
        {
            NoteViz("V3  Position / angle alignment guide");
            Transform w = world;
            var ok = new Color(0.25f, 1f, 0.45f, 0.95f);
            var warn = new Color(1f, 0.82f, 0.2f, 0.95f);
            var peg = new Color(1f, 0.55f, 0.15f, 0.95f);
            float r = m_Cfg.pegRadius;
            Vector3 top = w.TransformPoint(m_HoleTop);
            Vector3 up = w.up;

            // Entering the hole (Position, continued): same target pose, shown green (aligned).
            if (m_Engaged)
            {
                m_PegGhost.Visible = true;
                m_PegGhost.Set(top + up * 0.001f, w.rotation * Quaternion.Euler(0f, m_HoleAngle, 0f), new Color(0.3f, 0.85f, 0.5f, 0.3f));
                return;
            }

            // Alignment: only the target pose (translucent peg on the hole, key in the notch).
            // It turns green when position, tilt and key angle are all within tolerance, and a small
            // arc shows the remaining key rotation while the key angle is off.
            bool posOk = m_LivePos <= m_Cfg.positionTolerance;
            bool keyOk = Mathf.Abs(m_LiveKey) <= m_Cfg.keyTolerance;
            bool tiltOk = m_LiveTilt <= m_Cfg.tiltTolerance;
            m_PegGhost.Visible = true;
            m_PegGhost.Set(top + up * 0.001f, w.rotation * Quaternion.Euler(0f, m_HoleAngle, 0f),
                posOk && keyOk && tiltOk ? new Color(0.25f, 1f, 0.45f, 0.32f) : new Color(0.7f, 0.92f, 1f, 0.22f));

            if (!keyOk)
            {
                Vector3 pegKeyW = w.TransformDirection(m_LiveKeyDir);
                m_KeyArc.Visible = true;
                m_KeyArc.Set(top + up * 0.002f, -up, pegKeyW, r + KeyDepth + 0.012f, -m_LiveKey, new Color(warn.r, warn.g, warn.b, 0.8f), 0.002f);
            }
        }
    }
}
