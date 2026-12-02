using UnityEngine;

namespace VRTasks
{
    /// <summary>Per-frame facts a task provides about its current target object.</summary>
    public struct SubtaskInput
    {
        public int hand;              // active hand (holding hand, else the nearest), -1 if none
        public bool holding;          // target is grasped (control secured) by that hand
        public float grabTime;        // Time.time when the grasp was secured
        public int contactMask;       // fingers of that hand touching the target
        public float handDistance;    // that hand's closest point to the target surface (m)
        public Vector3 objectPosition;
        public bool coupled;          // target is still mechanically joined to another part (needs Disengage)
        public bool inPositionZone;   // target is being aligned / oriented / engaged with its mate
        public float pressureRate;    // rate of the virtual force input (units/s); > 0 while it increases
    }

    /// <summary>
    /// Classifies the active hand into the 11 MTM-based elements using the definitions and
    /// start/end boundaries of the element table:
    ///   Reach       hand moves toward the target (motion start) until motion ends or Grasp starts
    ///   Reposition  hand moves without approaching the target (incl. retraction) until it stops
    ///   Idle        hand is not holding and is still, ready to act
    ///   Grasp       first finger contact until control is secured and the next element starts
    ///   Release Load from the grasp ending until no finger touches the target
    ///   Move        held object translates; from motion start (grasp complete) until it stops / release
    ///   Turn        held hand rotates about the forearm long axis; noticeable rotation start..end
    ///   Apply Pressure  contact kept, object does not move, virtual force input increases
    ///   Position    held object is aligned / oriented / engaged with its mate (end = next element)
    ///   Disengage   held object is pulled while still coupled; ends when it separates (next Move)
    ///   Stabilize   held object is kept still (no other element) until motion or release
    /// Hysteresis thresholds and a short dwell suppress tracking jitter.
    /// </summary>
    public class SubtaskClassifier
    {
        // Thresholds (hysteresis on / off)
        public float handMoveOn = 0.06f, handMoveOff = 0.03f;     // palm speed (m/s)
        public float objMoveOn = 0.04f, objMoveOff = 0.02f;       // object speed (m/s)
        public float twistOn = 45f, twistOff = 15f;               // forearm-axis twist rate (deg/s)
        public float approachRatio = 0.35f;                       // approach speed / palm speed for Reach
        public float graspSettle = 0.3f;                          // s after grasp before Move/Turn may start
        public float stabilizeDelay = 0.25f;                      // s of stillness before Stabilize
        public float dwell = 0.1f;                                // s a new element must persist
        public float releaseMin = 0.1f, releaseMax = 1.0f;        // Release Load duration bounds (s)
        public float smoothing = 12f;                             // EMA rate (1/s)

        class Kin
        {
            public bool init;
            public Vector3 prevPalm;
            public Quaternion prevWrist;
            public float palmSpeed, twistRate;
            public bool moving;
        }

        readonly Kin[] m_Kin = { new Kin(), new Kin() };
        float m_PrevDist = float.NaN, m_DistRate;
        Vector3 m_PrevObj; bool m_ObjInit; float m_ObjSpeed; bool m_ObjMoving;
        bool m_Twisting;
        bool m_WasHolding;
        float m_ReleaseStart = -1f;
        float m_StillSince = -1f;
        int m_PrevHand = -1;
        Subtask m_Candidate = Subtask.Idle;
        float m_CandidateSince;

        public Subtask Current { get; private set; } = Subtask.Idle;
        /// <summary>Last element other than Stabilize / Idle (used to keep its visualization during pauses).</summary>
        public Subtask LastActive { get; private set; } = Subtask.Reach;
        public float PalmSpeed { get; private set; }
        public float TwistRate { get; private set; }
        public float ObjectSpeed => m_ObjSpeed;

        /// <summary>Call when the target object changes (e.g. pin -> slider).</summary>
        public void ResetTarget()
        {
            m_PrevDist = float.NaN;
            m_ObjInit = false;
            m_WasHolding = false;
            m_ReleaseStart = -1f;
            m_StillSince = -1f;
        }

