using UdonSharp;
using UnityEngine;
using UnityEngine.Serialization;
using VRC.SDKBase;

namespace JanSharp
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class Chalk : UdonSharpBehaviour
    {
        [SerializeField] private VRC_Pickup pickup;
        [SerializeField] private Transform aimPoint;
        // 0: Default, 4: Water, 8: Interactive, 11: Environment
        [SerializeField] private LayerMask layerMask = (1 << 0) | (1 << 4) | (1 << 8) | (1 << 11);
        [SerializeField] public Color color = Color.white;
        [Min(0f)]
        [SerializeField] public float thickness = 5f;
        [System.NonSerialized] public float radius;
        [FormerlySerializedAs("isSponge")]
        [SerializeField] public bool isEraser;
        [HideInInspector][SingletonReference] public LockstepAPI lockstep;
        [HideInInspector][SingletonReference] public UpdateManager updateManager;
        [HideInInspector][SingletonReference] public ChalkboardManager chalkboardManager;
        [HideInInspector] public uint chalkId;
        // for UpdateManager
        private int customUpdateInternalIndex;
        private bool holding;
        private Vector2Int pointer;
        #region GameState
        private const int QueueSize = 4;
        private Vector2Int[] queue = new Vector2Int[QueueSize];
        private int queueStartIndex = 0;
        private int queueCount = 0;
        #endregion
        private float movementStartTime;
        private const float MaxDistance = 12f;

        private Vector2Int prevSentPoint;
        private int sentLinePointCount = 0;

        private Chalkboard chalkboardPointedAt = null;

        private Chalkboard chalkboardInLS = null;
        #region GameState
        private Chalkboard chalkboardInGS = null;
        #endregion

        private uint localPlayerId;

        private void Start()
        {
            localPlayerId = (uint)Networking.LocalPlayer.playerId;
            radius = thickness / 2f;
        }

        public override void OnPickup()
        {
            updateManager.Register(this);
            pickup.orientation = Networking.LocalPlayer.IsUserInVR() ? VRC_Pickup.PickupOrientation.Any : VRC_Pickup.PickupOrientation.Gun;
        }

        public override void OnDrop()
        {
            if (chalkboardPointedAt != null)
                chalkboardPointedAt.HidePointer();
            updateManager.Deregister(this);
            // because I don't trust VRC
            holding = false;
            FinishDrawingLineOnSender();
        }

        public override void OnPickupUseDown()
        {
            holding = true;
        }

        public override void OnPickupUseUp()
        {
            holding = false;
            FinishDrawingLineOnSender();
        }

        private void ShowPointer()
        {
            chalkboardPointedAt.ShowPointer(this, pointer);
        }

        private Vector2 GetPoint01(Vector2Int point)
        {
            return new Vector2(
                point.x * chalkboardPointedAt.xAspectRatio,
                point.y * chalkboardPointedAt.yAspectRatio);
        }

        private float GetRealPixelDistance(Vector2Int a, Vector2Int b)
        {
            return Vector2.Distance(GetPoint01(a), GetPoint01(b)) * chalkboardPointedAt.resolution;
        }

        private bool ShouldSendPoint()
        {
            if (sentLinePointCount == 0)
                return true;
            float realDistance = GetRealPixelDistance(prevSentPoint, pointer);
            float time = Time.time;
            if (realDistance == 0f)
            {
                movementStartTime = time;
                return false;
            }
            return time - movementStartTime > 2f
                || realDistance > 20f;
        }

        private void FinishDrawingLineOnSender()
        {
            if (sentLinePointCount == 0)
                return;
            if (prevSentPoint != pointer
                && (sentLinePointCount == 1 || GetRealPixelDistance(prevSentPoint, pointer) > 5f))
            {
                SendPointOnPointedAtBoard(pointer);
            }
            SendLineTerminationIA();
        }

        private void DrawToPoint(Vector2Int point)
        {
            movementStartTime = Time.time;
            if (queueCount == QueueSize)
                ArrQueue.DequeueFromBack(ref queue, ref queueStartIndex, ref queueCount);
            ArrQueue.EnqueueAtFront(ref queue, ref queueStartIndex, ref queueCount, point);
            if (queueCount == 3) // Draw first line segment
            {
                Vector2Int from = queue[(queueStartIndex + 2) % QueueSize];
                Vector2Int to = queue[(queueStartIndex + 1) % QueueSize];
                Vector2Int next = queue[queueStartIndex];
                chalkboardInGS.DrawCurve(this, from + (from - to), from, to, next);
            }
            else if (queueCount == 4)
            {
                Vector2Int prev = queue[(queueStartIndex + 3) % QueueSize];
                Vector2Int from = queue[(queueStartIndex + 2) % QueueSize];
                Vector2Int to = queue[(queueStartIndex + 1) % QueueSize];
                Vector2Int next = queue[queueStartIndex];
                chalkboardInGS.DrawCurve(this, prev, from, to, next);
            }
        }

        private void FinishDrawingLine()
        {
            if (queueCount == 0)
                return;
            Vector2Int prev = queue[(queueStartIndex + 2) % QueueSize];
            Vector2Int from = queue[(queueStartIndex + 1) % QueueSize];
            Vector2Int to = queue[queueStartIndex];
            if (queueCount == 1)
                chalkboardInGS.DrawPoint(this, to);
            else if (queueCount == 2)
                chalkboardInGS.DrawLine(this, from, to);
            else
                chalkboardInGS.DrawCurve(this, prev, from, to, to + (to - from));
            queueCount = 0;
        }

        public void CustomUpdate()
        {
            if (Physics.Raycast(aimPoint.position, aimPoint.forward, out RaycastHit hit, MaxDistance, layerMask.value) && hit.transform != null)
            {
                if (chalkboardPointedAt == null || hit.transform != chalkboardPointedAt.transform)
                {
                    FinishDrawingLineOnSender();
                    Chalkboard prevBoard = chalkboardPointedAt;
                    chalkboardPointedAt = hit.transform.GetComponent<Chalkboard>();
                    if (chalkboardPointedAt == null)
                    {
                        if (prevBoard != null)
                            prevBoard.HidePointer();
                        return;
                    }
                }
                Vector3 localHitPos = chalkboardPointedAt.boardParent.InverseTransformPoint(hit.point);
                Vector3 blPos = chalkboardPointedAt.bottomLeft.localPosition;
                Vector3 trPos = chalkboardPointedAt.topRight.localPosition;
                pointer.x = (int)Mathf.Clamp(Mathf.Abs((localHitPos.x - blPos.x) / (trPos.x - blPos.x)) * Chalkboard.SyncedResolution, Chalkboard.LowestSyncedCoordinate, Chalkboard.HighestSyncedCoordinate);
                pointer.y = (int)Mathf.Clamp(Mathf.Abs((localHitPos.y - blPos.y) / (trPos.y - blPos.y)) * Chalkboard.SyncedResolution, Chalkboard.LowestSyncedCoordinate, Chalkboard.HighestSyncedCoordinate);
                if (!holding)
                {
                    ShowPointer();
                    return;
                }
                if (ShouldSendPoint())
                    SendPointOnPointedAtBoard(pointer);
                ShowPointer(); // TODO: show preview instead.
            }
        }

        private void SendPointOnPointedAtBoard(Vector2Int point)
        {
            if (chalkboardInLS != chalkboardPointedAt)
                SendChangeBoardIA(chalkboardPointedAt);
            SendPointIA(point);
        }

        private void SendChangeBoardIA(Chalkboard chalkboard)
        {
            lockstep.WriteSmallUInt(chalkboard.boardId);
            lockstep.SendInputAction(changeBoardIAId);
            // Latency hiding.
            chalkboardInLS = chalkboard;
        }

        [HideInInspector][SerializeField] private uint changeBoardIAId;
        [LockstepInputAction(nameof(changeBoardIAId))]
        public void OnChangeBoardIA()
        {
            uint boardId = lockstep.ReadSmallUInt();
            chalkboardInGS = chalkboardManager.chalkboards[boardId];
            if (lockstep.SendingPlayerId != localPlayerId)
                chalkboardInLS = chalkboardInGS;
        }

        private void SendPointIA(Vector2Int point)
        {
            lockstep.WriteUShort((ushort)point.x);
            lockstep.WriteUShort((ushort)point.y);
            lockstep.SendInputAction(pointIAId);
            // Latency State.
            prevSentPoint = point;
            sentLinePointCount++;
        }

        [HideInInspector][SerializeField] private uint pointIAId;
        [LockstepInputAction(nameof(pointIAId))]
        public void OnPointIA()
        {
            Vector2Int point = new Vector2Int(lockstep.ReadUShort(), lockstep.ReadUShort());
            DrawToPoint(point);
        }

        private void SendLineTerminationIA()
        {
            lockstep.SendInputAction(lineTerminationIAId);
            // Latency State.
            sentLinePointCount = 0;
        }

        [HideInInspector][SerializeField] private uint lineTerminationIAId;
        [LockstepInputAction(nameof(lineTerminationIAId))]
        public void OnLineTerminationIA()
        {
            FinishDrawingLine();
        }

        public void SerializeGameState()
        {
            lockstep.WriteSmallUInt(chalkboardInGS == null ? 0u : chalkboardInGS.boardId + 1u);
        }

        public void DeserializeGameState()
        {
            uint boardId = lockstep.ReadSmallUInt();
            chalkboardInGS = boardId == 0u ? null : chalkboardManager.chalkboards[boardId - 1u];
            chalkboardInLS = chalkboardInGS;
        }
    }
}
