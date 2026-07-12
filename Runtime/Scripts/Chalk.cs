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
        private Chalkboard chalkboardPointedAt = null;
        private Vector2Int pointer;
        private float movementStartTime;
        private const float MaxDistance = 12f;

        #region GameState
        private const int QueueSize = 4;
        private Vector2Int[] queue = new Vector2Int[QueueSize];
        private int queueStartIndex = 0;
        private int queueCount = 0;
        private Chalkboard chalkboardInGS = null;
        #endregion

        private bool isDeserializingForBoard = false;
        private Vector2Int[] stashedQueue;
        private int stashedQueueStartIndex;
        private int stashedQueueCount;
        private Chalkboard stashedChalkboard;

        private Chalkboard chalkboardInLS = null;
        private Vector2Int prevSentPoint;
        private int sentLinePointCount = 0;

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
            TerminateLineOnSender();
        }

        public override void OnPickupUseDown()
        {
            holding = true;
        }

        public override void OnPickupUseUp()
        {
            holding = false;
            TerminateLineOnSender();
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

        private void TerminateLineOnSender()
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

        public void DrawToPointInGS(Vector2Int point)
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
                chalkboardInGS.DrawCatmullRomCurve(this, from + (from - to), from, to, next);
            }
            else if (queueCount == 4)
            {
                Vector2Int prev = queue[(queueStartIndex + 3) % QueueSize];
                Vector2Int from = queue[(queueStartIndex + 2) % QueueSize];
                Vector2Int to = queue[(queueStartIndex + 1) % QueueSize];
                Vector2Int next = queue[queueStartIndex];
                chalkboardInGS.DrawCatmullRomCurve(this, prev, from, to, next);
            }
        }

        public void TerminateLineInGS()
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
                chalkboardInGS.DrawCatmullRomCurve(this, prev, from, to, to + (to - from));
            queueCount = 0;
        }

        public void CustomUpdate()
        {
            if (Physics.Raycast(aimPoint.position, aimPoint.forward, out RaycastHit hit, MaxDistance, layerMask.value) && hit.transform != null)
            {
                if (chalkboardPointedAt == null || hit.transform != chalkboardPointedAt.transform)
                {
                    TerminateLineOnSender();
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

        private void WritePoint(Vector2Int point)
        {
            lockstep.WriteUShort((ushort)point.x);
            lockstep.WriteUShort((ushort)point.y);
        }

        private Vector2Int ReadPoint()
        {
            return new Vector2Int(lockstep.ReadUShort(), lockstep.ReadUShort());
        }

        private void SendPointIA(Vector2Int point)
        {
            WritePoint(point);
            lockstep.SendInputAction(pointIAId);
            // Latency State.
            prevSentPoint = point;
            sentLinePointCount++;
        }

        [HideInInspector][SerializeField] private uint pointIAId;
        [LockstepInputAction(nameof(pointIAId))]
        public void OnPointIA()
        {
            Vector2Int point = ReadPoint();
            chalkboardInGS.RecordPointInGS(this, point);
            DrawToPointInGS(point);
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
            chalkboardInGS.RecordLineTerminationInGS(this);
            TerminateLineInGS();
        }

        public void SetDeserializingForBoard(Chalkboard chalkboard)
        {
            if (isDeserializingForBoard)
                return;
            isDeserializingForBoard = true;
            stashedQueue = queue;
            stashedQueueStartIndex = queueStartIndex;
            stashedQueueCount = queueCount;
            stashedChalkboard = chalkboardInGS;

            chalkboardInGS = chalkboard;
        }

        public void StopDeserializingForBoard()
        {
            if (!isDeserializingForBoard)
                return;
            isDeserializingForBoard = false;
            queue = stashedQueue;
            queueStartIndex = stashedQueueStartIndex;
            queueCount = stashedQueueCount;
            chalkboardInGS = stashedChalkboard;
        }

        public void SerializeGameState()
        {
            lockstep.WriteByte((byte)queueCount);
            for (int i = 0; i < queueCount; i++)
                WritePoint(queue[(queueStartIndex + i) % QueueSize]);

            lockstep.WriteSmallUInt(chalkboardInGS == null ? 0u : chalkboardInGS.boardId + 1u);
        }

        public void DeserializeGameState()
        {
            queueCount = lockstep.ReadByte();
            queueStartIndex = 0; // To Be explicit.
            for (int i = 0; i < queueCount; i++)
                queue[i] = ReadPoint();

            uint boardId = lockstep.ReadSmallUInt();
            chalkboardInGS = boardId == 0u ? null : chalkboardManager.chalkboards[boardId - 1u];
            chalkboardInLS = chalkboardInGS;
        }
    }
}
