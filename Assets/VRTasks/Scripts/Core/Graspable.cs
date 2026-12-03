using System;
using UnityEngine;

namespace VRTasks
{
    /// <summary>Projects the hand-driven pose of a grasped object onto its mechanical constraint.</summary>
    public interface IGraspConstraint
    {
        Pose Constrain(Graspable g, Pose desired);
    }

    /// <summary>
    /// Bare-hand grasp: the object is grabbed when the thumb and the index or middle finger
    /// touch its surface, follows the palm while held, and is released when those fingers open.
    /// </summary>
    [DefaultExecutionOrder(50)]
    public class Graspable : MonoBehaviour
    {
        [Tooltip("Fingertip pad radius subtracted from joint-to-surface distance (m).")]
        public float tipRadius = 0.009f;
        [Tooltip("A finger counts as touching within this distance of the surface (m).")]
        public float contactMargin = 0.006f;
        [Tooltip("Grasp is kept until thumb or opposing fingers are this far from the surface (m).")]
        public float releaseMargin = 0.025f;
        [Tooltip("Seconds of tracking loss tolerated while holding.")]
        public float lostGrace = 0.3f;

        [Header("Pinch grip (small objects)")]
        [Tooltip("Grab only when thumb and the opposing finger press from opposite sides (no grab on a brush).")]
        public bool requireOpposition;
        [Tooltip("Hold the object at the thumb-finger pinch point instead of rigidly at the palm.")]
        public bool anchorToPinch;
        [Tooltip("Release when the thumb-finger aperture opens this much beyond the aperture at grab (m). 0 = off.")]
        public float apertureRelease;

        public bool grabEnabled = true;
        public bool physicsWhenReleased = true;
        [Tooltip("If a hand is within 2 cm of any of these, this object will not be grabbed by that hand.")]
        public Graspable[] yieldTo;

        static readonly Graspable[] s_Holding = new Graspable[2];

        public IGraspConstraint constraint;

        public int GrabHand { get; private set; } = -1;
        public bool IsGrabbed => GrabHand >= 0;
        public float GrabTime { get; private set; }

        /// <summary>Per hand: bit f set = finger f touching.</summary>
        public readonly int[] contactMask = new int[2];
        /// <summary>Per hand: closest hand point to the surface (m).</summary>
        public readonly float[] handDistance = { float.PositiveInfinity, float.PositiveInfinity };
        readonly float[,] m_FingerDist = new float[2, 5];

        public event Action<Graspable, int> Grabbed;
        public event Action<Graspable, int> Released;

        Collider[] m_Colliders;
        Rigidbody m_Body;
        Pose m_Offset;
        float m_LostTimer;

        void Awake()
        {
            RefreshColliders();
            m_Body = GetComponent<Rigidbody>();
        }

        public void RefreshColliders() => m_Colliders = GetComponentsInChildren<Collider>();

        public float SurfaceDistance(Vector3 p)
        {
            float best = float.PositiveInfinity;
            foreach (var c in m_Colliders)
            {
                if (c == null || !c.enabled) continue;
                float d = (c.ClosestPoint(p) - p).magnitude;
                if (d < best) best = d;
            }
            return best;
        }

        public float FingerDistance(int hand, int finger) => m_FingerDist[hand, finger];

        void LateUpdate()
        {
            var ht = HandTracking.Instance;
            if (ht == null) return;

            for (int h = 0; h < 2; h++)
            {
                var s = ht.hands[h];
                contactMask[h] = 0;
                handDistance[h] = float.PositiveInfinity;
                for (int f = 0; f < 5; f++) m_FingerDist[h, f] = float.PositiveInfinity;
                if (!s.tracked) continue;

                for (int f = 0; f < 5; f++)
                {
                    float d = float.PositiveInfinity;
                    if (s.valid[HJ.Tips[f]]) d = Mathf.Min(d, SurfaceDistance(s.pos[HJ.Tips[f]]));
                    if (s.valid[HJ.Distals[f]]) d = Mathf.Min(d, SurfaceDistance(s.pos[HJ.Distals[f]]));
                    d -= tipRadius;
                    m_FingerDist[h, f] = d;
                    if (d < handDistance[h]) handDistance[h] = d;
                    if (d < contactMargin) contactMask[h] |= 1 << f;
                }
                float palmD = SurfaceDistance(s.pos[HJ.Palm]) - 0.02f;
                if (palmD < handDistance[h]) handDistance[h] = palmD;
            }

            if (GrabHand < 0)
            {
                if (!grabEnabled) return;
                int best = -1, bestBits = 0;
                for (int h = 0; h < 2; h++)
                {
                    int m = contactMask[h];
                    if ((m & 1) == 0 || (m & 0b110) == 0) continue; // thumb + (index | middle)
                    if (s_Holding[h] != null && s_Holding[h] != this) continue;
                    if (Yields(h)) continue;
                    if (requireOpposition && !Opposed(ht.hands[h], m)) continue;
                    int bits = CountBits(m);
                    if (bits > bestBits) { best = h; bestBits = bits; }
                }
                if (best >= 0) Grab(best);
                return;
            }

            var hs = ht.hands[GrabHand];
            if (!hs.tracked)
            {
                m_LostTimer += Time.deltaTime;
                if (m_LostTimer > lostGrace) Release();
                return;
            }
            m_LostTimer = 0f;

            float thumb = m_FingerDist[GrabHand, 0];
            float other = Mathf.Min(m_FingerDist[GrabHand, 1], Mathf.Min(m_FingerDist[GrabHand, 2], m_FingerDist[GrabHand, 3]));
            if (thumb > releaseMargin || other > releaseMargin)
            {
                Release();
                return;
            }
            if (apertureRelease > 0f && Aperture(hs) > m_GrabAperture + apertureRelease)
            {
                Release();
                return;
            }
            Follow(Anchor(hs));
        }

