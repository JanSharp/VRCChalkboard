using UdonSharp;
using UnityEngine;
using UnityEngine.Serialization;
using VRC.SDKBase;
using VRC.Udon.Common;

namespace JanSharp
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.Manual)]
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
        [HideInInspector][SingletonReference] public UpdateManager updateManager;
        [HideInInspector][SingletonReference] public ChalkboardManager chalkboardManager;
        [HideInInspector] public int chalkId;
        // for UpdateManager
        private int customUpdateInternalIndex;
        private bool holding;
        private Vector2Int pointer;
        private const int QueueSize = 4;
        private Vector2Int[] queue = new Vector2Int[QueueSize];
        private int queueStartIndex = 0;
        private int queueCount = 0;
        private float movementStartTime;
        private const float MaxDistance = 12f;

        private const int ActionBitCount = 21;
        private const int AxisBitCount = 10;
        private const ulong PointHasPrev = 0x100000UL;
        private const ulong ActionBits = 0x1fffffUL;
        [UdonSynced]
        private ulong syncedActions;
        private int[] pointsStage = new int[4];
        private int pointsStageCount;
        private int pointsStageStartIndex;
        private const int IntPointHasPrev = 0x100000;
        private const int IntActionBits = 0x1fffff;
        private const int IntUnusedAction = 0; // x + y
        /// <summary>
        /// <para>With y 0 it is a special action. x also being 0 means it is unused. Non zero x means it is a
        /// switch to a board with an index of <c>x - 1</c>.</para>
        /// </summary>
        private const int IntSpecialY = 0; // just y
        private const int IntLineTerminationX = 1; // just x
        private const int FirstValidX = 0;
        private const int FirstValidY = 1;
        private const int SyncedResolution = 1024;
        private const int HighestSyncedAxisValue = 1023;
        private const int IntAxisBits = 0x3ff;
        private bool ignoreNextSync = true;

        private const float LateJoinerSyncDelay = 15f;
        private float lastTimeAPlayerJoined;
        private int currentPlayerCount;
        private int CurrentPlayerCount
        {
            get => currentPlayerCount;
            set
            {
                currentPlayerCount = value;
                localPlayerIsAlone = value <= 1;
            }
        }
        private bool localPlayerIsAlone = true;
        private Chalkboard lastSyncedChalkboard;
        private Chalkboard chalkboard;

        private void Start()
        {
            radius = thickness / 2f;
        }

        public override void OnPickup()
        {
            updateManager.Register(this);
            pickup.orientation = Networking.LocalPlayer.IsUserInVR() ? VRC_Pickup.PickupOrientation.Any : VRC_Pickup.PickupOrientation.Gun;
        }

        public override void OnDrop()
        {
            if (chalkboard != null)
                chalkboard.HidePointer();
            updateManager.Deregister(this);
            // because I don't trust VRC
            holding = false;
            FinishDrawingLine(isSending: true);
        }

        public override void OnPickupUseDown()
        {
            holding = true;
        }

        public override void OnPickupUseUp()
        {
            holding = false;
            FinishDrawingLine(isSending: true);
        }

        private void ShowPointer()
        {
            chalkboard.ShowPointer(this, pointer.x, pointer.y);
        }

        private Vector2 GetPoint01(Vector2Int point)
        {
            return new Vector2(
                point.x * chalkboard.xAspectRatio,
                point.y * chalkboard.yAspectRatio);
        }

        private float GetRealPixelDistance(Vector2Int a, Vector2Int b)
        {
            return Vector2.Distance(GetPoint01(a), GetPoint01(b)) * chalkboard.resolution;
        }

        private void FinishDrawingLine(bool isSending)
        {
            if (queueCount == 0)
                return;
            Vector2Int to = queue[queueStartIndex];
            if (isSending && to != pointer) // When we are receiving, ignore pointer, it is meaningless.
            {
                if ((queueCount == 1 || GetRealPixelDistance(to, pointer) > 5f))
                {
                    AddPointToSyncedPoints(pointer, hasPrev: true);
                    RecordPoint(pointer);
                }
                to = pointer;
            }
            Vector2Int prev = queue[(queueStartIndex + 2) % QueueSize];
            Vector2Int from = queue[(queueStartIndex + 1) % QueueSize];
            if (queueCount == 1)
                lastSyncedChalkboard.DrawPoint(this, to.x, to.y);
            else if (queueCount == 2)
                lastSyncedChalkboard.DrawLine(this, from.x, from.y, to.x, to.y);
            else
                lastSyncedChalkboard.DrawCurve(this, prev, from, to, to + (to - from));
            queueCount = 0;
            if (isSending)
                AddLineTerminationToSyncedPoints();
        }

        private bool ShouldRecordPoint()
        {
            if (queueCount == 0)
                return true;
            float realDistance = GetRealPixelDistance(queue[queueStartIndex], pointer);
            float time = Time.time;
            if (realDistance == 0f)
            {
                movementStartTime = time;
                return false;
            }
            return time - movementStartTime > 2f
                || realDistance > 20f;
        }

        private void RecordPoint(Vector2Int point)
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
                lastSyncedChalkboard.DrawCurve(this, from + (from - to), from, to, next);
            }
            else if (queueCount == 4)
            {
                Vector2Int prev = queue[(queueStartIndex + 3) % QueueSize];
                Vector2Int from = queue[(queueStartIndex + 2) % QueueSize];
                Vector2Int to = queue[(queueStartIndex + 1) % QueueSize];
                Vector2Int next = queue[queueStartIndex];
                lastSyncedChalkboard.DrawCurve(this, prev, from, to, next);
            }
        }

        public void CustomUpdate()
        {
            if (Physics.Raycast(aimPoint.position, aimPoint.forward, out RaycastHit hit, MaxDistance, layerMask.value) && hit.transform != null)
            {
                if (chalkboard == null || hit.transform != chalkboard.transform)
                {
                    FinishDrawingLine(isSending: true);
                    Chalkboard prevBoard = chalkboard;
                    chalkboard = hit.transform.GetComponent<Chalkboard>();
                    if (chalkboard == null)
                    {
                        if (prevBoard != null)
                            prevBoard.HidePointer();
                        return;
                    }
                }
                Vector3 localHitPos = chalkboard.boardParent.InverseTransformPoint(hit.point);
                Vector3 blPos = chalkboard.bottomLeft.localPosition;
                Vector3 trPos = chalkboard.topRight.localPosition;
                pointer.x = (int)Mathf.Clamp(Mathf.Abs((localHitPos.x - blPos.x) / (trPos.x - blPos.x)) * SyncedResolution, FirstValidX, HighestSyncedAxisValue);
                pointer.y = (int)Mathf.Clamp(Mathf.Abs((localHitPos.y - blPos.y) / (trPos.y - blPos.y)) * SyncedResolution, FirstValidY, HighestSyncedAxisValue);
                if (!holding)
                {
                    ShowPointer();
                    return;
                }
                if (ShouldRecordPoint())
                {
                    AddPointToSyncedPoints(pointer, hasPrev: queueCount != 0);
                    RecordPoint(pointer);
                }
                ShowPointer(); // TODO: show preview instead.
            }
        }

        private void AddPointToSyncedPoints(Vector2Int point, bool hasPrev)
        {
            // if the local player is the only player in the instance then nothing _must_ be synced.
            // late joiner syncing is handled by the boards
            if (localPlayerIsAlone)
            {
                // has to set the last synced chalkboard even though it's not really synced since there is no one to sync with
                // because other logic requires `lastSyncedChalkboard` to be set. when someone joins this is reset anyway
                lastSyncedChalkboard = chalkboard;
                return;
            }

            bool changedBoard = chalkboard != lastSyncedChalkboard || (lastTimeAPlayerJoined + LateJoinerSyncDelay) > Time.time;
            if (changedBoard)
            {
#if ChalkboardDebug
                Debug.Log($"<dlt> adding switch to board id: {chalkboard.boardId}");
#endif
                lastSyncedChalkboard = chalkboard;
                // The right side of the | is redundant, but kept for find all references of IntSpecialY sake.
                ArrQueue.Enqueue(ref pointsStage, ref pointsStageStartIndex, ref pointsStageCount,
                    (chalkboard.boardId + 2) | (IntSpecialY << AxisBitCount));
            }

#if ChalkboardDebug
            Debug.Log($"<dlt> adding point x: {pointer.x}, y: {pointer.y}, hasPrev: {hasPrev}");
#endif
            ArrQueue.Enqueue(ref pointsStage, ref pointsStageStartIndex, ref pointsStageCount,
                pointer.x | (pointer.y << AxisBitCount) | (hasPrev ? IntPointHasPrev : 0));
            Networking.SetOwner(Networking.LocalPlayer, this.gameObject);
            RequestSerialization();
        }

        private void AddLineTerminationToSyncedPoints()
        {
            if (localPlayerIsAlone)
                return;
            // The right side of the | is redundant, but kept for find all references of IntSpecialY sake.
            ArrQueue.Enqueue(ref pointsStage, ref pointsStageStartIndex, ref pointsStageCount,
                IntLineTerminationX | (IntSpecialY << AxisBitCount));
        }

        public override void OnPlayerJoined(VRCPlayerApi player)
        {
            // have to do both to handle the chalk being used _right now_ as well as at some random point in the future
            lastSyncedChalkboard = null;
            lastTimeAPlayerJoined = Time.time;
            CurrentPlayerCount++;
        }

        public override void OnPlayerLeft(VRCPlayerApi player)
        {
            CurrentPlayerCount--;
        }

        public override void OnPreSerialization()
        {
#if ChalkboardDebug
            Debug.Log($"<dlt> sending {System.Math.Min(pointsStageCount, 3)} actions");
#endif
            syncedActions = 0UL;
            if (pointsStageCount == 0 || ignoreNextSync)
                return;
            for (int i = 0; i < System.Math.Min(pointsStageCount, 3); i++)
            {
                int stageIndex = (pointsStageStartIndex + i) % pointsStage.Length;
                syncedActions |= ((ulong)(pointsStage[stageIndex] & 0x1fffffU)) << (i * ActionBitCount);
            }

            if (pointsStageCount <= 3)
            {
                pointsStageCount = 0;
                pointsStageStartIndex = 0;
            }
            else
            {
                pointsStageCount -= 3;
                pointsStageStartIndex = (pointsStageStartIndex + 3) % pointsStage.Length;
                SendCustomEventDelayedFrames(nameof(RequestSerializationDelayed), 1);
            }
        }

        public void RequestSerializationDelayed() => RequestSerialization();

        public override void OnPostSerialization(SerializationResult result)
        {
#if ChalkboardDebug
            Debug.Log($"<dlt> on post: success: {result.success}, byteCount: {result.byteCount}");
#endif
            if (!result.success)
            {
                // If it wasn't successful, retry.
                SendCustomEventDelayedSeconds(nameof(RequestSerializationDelayed), 10f);
            }
            else if (ignoreNextSync)
            {
                // If it was successful, and we're ignoring the next sync, unset the ignore flag and send as soon as possible.
                ignoreNextSync = false;
                SendCustomEventDelayedFrames(nameof(RequestSerializationDelayed), 1);
            }
        }

        public override void OnDeserialization()
        {
            if (ignoreNextSync)
            {
                ignoreNextSync = false;
                return;
            }

            for (int i = 0; i < 3; i++)
            {
                int point = (int)((syncedActions >> (i * ActionBitCount)) & ActionBits);
                if (point == IntUnusedAction)
                    break;
                int x = point & IntAxisBits;
                int y = (point >> AxisBitCount) & IntAxisBits;
                if (y == IntSpecialY)
                {
                    if (x == IntLineTerminationX)
                    {
#if ChalkboardDebug
                        Debug.Log($"<dlt> received line termination");
#endif
                        FinishDrawingLine(isSending: false);
                    }
                    else
                    {
#if ChalkboardDebug
                        Debug.Log($"<dlt> received switch to board id: {x - 2}");
#endif
                        lastSyncedChalkboard = chalkboardManager.chalkboards[x - 2];
                    }
                }
                else
                {
#if ChalkboardDebug
                    Debug.Log($"<dlt> received point x: {x}, y: {y}, hasPrev: {((point & IntPointHasPrev) != 0)}");
#endif
                    if ((point & IntPointHasPrev) == 0)
                        FinishDrawingLine(isSending: false);
                    if (lastSyncedChalkboard == null)
                        Debug.LogWarning($"<dlt> received point before receiving any switch to a board?!", this);
                    else
                        RecordPoint(new Vector2Int(x, y));
                }
            }
        }
    }
}