        public Subtask Update(in SubtaskInput i, float now, float dt)
        {
            dt = Mathf.Max(dt, 1e-4f);
            float k = 1f - Mathf.Exp(-smoothing * dt);
            UpdateHands(dt, k);

            if (i.hand != m_PrevHand) { m_PrevDist = float.NaN; m_PrevHand = i.hand; }
            var kin = i.hand >= 0 ? m_Kin[i.hand] : null;
            PalmSpeed = kin != null ? kin.palmSpeed : 0f;
            TwistRate = kin != null ? kin.twistRate : 0f;

            // Approach rate toward the target surface.
            if (!float.IsInfinity(i.handDistance) && !float.IsNaN(m_PrevDist))
                m_DistRate = Mathf.Lerp(m_DistRate, (m_PrevDist - i.handDistance) / dt, k);
            m_PrevDist = float.IsInfinity(i.handDistance) ? float.NaN : i.handDistance;

            // Object motion.
            if (m_ObjInit) m_ObjSpeed = Mathf.Lerp(m_ObjSpeed, (i.objectPosition - m_PrevObj).magnitude / dt, k);
            m_PrevObj = i.objectPosition;
            m_ObjInit = true;
            m_ObjMoving = m_ObjMoving ? m_ObjSpeed > objMoveOff : m_ObjSpeed > objMoveOn;
            m_Twisting = m_Twisting ? TwistRate > twistOff : TwistRate > twistOn;

            // Release Load boundary: starts when control is released.
            if (m_WasHolding && !i.holding) m_ReleaseStart = now;
            m_WasHolding = i.holding;

            Subtask cand = Raw(i, kin, now);
            bool immediate = cand == Subtask.Grasp || cand == Subtask.ReleaseLoad;
            if (cand != m_Candidate) { m_Candidate = cand; m_CandidateSince = now; }
            if (cand != Current && (immediate || now - m_CandidateSince >= dwell))
            {
                Current = cand;
                if (cand != Subtask.Stabilize && cand != Subtask.Idle) LastActive = cand;
            }
            return Current;
        }

        Subtask Raw(in SubtaskInput i, Kin kin, float now)
        {
            if (i.hand < 0 || kin == null) return Subtask.Idle;

            if (!i.holding)
            {
                m_StillSince = -1f;
                if (m_ReleaseStart >= 0f)
                {
                    float t = now - m_ReleaseStart;
                    if (t < releaseMin || (i.contactMask != 0 && t < releaseMax)) return Subtask.ReleaseLoad;
                    m_ReleaseStart = -1f;
                }
                if (i.contactMask != 0) return Subtask.Grasp;
                if (kin.moving)
                    return m_DistRate > approachRatio * kin.palmSpeed ? Subtask.Reach : Subtask.Reposition;
                return Subtask.Idle;
            }

            m_ReleaseStart = -1f;
            bool still = !m_ObjMoving && !m_Twisting;
            if (still) { if (m_StillSince < 0f) m_StillSince = now; }
            else m_StillSince = -1f;

            if (now - i.grabTime < graspSettle && still) return Subtask.Grasp;
            if (i.coupled) return Subtask.Disengage;
            if (i.pressureRate > 1e-3f) return Subtask.ApplyPressure;
            if (i.inPositionZone) return Subtask.Position;
            if (m_Twisting) return Subtask.Turn;
            if (m_ObjMoving) return Subtask.Move;
            if (m_StillSince >= 0f && now - m_StillSince >= stabilizeDelay) return Subtask.Stabilize;
            // Brief pause: keep the ongoing element (its end boundary is the next element's start).
            return Current == Subtask.Grasp || Current == Subtask.ReleaseLoad ? Subtask.Move : Current;
        }

        void UpdateHands(float dt, float k)
        {
            var ht = HandTracking.Instance;
            for (int h = 0; h < 2; h++)
            {
                var kin = m_Kin[h];
                if (ht == null || !ht.hands[h].tracked) { kin.init = false; kin.palmSpeed = kin.twistRate = 0f; kin.moving = false; continue; }
                var s = ht.hands[h];
                Vector3 palm = s.pos[HJ.Palm];
                Quaternion wrist = s.rot[HJ.Wrist];
                if (kin.init)
                {
                    kin.palmSpeed = Mathf.Lerp(kin.palmSpeed, (palm - kin.prevPalm).magnitude / dt, k);
                    // Twist about the forearm long axis (wrist forward points from forearm toward the fingers).
                    Quaternion dq = wrist * Quaternion.Inverse(kin.prevWrist);
                    Vector3 axis = wrist * Vector3.forward;
                    float d = dq.x * axis.x + dq.y * axis.y + dq.z * axis.z;
                    float twist = Mathf.Abs(Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(d, dq.w) * Mathf.Rad2Deg));
                    kin.twistRate = Mathf.Lerp(kin.twistRate, twist / dt, k);
                }
                kin.prevPalm = palm;
                kin.prevWrist = wrist;
                kin.init = true;
                kin.moving = kin.moving ? kin.palmSpeed > handMoveOff : kin.palmSpeed > handMoveOn;
            }
        }
    }
}