        float m_GrabAperture;

        /// <summary>Thumb tip to the nearer of the index / middle tips (m).</summary>
        static float Aperture(HandTracking.HandState s)
        {
            if (!s.valid[HJ.ThumbTip]) return 0f;
            float a = float.PositiveInfinity;
            if (s.valid[HJ.Tips[1]]) a = Mathf.Min(a, Vector3.Distance(s.pos[HJ.ThumbTip], s.pos[HJ.Tips[1]]));
            if (s.valid[HJ.Tips[2]]) a = Mathf.Min(a, Vector3.Distance(s.pos[HJ.ThumbTip], s.pos[HJ.Tips[2]]));
            return float.IsInfinity(a) ? 0f : a;
        }

        /// <summary>Thumb and a touching index/middle finger press on roughly opposite faces.</summary>
        bool Opposed(HandTracking.HandState s, int mask)
        {
            Vector3 nt = OutwardAt(s.pos[HJ.ThumbTip]);
            if (nt == Vector3.zero) return true; // fingertip inside the collider: clearly gripping
            for (int f = 1; f <= 2; f++)
            {
                if ((mask & (1 << f)) == 0 || !s.valid[HJ.Tips[f]]) continue;
                Vector3 nf = OutwardAt(s.pos[HJ.Tips[f]]);
                if (nf == Vector3.zero || Vector3.Dot(nt, nf) < -0.2f) return true;
            }
            return false;
        }

        Vector3 OutwardAt(Vector3 p)
        {
            Vector3 best = Vector3.zero;
            float bestD = float.PositiveInfinity;
            foreach (var c in m_Colliders)
            {
                if (c == null || !c.enabled) continue;
                Vector3 cp = c.ClosestPoint(p);
                float d = (cp - p).sqrMagnitude;
                if (d < bestD) { bestD = d; best = p - cp; }
            }
            return best.sqrMagnitude < 1e-10f ? Vector3.zero : best.normalized;
        }

        /// <summary>Hand frame the object is attached to: the palm, or the thumb-finger pinch point.</summary>
        Pose Anchor(HandTracking.HandState s)
        {
            var palm = s.PalmPose;
            if (!anchorToPinch || !s.valid[HJ.ThumbTip]) return palm;
            int f = s.valid[HJ.Tips[1]] ? HJ.Tips[1] : s.valid[HJ.Tips[2]] ? HJ.Tips[2] : -1;
            if (f < 0) return palm;
            return new Pose((s.pos[HJ.ThumbTip] + s.pos[f]) * 0.5f, palm.rotation);
        }

        void Follow(Pose anchor)
        {
            var desired = new Pose(anchor.position + anchor.rotation * m_Offset.position, anchor.rotation * m_Offset.rotation);
            if (constraint != null) desired = constraint.Constrain(this, desired);
            transform.SetPositionAndRotation(desired.position, desired.rotation);
        }

        /// <summary>Pose the object would take if it followed the grasping hand without constraint.</summary>
        public Pose HandDrivenPose()
        {
            if (GrabHand < 0) return new Pose(transform.position, transform.rotation);
            var a = Anchor(HandTracking.Instance.hands[GrabHand]);
            return new Pose(a.position + a.rotation * m_Offset.position, a.rotation * m_Offset.rotation);
        }

        /// <summary>Re-anchor the hand-to-object offset to the current pose (call when a constraint changes).</summary>
        public void RebaseOffset()
        {
            if (GrabHand < 0) return;
            var a = Anchor(HandTracking.Instance.hands[GrabHand]);
            var inv = Quaternion.Inverse(a.rotation);
            m_Offset = new Pose(inv * (transform.position - a.position), inv * transform.rotation);
        }

        bool Yields(int hand)
        {
            if (yieldTo == null) return false;
            foreach (var y in yieldTo)
                if (y != null && y.isActiveAndEnabled && y.grabEnabled && y.handDistance[hand] < 0.02f) return true;
            return false;
        }

        void OnDisable() => Release();

        void Grab(int hand)
        {
            s_Holding[hand] = this;
            GrabHand = hand;
            GrabTime = Time.time;
            m_LostTimer = 0f;
            m_GrabAperture = Aperture(HandTracking.Instance.hands[hand]);
            RebaseOffset();
            if (m_Body)
            {
                m_Body.isKinematic = true;
            }
            Grabbed?.Invoke(this, hand);
        }

        public void Release()
        {
            if (GrabHand < 0) return;
            int h = GrabHand;
            GrabHand = -1;
            if (s_Holding[h] == this) s_Holding[h] = null;
            if (m_Body && physicsWhenReleased)
            {
                m_Body.isKinematic = false;
                m_Body.linearVelocity = Vector3.zero;
                m_Body.angularVelocity = Vector3.zero;
            }
            Released?.Invoke(this, h);
        }

        public void SetKinematic(bool k)
        {
            if (m_Body) m_Body.isKinematic = k;
        }

        static int CountBits(int v)
        {
            int c = 0;
            while (v != 0) { c += v & 1; v >>= 1; }
            return c;
        }
    }
}
